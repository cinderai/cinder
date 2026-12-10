using System.Net;
using System.Net.WebSockets;
using System.Text;
using Cinder.Core;
using Cinder.Core.Bridge;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cinder.Web;

public sealed class BridgeServer : IAsyncDisposable
{
    public const int TooBig = 1009;
    public const int Full = 1013;

    readonly BridgeBus bus;
    readonly EventLoop? loop;
    readonly SemaphoreSlim gate = new(1, 1);
    WebApplication? app;

    BridgeServer(BridgeBus bus, EventLoop? loop)
    {
        this.bus = bus;
        this.loop = loop;
    }

    public string Address { get; private set; } = "";

    public static async Task<BridgeServer> Start(BridgeBus bus, EventLoop? loop = null, int? port = null)
    {
        var server = new BridgeServer(bus, loop);
        var o = bus.Options;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 4096;
            k.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            k.Listen(IPAddress.TryParse(o.Bind, out var ip) ? ip : IPAddress.Loopback, port ?? o.Port);
        });
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.Run(server.Handle);
        await app.StartAsync();
        server.app = app;
        server.Address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() ?? "";
        return server;
    }

    async Task<T> OnBus<T>(Func<Task<T>> work)
    {
        if (loop != null) return await loop.Invoke(work);
        await gate.WaitAsync();
        try
        {
            return await work();
        }
        finally
        {
            gate.Release();
        }
    }

    Task OnBus(Func<Task> work) => OnBus(async () =>
    {
        await work();
        return true;
    });

    static string? TokenOf(HttpRequest req)
    {
        var auth = req.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return auth["Bearer ".Length..].Trim();
        return req.Query.TryGetValue("token", out var q) ? q.ToString() : null;
    }

    async Task Handle(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = 426;
            http.Response.ContentType = "text/plain; charset=utf-8";
            await http.Response.WriteAsync("Cinder API: connect with a websocket, see docs/api.md\n");
            return;
        }
        var origin = http.Request.Headers.Origin.ToString();
        var token = TokenOf(http.Request);
        var admit = await OnBus(() => Task.FromResult(bus.Admit(origin, token)));
        if (!admit.Ok)
        {
            http.Response.StatusCode = admit.Status;
            http.Response.ContentType = "text/plain; charset=utf-8";
            await http.Response.WriteAsync(admit.Why + "\n");
            return;
        }
        using var ws = await http.WebSockets.AcceptWebSocketAsync();
        var link = new SocketLink(ws, http.Connection.Id);
        var client = await OnBus(() => Task.FromResult(bus.Open(link)));
        if (client == null)
        {
            await link.Close(Full, "too many apps connected");
            return;
        }
        try
        {
            await Pump(ws, link, http.RequestAborted);
        }
        catch (Exception err) when (err is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            await OnBus(() =>
            {
                bus.Closed(link);
                return Task.CompletedTask;
            });
        }
    }

    async Task Pump(WebSocket ws, SocketLink link, CancellationToken ct)
    {
        var max = bus.Options.MaxBytes;
        var buf = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (ws.State == WebSocketState.Open && !link.Closed)
        {
            var got = await ws.ReceiveAsync(buf, ct);
            if (got.MessageType == WebSocketMessageType.Close)
            {
                await link.Close((int)WebSocketCloseStatus.NormalClosure, "bye");
                return;
            }
            if (ms.Length + got.Count > max)
            {
                await link.Close(TooBig, "message too big");
                return;
            }
            ms.Write(buf, 0, got.Count);
            if (!got.EndOfMessage) continue;
            var text = got.MessageType == WebSocketMessageType.Text ? Decode(ms) : null;
            ms.SetLength(0);
            if (text == null) continue;
            await OnBus(() => bus.Receive(link, text));
        }
    }

    static string? Decode(MemoryStream ms)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await OnBus(() => bus.Stop());
        if (app != null)
        {
            using var cut = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(cut.Token);
            await app.DisposeAsync();
        }
        gate.Dispose();
    }

    sealed class SocketLink(WebSocket ws, string id) : IBridgeLink
    {
        readonly SemaphoreSlim sending = new(1, 1);

        public string Id { get; } = id;
        public bool Closed { get; private set; }

        public async Task Send(string text)
        {
            await sending.WaitAsync();
            try
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                sending.Release();
            }
        }

        public async Task Close(int code, string why)
        {
            if (Closed) return;
            Closed = true;
            try
            {
                if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await ws.CloseOutputAsync((WebSocketCloseStatus)code, why, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception e) when (e is WebSocketException or TimeoutException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }
    }
}
