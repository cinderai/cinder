using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public partial class DashTabsTests : IDisposable
{
    readonly Memory memory = new(":memory:");
    readonly List<Tabs> made = new();

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    Tabs Make()
    {
        var t = Build(memory);
        made.Add(t);
        return t;
    }

    static readonly string[] Gets = ["/api/status", "/api/strip", "/api/overview", "/api/chat", "/api/members?q=m", "/api/voice", "/api/profile",
        "/api/images", "/api/memory", "/api/memory?q=cat", "/api/training/count", "/api/persona", "/api/tools",
        "/api/logs", "/api/logs.txt", "/api/gpu", "/api/server", "/api/talk", "/api/session", "/api/sim", "/health", "/", "/api/refs",
        "/api/training", "/api/training/check", "/api/favs", "/api/favs?sort=old&page=2&q=x", "/api/filter"];

    static HashSet<string> GetRoutes(Dash d) =>
        d.App().Routes.Where(r => r.Method == "GET" && r.Path.StartsWith("/cinder/", StringComparison.Ordinal)).Select(r => r.Path["/cinder".Length..]).ToHashSet();

    static string S(JsonNode? n) => n?.ToJsonString() ?? "null";

    [Fact]
    public void Every_get_route_is_listed()
    {
        var t = Make();
        var listed = Gets.Select(p => p.Split("?")[0]).ToHashSet();
        listed.UnionWith(["/api/gallery/{name}", "/api/refs/file/{name}", "/api/gallery/thumb/{name}", "/api/favs/file/{id}", "/api/favs/thumb/{id}", "/api/train/activity", "/api/training/log", "/api/backfill", "/api/steam", "/api/steam/screen", "/api/launchers", "/api/rpc", "/api/bridge", "/api/control", "/api/control/frame", "/api/mc", "/screen"]);
        Assert.Equal(listed.Order(StringComparer.Ordinal), GetRoutes(t.D).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_route_needs_key()
    {
        var t = Make();
        var app = t.D.App();
        var output = Run(t.D, async c =>
        {
            var o = new List<int>();
            foreach (var r in app.Routes)
            {
                var res = await c.Request(r.Method, r.Path.Replace("{name}", "x.png"), new Dictionary<string, string> { ["X-Cinder-Ask"] = "1", ["Content-Type"] = "application/json" }, "{}"u8.ToArray());
                o.Add(res.Status);
            }
            return o;
        });
        Assert.Equal(new HashSet<int> { 401 }, output.ToHashSet());
    }

    [Fact]
    public void Csrf_double_submit()
    {
        var t = Make();
        var good = t.D.Mint();
        var other = t.D.Mint();
        var forged = "abc.0123456789abcdef0123456789abcdef";
        var output = Run(t.D, async c =>
        {
            var cases = new List<Dictionary<string, string>>
            {
                new(),
                new() { ["X-Cinder-Csrf"] = good },
                new() { ["Cookie"] = "cinder_csrf=" + good },
                new() { ["X-Cinder-Csrf"] = good, ["Cookie"] = "cinder_csrf=" + other },
                new() { ["X-Cinder-Csrf"] = forged, ["Cookie"] = "cinder_csrf=" + forged },
                new() { ["X-Cinder-Csrf"] = good, ["Cookie"] = "cinder_csrf=" + good },
            };
            var o = new List<int>();
            foreach (var extra in cases)
            {
                var h = new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1" };
                foreach (var kv in extra) h[kv.Key] = kv.Value;
                o.Add((await c.Post("/cinder/api/restart", new Row(), h)).Status);
            }
            return o;
        });
        Assert.Equal([403, 403, 403, 403, 403, 200], output);
        var rows = memory.AuditRows();
        Assert.Equal([1L, 0, 0, 0, 0, 0], rows.Select(r => r.Long("ok")));
        Assert.All(rows, r => Assert.Equal("/api/restart", r.Get("action")));
    }

    [Fact]
    public void Page_sets_cookie_and_token()
    {
        var t = Make();
        var r = Run(t.D, c => c.Get("/cinder/", new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Forwarded-Proto"] = "https" }));
        var cookie = r.Header("Set-Cookie")!;
        Assert.True(cookie.Contains("HttpOnly") && cookie.Contains("SameSite=Strict") && cookie.Contains("Secure") && cookie.Contains("Path=/cinder/"));
        var token = cookie.Split("cinder_csrf=")[1].Split(";")[0];
        var body = r.Text;
        Assert.Contains(Py.F("data-csrf=\"%s\"", token), body);
        Assert.Equal(1, (body.Length - body.Replace("<script", "").Length) / "<script".Length);
        Assert.True(!body.Contains("onclick") && !body.Contains("style="));
        Assert.Contains("media-src 'self' blob:", r.Header("Content-Security-Policy"));
        foreach (var tab in new[] { "overview", "chat", "voice", "profile", "images", "memory", "persona", "tools", "logs", "server", "training" })
            Assert.Contains(Py.F("id=\"t-%s\"", tab), body);
    }

    [Fact]
    public void Send_checks()
    {
        var t = Make();
        memory.LogMessage(General, 99, "Cinder", "i love pancakes so much", messageId: 5, isBot: true);
        var clock = t.Clock;
        var output = Run(t.D, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["ok"] = await Post(c, t.D, "/api/send", new Row { ["channel"] = General.ToString(), ["text"] = "hey <@111111111111111111>", ["reply_to"] = "333333333333333333" });
            o["fast"] = await Post(c, t.D, "/api/send", new Row { ["channel"] = General.ToString(), ["text"] = "another one" });
            var cases = new (string, Row)[]
            {
                ("everyone", new Row { ["channel"] = General.ToString(), ["text"] = "hi @everyone" }),
                ("here", new Row { ["channel"] = General.ToString(), ["text"] = "yo @ here" }),
                ("role", new Row { ["channel"] = General.ToString(), ["text"] = "hi <@&555555555555555555>" }),
                ("echo", new Row { ["channel"] = General.ToString(), ["text"] = "I love pancakes so much!" }),
                ("channel", new Row { ["channel"] = "42", ["text"] = "hi" }),
                ("long", new Row { ["channel"] = General.ToString(), ["text"] = new string('x', 1901) }),
                ("empty", new Row { ["channel"] = General.ToString(), ["text"] = "   " }),
                ("type", new Row { ["channel"] = General.ToString(), ["text"] = 5 }),
                ("reply", new Row { ["channel"] = General.ToString(), ["text"] = "ok", ["reply_to"] = "abc" }),
            };
            foreach (var (name, body) in cases)
            {
                clock.Now += 2;
                o[name] = await Post(c, t.D, "/api/send", body);
            }
            clock.Now += 2;
            o["voice_chat"] = await Post(c, t.D, "/api/send", new Row { ["channel"] = VoiceId.ToString(), ["text"] = "in the vc chat" });
            return o;
        });
        Assert.Equal((200, "{\"ok\":true,\"id\":\"1001\"}"), (output["ok"].Status, S(output["ok"].Json)));
        Assert.Equal(new object?[] { "send", General, "hey <@111111111111111111>", 333333333333333333L }, t.Surface.Events[0]);
        Assert.Equal(429, output["fast"].Status);
        foreach (var name in new[] { "everyone", "here", "role", "echo", "channel", "long", "empty", "type", "reply" })
            Assert.True(output[name].Status == 400, name);
        Assert.Equal(200, output["voice_chat"].Status);
    }

    [Fact]
    public void Bad_bodies()
    {
        var t = Make();
        var output = Run(t.D, async c =>
        {
            var h = Auth(t.D);
            var badJson = await c.Post("/cinder/api/facts/add", Encoding.UTF8.GetBytes("{nope"), h);
            var listy = await c.Post("/cinder/api/facts/add", new JsonArray(1), h);
            var huge = await c.Post("/cinder/api/facts/add", new Row { ["text"] = new string('x', 70000) }, h);
            var sw = await c.Post("/cinder/api/switch", new Row { ["name"] = "screen", ["on"] = "yes" }, h);
            var unknown = await c.Post("/cinder/api/switch", new Row { ["name"] = "nukes", ["on"] = true }, h);
            var fact = await c.Post("/cinder/api/facts/edit", new Row { ["id"] = "1", ["text"] = "x" }, h);
            return (badJson.Status, listy.Status, huge.Status, sw.Status, unknown.Status, fact.Status);
        });
        Assert.Equal((400, 400, 413, 400, 400, 400), output);
    }

    [Fact]
    public void Privacy_and_secrets()
    {
        var t = Make();
        var d = t.D;
        memory.LogMessage(General, 7, "mia", "my secret is " + Canary, messageId: 11);
        memory.LogMessage(General, 99, "Cinder", "her own words here", messageId: 12, isBot: true);
        memory.SetOptin(1, true);
        memory.AddFact("mia likes cats");
        d.Board.Redact = new Redactor(Secrets);
        d.Board.Log(Py.F("token in a log line %s and %s", Secrets[0], Secrets[1]));
        d.Board.Add("decision", info: new JsonObject { ["author"] = "mia", ["channel"] = General, ["direct"] = true, ["result"] = "answered", ["tools"] = new JsonArray("reply_to"), ["ms"] = 10 });
        d.Board.Tool("send_message", "error: send_message failed: you can't say that word");
        d.Gallery.Add(Png, "a cat", false);
        var output = Run(d, async c =>
        {
            await Post(c, d, "/api/check/echo", new Row { ["text"] = "my secret is " + Canary, ["against"] = "", ["channel"] = General.ToString() });
            await Post(c, d, "/api/restart");
            var o = new Dictionary<string, (int, string)>();
            foreach (var path in Gets)
            {
                var r = await c.Get("/cinder" + path, DashKit.K);
                o[path] = (r.Status, r.Text);
            }
            var name = d.Gallery.Names()[0];
            var g = await c.Get("/cinder/api/gallery/" + name, DashKit.K);
            o["gallery"] = (g.Status, Encoding.Latin1.GetString(g.Body));
            return o;
        });
        foreach (var (path, (status, text)) in output)
        {
            Assert.True(status == 200, path);
            Assert.DoesNotContain(Canary, text);
            foreach (var secret in Secrets) Assert.DoesNotContain(secret, text);
        }
        Assert.Contains("her own words here", output["/api/chat"].Item2);
        Assert.Contains("mia likes cats", output["/api/memory"].Item2);
        Assert.Equal("[\"mia\"]", S(JsonNode.Parse(output["/api/memory"].Item2)!["consent"]!["names"]));
        Assert.Equal("slur filter", (string?)JsonNode.Parse(output["/api/tools"].Item2)!["blocked"]![0]!["reason"]);
    }

    [Fact]
    public void Check_endpoints_return_flags_only()
    {
        var t = Make();
        memory.LogMessage(General, 99, "Cinder", "wanna play some minecraft later", messageId: 5, isBot: true);
        var o = Run(t.D, async c => new[]
        {
            await Post(c, t.D, "/api/check/slur", new Row { ["text"] = "hello friend" }),
            await Post(c, t.D, "/api/check/slur", new Row { ["text"] = "@everyone look" }),
            await Post(c, t.D, "/api/check/echo", new Row { ["text"] = "Wanna play some Minecraft later?", ["against"] = "", ["channel"] = General.ToString() }),
            await Post(c, t.D, "/api/check/echo", new Row { ["text"] = "the cake is great", ["against"] = "THE CAKE is great!!" }),
        });
        Assert.Equal("{\"blocked\":false,\"reason\":null}", S(o[0].Json));
        Assert.True((bool)o[1].Json!["blocked"]! && ((string)o[1].Json!["reason"]!).Contains("everyone"));
        Assert.Equal("{\"echo\":false,\"repeats_herself\":true}", S(o[2].Json));
        Assert.Equal("{\"echo\":true,\"repeats_herself\":false}", S(o[3].Json));
    }

    [Fact]
    public void Persona_backup_and_revert()
    {
        var t = Make();
        var d = t.D;
        var (diff, saved, again, tab, reverted, bad) = Run(d, async c =>
        {
            var diff = await Post(c, d, "/api/persona/diff", new Row { ["name"] = "persona", ["text"] = "you are cinder\nnew line\n" });
            var saved = await Post(c, d, "/api/persona/save", new Row { ["name"] = "persona", ["text"] = "you are cinder\nnew line\n" });
            t.Clock.Now += 1;
            var again = await Post(c, d, "/api/persona/save", new Row { ["name"] = "persona", ["text"] = "third\n" });
            var tab = await GetJson(c, "/api/persona");
            var reverted = await Post(c, d, "/api/persona/revert", new Row { ["backup"] = (string?)saved.Json!["backup"] });
            var bad = new[]
            {
                await Post(c, d, "/api/persona/save", new Row { ["name"] = "../cinder.env", ["text"] = "x" }),
                await Post(c, d, "/api/persona/revert", new Row { ["backup"] = "../persona.md" }),
                await Post(c, d, "/api/persona/revert", new Row { ["backup"] = "persona-20990101-000000-000.md" }),
            };
            return (diff, saved, again, tab, reverted, bad);
        });
        Assert.True(((string)diff.Json!["diff"]!).Contains("+new line") && (bool)diff.Json!["same"]! == false);
        Assert.True(saved.Status == 200 && ((string)saved.Json!["backup"]!).StartsWith("persona-"));
        var backups = Path.Join(t.Data, "persona-backups");
        Assert.Equal("you are cinder\n", File.ReadAllText(Path.Join(backups, (string)saved.Json!["backup"]!)));
        Assert.Equal("you are cinder\nnew line\n", File.ReadAllText(Path.Join(backups, (string)again.Json!["backup"]!)));
        Assert.Equal(2, tab!["backups"]!.AsArray().Count);
        Assert.Equal(200, reverted.Status);
        Assert.Equal("you are cinder\n", File.ReadAllText(Path.Join(t.Root, "persona.md")));
        Assert.Equal(3, Directory.GetFiles(backups).Length);
        Assert.Equal([400, 404, 404], bad.Select(b => b.Status));
    }

    [Fact]
    public void Profile_owner_override()
    {
        var t = Make();
        var d = t.D;
        memory.SetState("profile_on", "0");
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["first"] = await Post(c, d, "/api/profile/status", new Row { ["kind"] = "playing", ["text"] = "minecraft" });
            o["again"] = await Post(c, d, "/api/profile/status", new Row { ["kind"] = "custom", ["text"] = "napping" });
            o["forced"] = await Post(c, d, "/api/profile/status", new Row { ["kind"] = "custom", ["text"] = "napping", ["force"] = true });
            o["slur"] = await Post(c, d, "/api/profile/bio", new Row { ["text"] = "hi @everyone" });
            o["kind"] = await Post(c, d, "/api/profile/status", new Row { ["kind"] = "streaming", ["text"] = "x" });
            o["name1"] = await Post(c, d, "/api/profile/username", new Row { ["text"] = "ashcat" });
            t.Clock.Now += 700;
            o["name2"] = await Post(c, d, "/api/profile/username", new Row { ["text"] = "embercat" });
            o["name3"] = await Post(c, d, "/api/profile/username", new Row { ["text"] = "sootcat", ["force"] = true });
            o["close"] = await Post(c, d, "/api/profile/username", new Row { ["text"] = "mia", ["force"] = true });
            o["pic"] = await Post(c, d, "/api/profile/picture", new Row { ["kind"] = "avatar", ["data"] = "data:image/png;base64," + Convert.ToBase64String(Png) });
            o["fake"] = await Post(c, d, "/api/profile/picture", new Row { ["kind"] = "banner", ["data"] = Convert.ToBase64String([.. "GIF89a"u8.ToArray(), .. new byte[10]]) });
            o["junk"] = await Post(c, d, "/api/profile/picture", new Row { ["kind"] = "banner", ["data"] = "!!!" });
            o["tab"] = (200, await GetJson(c, "/api/profile"), []);
            return o;
        });
        Assert.Equal(200, o["first"].Status);
        Assert.True(o["again"].Status == 409 && ((string)o["again"].Json!["error"]!).Contains("too recently"));
        Assert.Equal(200, o["forced"].Status);
        Assert.True(o["slur"].Status == 400 && o["kind"].Status == 400);
        Assert.True(o["name1"].Status == 200 && o["name2"].Status == 200);
        Assert.True(o["name3"].Status == 409 && ((string)o["name3"].Json!["error"]!).Contains("twice an hour"));
        Assert.Contains(o["close"].Status, new[] { 400, 409 });
        Assert.Equal(200, o["pic"].Status);
        Assert.True(o["fake"].Status == 400 && o["junk"].Status == 400);
        Assert.Empty(t.Surface.Events);
        Assert.Equal(2, t.Account.Calls.Count(x => (string)x[0] == "presence"));
        var tab = o["tab"].Json!;
        Assert.True((bool)tab["self_edit"]! == false && (long)tab["names_left"]! == 0);
        Assert.Equal("ned (dashboard)", (string?)tab["history"]![0]!["user_name"]);
        Assert.Equal("{\"kind\":\"custom\",\"text\":\"napping\"}", S(tab["status"]));
    }

    [Fact]
    public void Tool_still_respects_switch_and_wait()
    {
        var t = Make();
        var ctx = new RunContext { ChannelId = General, GuildId = 1, AuthorId = 7, AuthorName = "mia", Force = true };
        memory.SetState("profile_on", "0");
        Assert.Contains("off right now", t.Profile.SetBio(ctx, "hi").GetAwaiter().GetResult());
        Assert.StartsWith("done", t.Profile.SetStatus(ctx, "hi").GetAwaiter().GetResult());
        Assert.Contains("too recently", t.Profile.SetStatus(ctx, "again").GetAwaiter().GetResult());
    }

    [Fact]
    public void Gallery_and_images()
    {
        var t = Make();
        var d = t.D;
        for (var i = 0; i < 35; i++)
        {
            t.Clock.Now += 1;
            d.Gallery.Add(Png, Py.F("pic %d", i));
        }
        Assert.Equal(30, d.Gallery.Names().Count);
        Assert.Equal("pic 34", d.Gallery.List()[0].Get("prompt"));
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["make"] = await Post(c, d, "/api/images/make", new Row { ["prompt"] = "a cat on a roof", ["mine"] = true });
            o["again"] = await Post(c, d, "/api/images/make", new Row { ["prompt"] = "x" });
            var name = d.Gallery.Names()[0];
            o["post"] = await Post(c, d, "/api/images/post", new Row { ["name"] = name, ["channel"] = General.ToString() });
            o["use"] = await Post(c, d, "/api/images/use", new Row { ["name"] = name, ["kind"] = "avatar" });
            o["bad"] = await Post(c, d, "/api/images/post", new Row { ["name"] = "../../cinder.env", ["channel"] = General.ToString() });
            o["peek"] = ((await c.Get("/cinder/api/gallery/..%2Fc.db", DashKit.K)).Status, null, []);
            o["tab"] = (200, await GetJson(c, "/api/images"), []);
            return o;
        });
        Assert.Equal(429, o["again"].Status);
        Assert.True(t.Image.Prompts[^1] == "a cat on a roof" && t.Image.Portraits[^1]);
        Assert.Contains("image", t.Gpu.Ensured);
        Assert.True(o["post"].Status == 200 && (string?)t.Surface.Events[0][0] == "image");
        Assert.True(o["bad"].Status == 404 && o["peek"].Status == 404);
        Assert.Equal("lowres, bad hands", (string?)o["tab"].Json!["negative"]);
        Assert.Equal("1girl, cat ears\n", (string?)o["tab"].Json!["look"]);
    }

    [Fact]
    public void Tool_images_land_in_gallery()
    {
        var t = Make();
        t.Image.Result = Png;
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };
        t.Tools.GenerateImage(ctx, "draw a fox").GetAwaiter().GetResult();
        Assert.Equal("draw a fox", t.D.Gallery.List()[0].Get("prompt"));
    }

    [Fact]
    public void Voice_reset_and_self_voice_switch()
    {
        var t = Make();
        var d = t.D;
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["tune"] = await Post(c, d, "/api/voice/tune", new Row { ["pitch"] = 1.5, ["tempo"] = 1.3, ["length"] = 1.4, ["self_voice"] = false });
            o["bad"] = await Post(c, d, "/api/voice/tune", new Row { ["self_voice"] = "yes" });
            o["reset"] = await Post(c, d, "/api/voice/reset");
            return o;
        });
        Assert.Equal(200, o["tune"].Status);
        Assert.False((bool)o["tune"].Json!["self_voice"]!);
        Assert.Equal(400, o["bad"].Status);
        Assert.Equal(200, o["reset"].Status);
        var file = JsonNode.Parse(File.ReadAllText(Path.Join(t.Data, "voice.json")))!;
        Assert.Equal(1.1, (double)file["pitch"]!);
        Assert.Equal(1.04, (double)file["tempo"]!);
        Assert.Equal(0.92, (double)file["length"]!);
        Assert.False((bool)file["self_voice"]!);
        Assert.False(d.SelfVoiceOn());
    }

    [Fact]
    public void Voice_endpoints()
    {
        var t = Make();
        var d = t.D;
        var voice = t.Voice;
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["speak_off"] = await Post(c, d, "/api/voice/speak", new Row { ["text"] = "hi" });
            o["join_bad"] = await Post(c, d, "/api/voice/join", new Row { ["channel"] = General.ToString() });
            o["join"] = await Post(c, d, "/api/voice/join", new Row { ["channel"] = VoiceId.ToString() });
            o["speak"] = await Post(c, d, "/api/voice/speak", new Row { ["text"] = "hello everyone" });
            await Task.Yield();
            o["tune"] = await Post(c, d, "/api/voice/tune", new Row { ["pitch"] = 9, ["tempo"] = 1.2 });
            o["tune_bad"] = await Post(c, d, "/api/voice/tune", new Row { ["pitch"] = "high" });
            o["preview"] = await Post(c, d, "/api/voice/preview", new Row { ["text"] = "*laughs* ok", ["tune"] = new Row { ["pitch"] = 0.9 } });
            o["tags"] = await Post(c, d, "/api/voice/tags", new Row { ["text"] = "lol fine *sighs*" });
            o["tab"] = (200, await GetJson(c, "/api/voice"), []);
            t.Clock.Now += 5;
            o["leave"] = await Post(c, d, "/api/voice/leave");
            return o;
        });
        Assert.True(o["speak_off"].Status == 409 && o["join_bad"].Status == 400);
        Assert.True(o["join"].Status == 200);
        Assert.Equal(["hello everyone"], voice.Spoken);
        Assert.Equal("{\"pitch\":2.0,\"tempo\":1.2,\"length\":0.92}", Py.JsonDumps(PyJson.ToPlain(o["tune"].Json!["tune"])).Replace(" ", ""));
        Assert.Equal(2.0, (double)JsonNode.Parse(File.ReadAllText(Path.Join(t.Data, "voice.json")))!["pitch"]!);
        Assert.Equal("{\"pitch\":2.0,\"tempo\":1.2,\"length\":0.92}", Py.JsonDumps(PyJson.ToPlain(voice.TabsTts.Tuning!()!)).Replace(" ", ""));
        Assert.Equal(400, o["tune_bad"].Status);
        Assert.True(o["preview"].Status == 200 && Encoding.ASCII.GetString(o["preview"].Raw).StartsWith("RIFF"));
        var said = voice.TabsTts.Said[^1];
        Assert.Equal("[laugh] ok", said.Text);
        Assert.Equal("{\"pitch\":0.9,\"tempo\":1.2,\"length\":0.92}", Py.JsonDumps(PyJson.ToPlain(said.Tune!)).Replace(" ", ""));
        Assert.Equal("[\"laugh\",\"sigh\"]", S(o["tags"].Json!["tags"]));
        Assert.Equal("mia", (string?)o["tab"].Json!["people"]![0]!["name"]);
        Assert.True(o["leave"].Status == 200 && !voice.Connected);
    }

    [Fact]
    public void Steer_typing_react()
    {
        var t = Make();
        var d = t.D;
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["steer"] = await Post(c, d, "/api/steer", new Row { ["channel"] = General.ToString(), ["hint"] = "ask bo about his exam", ["now"] = false });
            o["chat"] = (200, await GetJson(c, "/api/chat"), []);
            o["now"] = await Post(c, d, "/api/steer", new Row { ["channel"] = General.ToString(), ["hint"] = "say hi to mia", ["now"] = true });
            await Task.Yield();
            o["typing"] = await Post(c, d, "/api/typing", new Row { ["channel"] = General.ToString() });
            o["react"] = await Post(c, d, "/api/react", new Row { ["channel"] = General.ToString(), ["message"] = "333333333333333333", ["emoji"] = "🔥" });
            o["react_bad"] = await Post(c, d, "/api/react", new Row { ["channel"] = General.ToString(), ["message"] = "333333333333333333", ["emoji"] = "a b" });
            o["members"] = (200, await GetJson(c, "/api/members?q=b"), []);
            return o;
        });
        Assert.Equal(new Dictionary<long, string> { [General] = "ask bo about his exam" }, t.Core.SteerMap);
        Assert.Equal("general", (string?)o["chat"].Json!["steers"]![0]!["name"]);
        Assert.Equal([(General, "say hi to mia")], t.Core.Nudged);
        Assert.Equal([General], t.Live.Typed);
        Assert.True(t.Surface.Has("react", 333333333333333333L, "🔥"));
        Assert.Equal(400, o["react_bad"].Status);
        Assert.Equal("[{\"id\":\"222222222222222222\",\"name\":\"bo\"}]", S(o["members"].Json!["members"]));
    }

    [Fact]
    public void Facts_crud()
    {
        var t = Make();
        var d = t.D;
        var (added, edited, missing, found, noWipe, wiped) = Run(d, async c =>
        {
            var added = await Post(c, d, "/api/facts/add", new Row { ["text"] = "bo has an exam friday" });
            var id = PyJson.ToPlain(added.Json!["id"]);
            var edited = await Post(c, d, "/api/facts/edit", new Row { ["id"] = id, ["text"] = "bo passed his exam" });
            var missing = await Post(c, d, "/api/facts/delete", new Row { ["id"] = 999 });
            var found = await GetJson(c, "/api/memory?q=passed");
            var noWipe = await Post(c, d, "/api/facts/wipe", new Row { ["confirm"] = "yes" });
            await Post(c, d, "/api/facts/add", new Row { ["text"] = "second" });
            var wiped = await Post(c, d, "/api/facts/wipe", new Row { ["confirm"] = "wipe" });
            return (added, edited, missing, found, noWipe, wiped);
        });
        Assert.True(added.Status == 200 && edited.Status == 200 && missing.Status == 404);
        Assert.Equal(["bo passed his exam"], found!["facts"]!.AsArray().Select(f => (string?)f!["text"]));
        Assert.True(noWipe.Status == 400 && (long)wiped.Json!["cleared"]! == 2);
        Assert.Equal(0, memory.Count("facts"));
    }

    [Fact]
    public void Server_and_switches()
    {
        var t = Make();
        var d = t.D;
        memory.NoteGateChange(General, 1, "send_messages", "none");
        memory.NoteGateChange(General, 77, "send_messages", "none");
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["tab"] = (200, await GetJson(c, "/api/server"), []);
            o["ping"] = await Post(c, d, "/api/server/ping");
            o["ping2"] = await Post(c, d, "/api/server/ping");
            o["setup_no"] = await Post(c, d, "/api/server/setup", new Row { ["confirm"] = "undo" });
            o["setup"] = await Post(c, d, "/api/server/setup", new Row { ["confirm"] = "setup" });
            foreach (var (name, on) in new[] { ("web", false), ("profile", false), ("screen", true), ("pings", false), ("auto_share", false), ("join_greet", true) })
                o[name] = await Post(c, d, "/api/switch", new Row { ["name"] = name, ["on"] = on });
            return o;
        });
        var changes = o["tab"].Json!["changes"]![0]!;
        Assert.Equal("general", (string?)changes["channel"]);
        Assert.Equal(new HashSet<string?> { "@everyone", "crew" }, changes["changes"]!.AsArray().Select(x => (string?)x!["target"]).ToHashSet());
        Assert.Equal(7, (long)o["tab"].Json!["funnel"]![0]!["value"]!);
        Assert.True((long)o["ping"].Json!["pinged"]! == 1 && o["ping2"].Status == 429);
        Assert.True(o["setup_no"].Status == 400 && (string?)o["setup"].Json!["report"] == "set it up");
        Assert.True(memory.GetState("web_on") == "0" && memory.GetState("profile_on") == "0");
        Assert.True(memory.ScreenOn() && memory.GetState("pings") == "off");
        Assert.True(memory.GetState("auto_share_on") == "0" && memory.GetState("join_greet_on") == "1");
    }

    [Fact]
    public void Overview_tools_gpu()
    {
        var t = Make();
        var d = t.D;
        d.Board.Add("decision", info: new JsonObject { ["author"] = "mia", ["channel"] = General, ["result"] = "answered" });
        d.Board.Add("decision", info: new JsonObject { ["author"] = "bo", ["channel"] = General, ["result"] = "quiet" });
        d.Board.Add("turn", info: new JsonObject { ["name"] = "mia", ["cut"] = 0.5, ["whisper"] = 0.4, ["brain"] = 1.2, ["tts"] = 0.3, ["total"] = 2.4 });
        WebMod.WatchTools(t.Tools, d.Board);
        var (ov, tl, gpu, strip, voice) = Run(d, async c =>
        {
            await d.Sample();
            await d.Sample();
            var ctx = new RunContext { ChannelId = General, GuildId = 1 };
            await t.Tools.Dispatch("remember", new JsonObject { ["fact"] = "x" }, ctx);
            await t.Tools.Dispatch("nope", new JsonObject(), ctx);
            await c.Get("/cinder/api/status", DashKit.K);
            return (await GetJson(c, "/api/overview"), await GetJson(c, "/api/tools"), await GetJson(c, "/api/gpu"), await GetJson(c, "/api/strip"), await GetJson(c, "/api/voice"));
        });
        Assert.True(ov!["vram"]!.AsArray().Count >= 2 && (double)ov["vram"]![0]!["used_mb"]! == 6000);
        Assert.Equal("[{\"name\":\"general\",\"count\":2}]", S(ov["busiest"]));
        Assert.True((long)ov["totals"]!["answered"]! == 1 && (double)ov["llm"]!["per_second"]! == 32.0);
        Assert.Equal(new HashSet<string?> { "ollama", "whisper", "tts", "image" }, ov["services"]!.AsArray().Select(s => (string?)s!["name"]).ToHashSet());
        var rows = tl!["tools"]!.AsArray().ToDictionary(x => (string)x!["name"]!, x => x!);
        Assert.True((long)rows["remember"]["calls"]! == 1 && (long)rows["nope"]["errors"]! == 1);
        Assert.True(rows.ContainsKey("set_status") && rows.ContainsKey("think"));
        Assert.True((string?)gpu!["apps"]![0]!["name"] == "ollama" && (double)gpu["ollama"]![0]!["vram_mb"]! == 5120);
        Assert.True((bool)strip!["bot"]! && !(bool)strip["whisper"]! && (bool)strip["gpu"]!);
        Assert.Equal(1200.0, (double)voice!["turns"]![0]!["brain"]!);
    }

    [Fact]
    public void Audit_never_stores_bodies()
    {
        var t = Make();
        Run(t.D, async c => await Post(c, t.D, "/api/facts/add", new Row { ["text"] = Canary }));
        Assert.Equal("/api/facts/add", memory.AuditRows()[0].Get("action"));
        Assert.DoesNotContain(Canary, Py.JsonDumps(memory.AuditRows()));
    }

    [Fact]
    public void Owner_link_picture_needs_web_switch()
    {
        var t = Make();
        memory.SetState("web_on", "0");
        var (link, upload) = Run(t.D, async c => (
            await Post(c, t.D, "/api/profile/picture", new Row { ["kind"] = "avatar", ["url"] = "https://example.com/a.png" }),
            await Post(c, t.D, "/api/profile/picture", new Row { ["kind"] = "avatar", ["data"] = Convert.ToBase64String(Png) })));
        Assert.True(link.Status == 409 && ((string)link.Json!["error"]!).Contains("web access is off"));
        Assert.Equal(200, upload.Status);
    }

    [Fact]
    public void Fact_edit_updates_search()
    {
        var id = memory.AddFact("likes dogs");
        memory.UpdateFact(id, "likes cats");
        Assert.Equal(["likes cats"], memory.SearchFacts("cats").Select(f => (string?)f.Get("text")));
        Assert.Empty(memory.SearchFacts("dogs"));
        Assert.Empty(memory.ListFacts("100%"));
    }

    [Fact]
    public void Ollama_stats()
    {
        var c = new OllamaClient("http://x", "m");
        c.Note(new JsonObject { ["model"] = "m", ["eval_count"] = 64, ["eval_duration"] = 2_000_000_000L, ["prompt_eval_count"] = 500, ["total_duration"] = 3_000_000_000L });
        Assert.Equal("{\"model\":\"m\",\"tokens\":64,\"prompt_tokens\":500,\"seconds\":3.0,\"per_second\":32.0}", Py.JsonDumps(PyJson.ToPlain(c.LastStats)).Replace(" ", ""));
        c.Note(new JsonObject { ["eval_count"] = "junk" });
        Assert.Equal(64L, Py.Int(PyJson.ToPlain(c.LastStats!["tokens"])));
    }

    sealed class SeenTts() : TtsClient("http://x")
    {
        public readonly List<string> Seen = new();

        public override Task<(byte[] Data, string Kind)> Request(string method, string path, double wait = 300, JsonNode? json = null, byte[]? data = null, string? contentType = null, CancellationToken ct = default)
        {
            Seen.Add(Py.JsonDumps(PyJson.ToPlain(json)));
            return Task.FromResult(("RIFF"u8.ToArray(), "audio/wav"));
        }
    }

    [Fact]
    public void Tts_client_sends_tuning()
    {
        var c = new SeenTts();
        c.Speak("hi").GetAwaiter().GetResult();
        c.Tuning = () => new JsonObject { ["pitch"] = 1.2, ["tempo"] = 1.0, ["length"] = 0.9 };
        c.Speak("hi").GetAwaiter().GetResult();
        c.Speak("hi", new JsonObject { ["pitch"] = 0.8 }).GetAwaiter().GetResult();
        Assert.Equal(["{\"text\": \"hi\"}", "{\"text\": \"hi\", \"pitch\": 1.2, \"tempo\": 1.0, \"length\": 0.9}", "{\"text\": \"hi\", \"pitch\": 0.8}"], c.Seen);
    }
}
