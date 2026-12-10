using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class KestrelTests : IDisposable
{
    readonly Memory memory = new(":memory:");
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;

    public KestrelTests() => Avatar.Bus = bus;

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        memory.Dispose();
    }

    static HttpRequestMessage Msg(string method, string url, Dictionary<string, string>? headers = null, byte[]? body = null)
    {
        var m = new HttpRequestMessage(new HttpMethod(method), new Uri(url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }));
        if (body != null)
        {
            m.Content = new ByteArrayContent(body);
            m.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        }
        foreach (var kv in headers ?? new())
            if (!m.Headers.TryAddWithoutValidation(kv.Key, kv.Value)) m.Content?.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        return m;
    }

    [Fact]
    public async Task Real_server_matches_the_router()
    {
        using var t = Build(memory);
        var d = t.D;
        var app = WebApp.BuildApp(d, new Dictionary<string, string>());
        var server = await Kestrel.Start(app, "127.0.0.1", 0, null);
        try
        {
            var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
            var key = new Dictionary<string, string> { ["X-Cinder-Key"] = Key };

            var page = await http.SendAsync(Msg("GET", address + "/cinder/", key));
            var pageBody = await page.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("cinder_csrf=", string.Join(";", page.Headers.GetValues("Set-Cookie")));
            var csp = string.Join(";", page.Headers.GetValues("Content-Security-Policy"));
            var nonce = csp.Split("'nonce-")[1].Split("'")[0];
            Assert.Contains(Py.F("<script nonce=\"%s\">", nonce), pageBody);

            var head = await http.SendAsync(Msg("HEAD", address + "/cinder/health", key));
            Assert.Equal(0, (await head.Content.ReadAsByteArrayAsync()).Length);

            var bare = await http.SendAsync(Msg("GET", address + "/cinder", key));
            Assert.Equal((302, "/cinder/"), ((int)bare.StatusCode, bare.Headers.Location?.OriginalString));

            var peek = await http.SendAsync(Msg("GET", address + "/cinder/api/gallery/..%2Fc.db", key));
            Assert.Equal(404, (int)peek.StatusCode);

            var dots = await http.SendAsync(Msg("GET", address + "/cinder/watch/../api/status", new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["Remote-User"] = "mia" }));
            Assert.Equal(403, (int)dots.StatusCode);

            var auth = Auth(d);
            var huge = await http.SendAsync(Msg("POST", address + "/cinder/api/facts/add", auth, Encoding.UTF8.GetBytes(Py.JsonDumps(new Row { ["text"] = new string('x', 70000) }))));
            Assert.Equal(413, (int)huge.StatusCode);

            var ok = await http.SendAsync(Msg("POST", address + "/cinder/api/facts/add", Auth(d), Encoding.UTF8.GetBytes(Py.JsonDumps(new Row { ["text"] = "bo likes trains" }))));
            Assert.Equal(200, (int)ok.StatusCode);
            Assert.StartsWith("application/json", ok.Content.Headers.ContentType!.ToString());
            Assert.True(JsonNode.Parse(await ok.Content.ReadAsStringAsync())!["id"] != null);

            var info = JsonNode.Parse(await (await http.SendAsync(Msg("GET", address + "/cinder/api/avatar", key))).Content.ReadAsStringAsync())!;
            var tok = ((string)info["url"]!).Split("token=")[1].Split("&")[0];
            var events = await http.SendAsync(Msg("GET", address + "/cinder/avatar/events?token=" + tok), HttpCompletionOption.ResponseHeadersRead);
            Assert.StartsWith("text/event-stream", events.Content.Headers.ContentType!.ToString());
            using var stream = await events.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream);
            Assert.Equal("retry: 2000", await reader.ReadLineAsync());
            Assert.Equal("", await reader.ReadLineAsync());
            bus.Publish(new JsonObject { ["type"] = "react", ["emoji"] = "🔥" });
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("data: ", line);
            Assert.Equal("react", (string?)JsonNode.Parse(line![6..])!["type"]);
            bus.Close();
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
