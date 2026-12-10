using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class AvatarHttpTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-face-").FullName;
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly Memory memory = new(":memory:");

    public AvatarHttpTests() => Avatar.Bus = bus;

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        memory.Dispose();
        Directory.Delete(tmp, true);
    }

    static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFF;
    }

    static void Chunk(Stream s, string type, byte[] body)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, body.Length);
        s.Write(len);
        var tb = System.Text.Encoding.ASCII.GetBytes(type).Concat(body).ToArray();
        s.Write(tb);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(tb));
        s.Write(crc);
    }

    static void Png(string path, int w, int h, bool gray = false)
    {
        using var f = File.Create(path);
        f.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1a, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, w);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 8;
        head[9] = (byte)(gray ? 0 : 6);
        Chunk(f, "IHDR", head);
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
        {
            var row = new byte[1 + w * (gray ? 1 : 4)];
            for (var y = 0; y < h; y++) z.Write(row);
        }
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    static JsonArray Arr(params object[] xs) => new(xs.Select(x => PyJson.FromPlain(x)).ToArray());

    static void BuildAtlas(string folder)
    {
        const int W = 360, H = 480;
        Png(Path.Combine(folder, "base.png"), W, H);
        string[] mouths = ["closed", "a", "i", "o", "e", "smile", "sad", "laugh"];
        foreach (var k in mouths) Png(Path.Combine(folder, Py.F("mouth_%s.png", k)), 50, 28);
        string[] eyes = ["open", "half", "closed", "wide", "happy", "sad"];
        foreach (var k in eyes)
        {
            Png(Path.Combine(folder, Py.F("eye_%s_l.png", k)), 44, 26);
            Png(Path.Combine(folder, Py.F("eye_%s_r.png", k)), 44, 26);
        }
        Png(Path.Combine(folder, "blush.png"), 140, 24);
        var vis = new JsonObject();
        foreach (var k in mouths) vis[k] = Py.F("mouth_%s.png", k);
        var states = new JsonObject();
        foreach (var k in eyes) states[k] = new JsonObject { ["left"] = Py.F("eye_%s_l.png", k), ["right"] = Py.F("eye_%s_r.png", k) };
        var atlas = new JsonObject
        {
            ["version"] = 1, ["size"] = Arr(W, H), ["base"] = "base.png", ["anchor"] = Arr(180, 290),
            ["mouth"] = new JsonObject { ["rect"] = Arr(155, 230, 50, 28), ["feather"] = 4, ["visemes"] = vis, ["mask"] = "mouth_mask.png" },
            ["eyes"] = new JsonObject { ["rects"] = new JsonObject { ["left"] = Arr(120, 170, 44, 26), ["right"] = Arr(196, 170, 44, 26) }, ["feather"] = 3, ["split"] = true, ["states"] = states, ["mask"] = "eyes_mask.png" },
            ["blush"] = new JsonObject { ["rect"] = Arr(110, 200, 140, 24), ["file"] = "blush.png" },
            ["ears"] = new JsonObject
            {
                ["left"] = new JsonObject { ["poly"] = new JsonArray(Arr(100, 130), Arr(110, 40), Arr(160, 100)), ["pivot"] = Arr(130, 115) },
                ["right"] = new JsonObject { ["poly"] = new JsonArray(Arr(200, 100), Arr(250, 40), Arr(260, 130)), ["pivot"] = Arr(230, 115) },
            },
            ["tail"] = new JsonObject { ["poly"] = new JsonArray(Arr(250, 330), Arr(330, 250), Arr(345, 160), Arr(320, 150), Arr(300, 240), Arr(240, 310)), ["pivot"] = Arr(245, 320), ["segments"] = 4 },
            ["hair"] = new JsonObject { ["poly"] = new JsonArray(Arr(85, 140), Arr(275, 140), Arr(275, 80), Arr(85, 80)), ["pivot"] = Arr(180, 90) },
        };
        Png(Path.Combine(folder, "eyes_mask.png"), 44, 26, gray: true);
        Png(Path.Combine(folder, "mouth_mask.png"), 50, 28, gray: true);
        File.WriteAllText(Path.Combine(folder, "atlas.json"), PyJson.Dumps(atlas, JsonStyle.Default with { Indent = 1 }));
    }

    T Serve<T>(Func<LocalClient, Dash, Task<T>> fn, string? token = null)
    {
        BuildAtlas(tmp);
        File.Copy(Path.Join(tmp, "base.png"), Path.Join(tmp, "secret.png"));
        var env = new Dictionary<string, string> { ["AVATAR_DIR"] = tmp };
        if (token != null) env["WEB_AVATAR_TOKEN"] = token;
        var d = Dash(memory);
        var app = WebApp.BuildApp(d, env);
        var c = new LocalClient(app) { RunStartup = false };
        try
        {
            return fn(c, d).GetAwaiter().GetResult();
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    static Dictionary<string, string> AskH(Dash d)
    {
        var h = Ask;
        foreach (var kv in Csrf(d)) h[kv.Key] = kv.Value;
        return h;
    }

    static async Task<(JsonNode Info, string Token)> GetToken(LocalClient c)
    {
        var info = (await c.Get("/cinder/api/avatar", K)).Json!;
        return (info, ((string)info["url"]!).Split("token=")[1].Split("&")[0]);
    }

    [Fact]
    public void Token_only_opens_the_three_routes()
    {
        var o = Serve(async (c, d) =>
        {
            var o = new Dictionary<string, object?>();
            var (info, tok) = await GetToken(c);
            o["info"] = info;
            o["tok"] = tok;
            var q = "?token=" + tok;
            foreach (var p in new[] { "/cinder/avatar", "/cinder/avatar/assets/atlas.json", "/cinder/avatar/assets/base.png", "/avatar/assets/mouth_a.png" })
            {
                var r = await c.Get(p + q);
                o[p] = (r.Status, r.Header("Content-Type"), r.Header("X-Content-Type-Options"));
            }
            var page = await c.Get("/cinder/avatar" + q);
            o["csp"] = page.Header("Content-Security-Policy");
            o["xfo"] = page.Header("X-Frame-Options");
            o["body"] = page.Text;
            foreach (var p in new[] { "/cinder/api/status", "/cinder/", "/cinder/api/avatar", "/cinder/api/logs", "/cinder/api/memory" })
                o["other " + p] = (await c.Get(p + q)).Status;
            var ask = new Dictionary<string, string> { ["X-Cinder-Ask"] = "1" };
            o["post"] = (await c.Post("/cinder/api/avatar/test" + q, new Row { ["kind"] = "idle" }, ask)).Status;
            o["post_token"] = (await c.Post("/cinder/api/avatar/token" + q, new Row(), ask)).Status;
            foreach (var p in new[] { "/cinder/avatar", "/cinder/avatar/events", "/cinder/avatar/assets/atlas.json" })
            {
                o["bad " + p] = (await c.Get(p + "?token=" + new string('x', tok.Length))).Status;
                o["empty " + p] = (await c.Get(p + "?token=")).Status;
                o["none " + p] = (await c.Get(p)).Status;
                o["unicode " + p] = (await c.Get(p + "?token=%C3%A9")).Status;
            }
            o["gate user"] = (await c.Get("/cinder/avatar" + q, new Dictionary<string, string> { ["Remote-User"] = "mia" })).Status;
            o["key page"] = (await c.Get("/cinder/avatar", K)).Status;
            o["key bad token"] = (await c.Get("/cinder/avatar?token=nope", K)).Status;
            return o;
        });
        var tok = (string)o["tok"]!;
        Assert.True(tok.Length >= 60 && memory.GetState("avatar_token") == tok);
        var info = (JsonNode)o["info"]!;
        Assert.StartsWith("http://198.51.100.140:", (string)info["url"]!);
        Assert.True(info["problems"]!.AsArray().Count == 0 && !(bool)info["fixed"]!);
        var pageRow = ((int, string?, string?))o["/cinder/avatar"]!;
        Assert.True(pageRow.Item1 == 200 && pageRow.Item2!.StartsWith("text/html"));
        Assert.Equal((200, "application/json", "nosniff"), ((int, string?, string?))o["/cinder/avatar/assets/atlas.json"]!);
        Assert.Equal((200, "image/png", "nosniff"), ((int, string?, string?))o["/cinder/avatar/assets/base.png"]!);
        Assert.Equal(200, (((int, string?, string?))o["/avatar/assets/mouth_a.png"]!).Item1);
        var csp = (string)o["csp"]!;
        Assert.True(csp.Contains("frame-ancestors 'self'") && csp.Contains("script-src 'nonce-") && (string?)o["xfo"] == "SAMEORIGIN");
        var body = (string)o["body"]!;
        Assert.True(!body.Contains("__") && body.Contains("AvatarCore") && body.Contains("<script nonce="));
        foreach (var (k, v) in o)
            if (k.StartsWith("other ") || k.StartsWith("bad ") || k.StartsWith("empty ") || k.StartsWith("none ") || k.StartsWith("unicode "))
                Assert.True((int)v! == 401, k);
        Assert.True((int)o["post"]! == 401 && (int)o["post_token"]! == 401);
        Assert.Equal(403, (int)o["gate user"]!);
        Assert.True((int)o["key page"]! == 200 && (int)o["key bad token"]! == 401);
    }

    [Fact]
    public void Assets_whitelist_and_traversal()
    {
        var o = Serve(async (c, d) =>
        {
            var o = new Dictionary<string, int>();
            foreach (var n in new[] { "secret.png", "..%2fcinder.env", "%2e%2e%2fatlas.json", ".hidden.png", "base.png%00", "atlas.json.bak", "BASE.PNG" })
                o[n] = (await c.Get("/cinder/avatar/assets/" + n, K)).Status;
            o["deep"] = (await c.Get("/cinder/avatar/assets/../../api/status", K)).Status;
            o["ok"] = (await c.Get("/cinder/avatar/assets/blush.png", K)).Status;
            return o;
        });
        Assert.Equal(200, o["ok"]);
        Assert.Contains(o["deep"], new[] { 200, 404 });
        o.Remove("ok");
        o.Remove("deep");
        Assert.All(o, kv => Assert.True(kv.Value == 404, kv.Key));
    }

    [Fact]
    public void Traversal_does_not_leak_via_token()
    {
        var (status, text) = Serve(async (c, d) =>
        {
            var (_, tok) = await GetToken(c);
            var r = await c.Get("/cinder/avatar/assets/../../api/status?token=" + tok);
            return (r.Status, r.Text);
        });
        Assert.True(status is 401 or 404 && !text.Contains("uptime"));
    }

    [Fact]
    public void New_token_kills_the_old_one()
    {
        var (old, fresh, a, b) = Serve(async (c, d) =>
        {
            var (_, old) = await GetToken(c);
            var r = await c.Post("/cinder/api/avatar/token", new Row(), AskH(d));
            var fresh = ((string)r.Json!["url"]!).Split("token=")[1].Split("&")[0];
            return (old, fresh, (await c.Get("/cinder/avatar?token=" + old)).Status, (await c.Get("/cinder/avatar?token=" + fresh)).Status);
        });
        Assert.True(old != fresh && a == 401 && b == 200);
    }

    [Fact]
    public void Fixed_token_from_env()
    {
        var fixedToken = new string('f', 64);
        var (status, ok, shown) = Serve(async (c, d) =>
        {
            var r = await c.Post("/cinder/api/avatar/token", new Row(), AskH(d));
            return (r.Status, (await c.Get("/cinder/avatar?token=" + fixedToken)).Status, (await GetToken(c)).Token);
        }, token: fixedToken);
        Assert.True(status == 400 && ok == 200 && shown == fixedToken);
        Assert.Null(memory.GetState("avatar_token"));
    }

    static List<JsonNode> Events(string text)
    {
        var got = new List<JsonNode>();
        foreach (var block in text.Split("\n\n"))
            foreach (var row in block.Split("\n"))
                if (row.StartsWith("data: ")) got.Add(JsonNode.Parse(row[6..])!);
        return got;
    }

    [Fact]
    public void Sse_stream_replays_and_gets_test_events()
    {
        bus.Publish(new JsonObject { ["type"] = "mood", ["mood"] = "smug" });
        var (headers, events, sent, bad, rest) = Serve(async (c, d) =>
        {
            var (_, tok) = await GetToken(c);
            var stream = c.Get("/cinder/avatar/events?token=" + tok);
            var r = await c.Post("/cinder/api/avatar/test", new Row { ["kind"] = "speak", ["text"] = "[laugh] hey chat" }, AskH(d));
            var bad = (await c.Post("/cinder/api/avatar/test", new Row { ["kind"] = "mood", ["mood"] = "evil" }, AskH(d))).Status;
            await c.Post("/cinder/api/avatar/test", new Row { ["kind"] = "react", ["emoji"] = "🔥" }, AskH(d));
            for (var i = 0; i < 200 && bus.Subs.Any(s => !s.Empty); i++) await Task.Delay(5);
            await Task.Delay(20);
            bus.Close();
            var resp = await stream;
            var text = resp.Text;
            var last = text.LastIndexOf("data: ", StringComparison.Ordinal);
            var rest = text[(text.IndexOf("\n\n", last, StringComparison.Ordinal) + 2)..];
            return (resp.ContentType, Events(text), r.Json!, bad, rest);
        });
        Assert.StartsWith("text/event-stream", headers);
        var first = events[0];
        Assert.Equal(new JsonObject { ["t"] = first["t"]!.DeepClone(), ["type"] = "mood", ["mood"] = "smug" }.ToJsonString(), first.ToJsonString());
        Assert.Equal("{\"sent\":true,\"viewers\":1}", sent.ToJsonString());
        Assert.Equal(400, bad);
        var more = events.Skip(1).ToList();
        Assert.True((string?)more[0]["type"] == "speak" && (string?)more[0]["emotion"] == "laugh" && (string?)more[0]["tag"] == "laugh" && (long)more[0]["text_len"]! == 8);
        Assert.True(more[0]["env"]!.AsArray().Count > 0 && (long)more[0]["start_ms"]! >= (long)more[0]["t"]!);
        Assert.Equal(new JsonObject { ["t"] = more[1]["t"]!.DeepClone(), ["type"] = "react", ["emoji"] = "🔥" }.ToJsonString(), more[1].ToJsonString());
        Assert.Equal(3, events.Count);
        Assert.Equal("", rest);
        Assert.Empty(bus.Subs);
    }

    [Fact]
    public void Page_parts_have_placeholders()
    {
        _ = Dash(memory);
        var (page, css, core, menu, js) = Face.PageParts();
        foreach (var k in new[] { "__CSS__", "__CORE__", "__MENU__", "__JS__", "__NONCE__" }) Assert.Contains(k, page);
        foreach (var part in new[] { page, css, core, menu, js }) Assert.True(!part.Contains("https://") && !part.Contains("http://"));
    }
}
