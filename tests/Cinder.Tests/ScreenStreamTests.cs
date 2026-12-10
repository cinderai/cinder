using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

public sealed class UnitRunner(List<string> order) : IProcessRunner
{
    public readonly List<List<string>> Calls = new();
    public int Code;
    public string Err = "";

    public Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default)
    {
        Calls.Add(argv.ToList());
        order.Add("unit " + argv[^2]);
        return Task.FromResult(new ProcessResult(Code, [], Encoding.UTF8.GetBytes(Err)));
    }

    public IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true) => throw new NotSupportedException();
}

public sealed class OrderRunner(List<string> order) : DesktopRunner
{
    public readonly List<List<string>> Calls = new();

    public override Task<(int Code, string Out, string Err)> Run(IReadOnlyList<string> args, double timeout = 10)
    {
        Calls.Add(args.ToList());
        if (args[0] == "xdotool" && args[1] == "getdisplaygeometry") return Task.FromResult((0, "1920 1080\n", ""));
        order.Add("x " + string.Join(" ", args.Take(2)));
        return Task.FromResult((0, "", ""));
    }
}

[Collection("core")]
public sealed class ScreenStreamTests : IDisposable
{
    const string Html = "<html><head><title>sel</title></head><body><script src=\"./assets/a.js\"></script></body></html>";
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-screen-").FullName;
    readonly List<string> order = new();
    readonly ToolRig rig = new();
    readonly UnitRunner units;
    readonly OrderRunner keys;
    readonly Cinder.Core.Desktop desktop;
    readonly RemoteControl control;
    readonly ScreenStream stream;
    readonly Platform platform;
    readonly WebApplication fake;
    readonly int fakePort;
    readonly List<string> fakeOrigins = new();
    double now = 1000;
    bool probe = true;

    public ScreenStreamTests()
    {
        units = new UnitRunner(order);
        keys = new OrderRunner(order);
        var p = rig.Platform;
        platform = new Platform { Clock = p.Clock, Random = p.Random, Secrets = p.Secrets, Files = p.Files, Processes = units, Out = p.Out, Env = new Env(new Dictionary<string, string>()) };
        desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, keys, Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        fake = StartFake(out fakePort);
        stream = new ScreenStream(platform, rig.Memory, port: fakePort, sleep: s =>
        {
            now += s;
            return Task.CompletedTask;
        }, now: () => now);
        stream.Probe = () => Task.FromResult(probe);
        control = new RemoteControl(desktop, rig.Memory, () => now) { Screen = stream };
        rig.Memory.SetState("desktop_on", "1");
    }

    public void Dispose()
    {
        fake.StopAsync().GetAwaiter().GetResult();
        SteamGuard.Control = null;
        SteamGuard.Until = 0;
        SteamGuard.Up = null;
        RemoteControl.Instance = null;
        ScreenStream.Instance = null;
        Directory.Delete(tmp, true);
    }

    WebApplication StartFake(out int port)
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = b.Build();
        app.UseWebSockets();
        app.Run(async ctx =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            if (ctx.WebSockets.IsWebSocketRequest)
            {
                fakeOrigins.Add(ctx.Request.Headers.Origin.ToString());
                using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                var buf = new byte[4096];
                while (true)
                {
                    var got = await ws.ReceiveAsync(buf, ctx.RequestAborted);
                    if (got.MessageType == WebSocketMessageType.Close) break;
                    await ws.SendAsync(buf.AsMemory(0, got.Count), got.MessageType, got.EndOfMessage, ctx.RequestAborted);
                }
                return;
            }
            if (path is "/" or "/index.html")
            {
                ctx.Response.ContentType = "text/html";
                ctx.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
                await ctx.Response.WriteAsync(Html);
                return;
            }
            if (path == "/assets/a.js")
            {
                ctx.Response.ContentType = "text/javascript";
                await ctx.Response.Body.WriteAsync(new byte[] { 1, 2, 3, 250 });
                return;
            }
            ctx.Response.StatusCode = 404;
        });
        app.StartAsync().GetAwaiter().GetResult();
        port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return app;
    }

    [Fact]
    public async Task Start_asks_systemd_then_waits_for_the_port()
    {
        probe = false;
        var starting = stream.Start();
        Assert.False(await starting);
        Assert.Equal(["sudo", "-n", "systemctl", "start", ScreenStream.DefaultUnit], units.Calls[0]);
        Assert.Equal(["sudo", "-n", "systemctl", "stop", ScreenStream.DefaultUnit], units.Calls[^1]);
        Assert.False(stream.Up);
        Assert.Contains("in time", stream.Problem);
        Assert.True(now >= 1000 + ScreenStream.StartWait);
        probe = true;
        Assert.True(await stream.Start());
        Assert.True(stream.Up);
    }

    [Fact]
    public async Task A_missing_unit_never_blocks_control()
    {
        units.Code = 5;
        units.Err = "Failed to start cinder-selkies.service: Unit cinder-selkies.service not found.\nmore";
        var text = await control.Start(10);
        Assert.Equal("control on for 10 minutes", text);
        Assert.True(control.Active);
        Assert.False(stream.Up);
        Assert.Contains("not found", stream.Problem);
        Assert.DoesNotContain("more", stream.Problem);
        var status = control.Status();
        Assert.Equal(false, (bool?)status["screen"]!["up"]);
    }

    [Fact]
    public async Task Switched_off_never_touches_systemd()
    {
        rig.Memory.SetState(ScreenStream.EnabledKey, "0");
        await control.Start(10);
        Assert.Empty(units.Calls);
        Assert.False(stream.Up);
        Assert.True(control.Active);
    }

    [Fact]
    public async Task End_stops_the_stream_before_keys_are_released_and_drops_sockets()
    {
        await control.Start(10);
        Assert.True(stream.Up);
        var token = stream.Track(out var release);
        order.Clear();
        await control.End();
        Assert.True(token.IsCancellationRequested);
        release();
        Assert.False(stream.Up);
        Assert.Equal("unit stop", order[0]);
        Assert.Contains("x xdotool mouseup", order);
        Assert.True(order.IndexOf("unit stop") < order.IndexOf("x xdotool mouseup"));
    }

    [Fact]
    public async Task Expiry_stops_it_too_and_a_stray_stream_is_stopped_by_the_tick()
    {
        await control.Start(1);
        now += 61;
        await control.Tick();
        Assert.False(control.Active);
        Assert.False(stream.Up);
        Assert.Equal("stop", units.Calls[^1][^2]);
        probe = true;
        Assert.True(await stream.Start());
        units.Calls.Clear();
        await control.Tick();
        Assert.False(stream.Up);
        Assert.Single(units.Calls);
    }

    static (HttpClient Http, string Address, WebApplication Server) Serve(Dash d, ScreenProxy proxy)
    {
        var server = Kestrel.Start(d.App(), "127.0.0.1", 0, null, raw: proxy.Handle).GetAwaiter().GetResult();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }), address, server);
    }

    static async Task<HttpResponseMessage> Get(HttpClient http, string url, Dictionary<string, string>? headers = null, string method = "GET")
    {
        var m = new HttpRequestMessage(new HttpMethod(method), url);
        foreach (var kv in headers ?? new()) m.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        return await http.SendAsync(m);
    }

    static readonly Dictionary<string, string> Key1 = new() { ["X-Cinder-Key"] = Key };

    [Fact]
    public async Task Proxy_serves_the_client_only_to_the_owner_while_control_runs()
    {
        using var t = Build(rig.Memory);
        var proxy = new ScreenProxy(t.D, stream);
        var (http, address, server) = Serve(t.D, proxy);
        try
        {
            var url = address + "/cinder/screen/s/";
            Assert.Equal(401, (int)(await Get(http, url)).StatusCode);
            Assert.Equal(401, (int)(await Get(http, url, new() { ["X-Cinder-Key"] = "nope" })).StatusCode);
            Assert.Equal(403, (int)(await Get(http, url, new() { ["X-Cinder-Key"] = Key, ["Remote-User"] = "mia" })).StatusCode);
            var idle = await Get(http, url, Key1);
            Assert.Equal(409, (int)idle.StatusCode);
            Assert.Contains("control isn't running", await idle.Content.ReadAsStringAsync());

            probe = false;
            await control.Start(10);
            Assert.Equal(503, (int)(await Get(http, url, Key1)).StatusCode);
            probe = true;
            Assert.True(await stream.Start());

            var owner = new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["Remote-User"] = "ned" };
            var page = await Get(http, url, owner);
            Assert.Equal(200, (int)page.StatusCode);
            var body = await page.Content.ReadAsStringAsync();
            Assert.Contains("<style id=\"cs-hide\">", body);
            Assert.True(body.IndexOf("cs-hide", StringComparison.Ordinal) < body.IndexOf("</head>", StringComparison.Ordinal));
            Assert.Contains("./assets/a.js", body);
            Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
            Assert.False(page.Headers.Contains("Content-Security-Policy"));
            Assert.False(page.Headers.Contains("X-Frame-Options"));

            var asset = await Get(http, url + "assets/a.js", Key1);
            Assert.Equal([1, 2, 3, 250], await asset.Content.ReadAsByteArrayAsync());
            Assert.Equal("text/javascript", asset.Content.Headers.ContentType?.MediaType);

            var bare = await Get(http, address + "/cinder/screen/s?x=1", Key1);
            Assert.Equal((308, "/cinder/screen/s/?x=1"), ((int)bare.StatusCode, bare.Headers.Location?.OriginalString));

            Assert.Equal(404, (int)(await Get(http, url + "api/files", Key1)).StatusCode);
            Assert.Equal(404, (int)(await Get(http, url + "api/upload", Key1)).StatusCode);
            Assert.Equal(404, (int)(await Get(http, url + "nope.css", Key1)).StatusCode);
            Assert.Equal(405, (int)(await Get(http, url, Key1, "POST")).StatusCode);

            await control.End();
            Assert.Equal(409, (int)(await Get(http, url, Key1)).StatusCode);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    static async Task<ClientWebSocket> Connect(string address, string path, string? origin, string? protocol = null)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("X-Cinder-Key", Key);
        ws.Options.SetRequestHeader("Remote-User", "ned");
        if (origin != null) ws.Options.SetRequestHeader("Origin", origin);
        if (protocol != null) ws.Options.AddSubProtocol(protocol);
        await ws.ConnectAsync(new Uri(address.Replace("http", "ws") + path), CancellationToken.None);
        return ws;
    }

    static async Task<(WebSocketMessageType Type, byte[] Data)> Read(ClientWebSocket ws)
    {
        var buf = new byte[70000];
        var n = 0;
        while (true)
        {
            var got = await ws.ReceiveAsync(buf.AsMemory(n), new CancellationTokenSource(5000).Token);
            n += got.Count;
            if (got.MessageType == WebSocketMessageType.Close) return (got.MessageType, []);
            if (got.EndOfMessage) return (got.MessageType, buf[..n]);
        }
    }

    [Fact]
    public async Task Websocket_frames_cross_both_ways_and_stop_when_control_ends()
    {
        using var t = Build(rig.Memory);
        var (http, address, server) = Serve(t.D, new ScreenProxy(t.D, stream));
        try
        {
            await control.Start(10);
            var host = new Uri(address).Authority;
            using var ws = await Connect(address, "/cinder/screen/s/api/websockets?x=1", "http://" + host);
            await ws.SendAsync(Encoding.UTF8.GetBytes("hello"), WebSocketMessageType.Text, true, CancellationToken.None);
            var text = await Read(ws);
            Assert.Equal((WebSocketMessageType.Text, "hello"), (text.Type, Encoding.UTF8.GetString(text.Data)));
            var big = Enumerable.Range(0, 60000).Select(i => (byte)(i % 251)).ToArray();
            await ws.SendAsync(big, WebSocketMessageType.Binary, true, CancellationToken.None);
            var bin = await Read(ws);
            Assert.Equal(WebSocketMessageType.Binary, bin.Type);
            Assert.Equal(big, bin.Data);
            Assert.Equal("http://127.0.0.1:" + fakePort, fakeOrigins[0]);
            Assert.Equal(1, stream.Open);

            await control.End();
            await Assert.ThrowsAnyAsync<WebSocketException>(() => Read(ws));
            await Task.Delay(100);
            Assert.Equal(0, stream.Open);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task Websocket_refuses_other_sites_wrong_keys_and_a_fourth_viewer()
    {
        using var t = Build(rig.Memory);
        var (http, address, server) = Serve(t.D, new ScreenProxy(t.D, stream));
        try
        {
            await control.Start(10);
            var host = new Uri(address).Authority;
            var path = "/cinder/screen/s/api/websockets";
            var other = await Assert.ThrowsAsync<WebSocketException>(() => Connect(address, path, "https://evil.example"));
            Assert.Contains("403", other.Message);
            using var bad = new ClientWebSocket();
            bad.Options.SetRequestHeader("X-Cinder-Key", "wrong");
            var denied = await Assert.ThrowsAsync<WebSocketException>(() => bad.ConnectAsync(new Uri(address.Replace("http", "ws") + path), CancellationToken.None));
            Assert.Contains("401", denied.Message);
            var held = new List<ClientWebSocket>();
            for (var i = 0; i < ScreenProxy.MaxSockets; i++) held.Add(await Connect(address, path, "http://" + host));
            var fourth = await Assert.ThrowsAsync<WebSocketException>(() => Connect(address, path, "http://" + host));
            Assert.Contains("429", fourth.Message);
            foreach (var w in held) w.Dispose();
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task Websocket_without_an_origin_header_is_fine()
    {
        using var t = Build(rig.Memory);
        var (http, address, server) = Serve(t.D, new ScreenProxy(t.D, stream));
        try
        {
            await control.Start(10);
            using var ws = await Connect(address, "/cinder/screen/s/api/websockets", null);
            Assert.Equal(WebSocketState.Open, ws.State);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task Wrapper_page_and_the_switch_route()
    {
        var ui = Path.Join(tmp, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Join(ui, "screen.html"), "<style nonce=\"__NONCE__\">__CSS__</style><body data-base=\"__BASE__\" data-csrf=\"__CSRF__\"><script nonce=\"__NONCE__\">__JS__</script>");
        File.WriteAllText(Path.Join(ui, "screen.css"), "body{}");
        File.WriteAllText(Path.Join(ui, "screen.js"), "var x=1;");
        var keep = WebUi.Here;
        WebUi.Here = ui;
        try
        {
            using var t = Build(rig.Memory);
            var r = Run(t.D, async c =>
            {
                var page = await c.Get("/cinder/screen", Key1);
                var off = await Post(c, t.D, "/api/control/selkies", new Row { ["on"] = false });
                var bad = await Post(c, t.D, "/api/control/selkies", new Row { ["on"] = "yes" });
                var anon = await c.Get("/cinder/screen");
                return (page, off, bad, anon);
            });
            Assert.Equal(200, r.page.Status);
            var html = Encoding.UTF8.GetString(r.page.Body);
            Assert.Contains("data-base=\"/cinder\"", html);
            Assert.Contains("var x=1;", html);
            Assert.DoesNotContain("__", html);
            Assert.Contains("frame-ancestors 'none'", r.page.Header("Content-Security-Policy")!);
            Assert.Equal(200, r.off.Status);
            Assert.Equal("0", rig.Memory.GetState(ScreenStream.EnabledKey));
            Assert.Equal(400, r.bad.Status);
            Assert.Equal(401, r.anon.Status);
        }
        finally
        {
            WebUi.Here = keep;
        }
    }
}
