using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public partial class DashTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    [Fact]
    public void Refuses_without_key()
    {
        Assert.Throws<RuntimeError>(() => new Dash(Bot(memory), Config(), "", "/cinder", Platform()));
        var off = new Config { WebKey = "", BasePath = "/cinder", WebBind = "127.0.0.1", WebPort = 0 };
        Assert.Throws<RuntimeError>(() => WebApp.StartWeb(Bot(memory), off, Platform(), new EventLoop()).GetAwaiter().GetResult());
    }

    [Fact]
    public void Auth_required()
    {
        var output = Go(Dash(memory), async c =>
        {
            var o = new List<int>();
            foreach (var headers in new[] { new Dictionary<string, string>(), new() { ["X-Cinder-Key"] = "nope" }, K })
                foreach (var path in new[] { "/cinder/health", "/cinder/api/status", "/cinder/" })
                    o.Add((await c.Get(path, headers)).Status);
            o.Add((await c.Post("/cinder/api/restart", new Row(), new Dictionary<string, string> { ["X-Cinder-Ask"] = "1" })).Status);
            return o;
        });
        Assert.Equal([401, 401, 401, 401, 401, 401, 200, 200, 200, 401], output);
    }

    [Fact]
    public void Headers_on_every_response()
    {
        var (bad, page) = Go(Dash(memory), async c => (await c.Get("/cinder/api/status"), await c.Get("/cinder/", K)));
        foreach (var h in new[] { bad, page })
        {
            Assert.Equal("DENY", h.Header("X-Frame-Options"));
            Assert.Equal("no-store", h.Header("Cache-Control"));
            Assert.Contains("default-src 'self'", h.Header("Content-Security-Policy"));
        }
        var nonce = page.Header("Content-Security-Policy")!.Split("'nonce-")[1].Split("'")[0];
        var body = page.Text;
        Assert.Equal(1, Count(body, Py.F("<script nonce=\"%s\">", nonce)));
        Assert.Equal(1, Count(body, "<script"));
        Assert.DoesNotContain(Key, body);
        Assert.True(!body.Contains("onclick") && !body.Contains("style="));
    }

    static int Count(string s, string sub) => (s.Length - s.Replace(sub, "").Length) / sub.Length;

    [Fact]
    public void Prefix_kept_or_stripped()
    {
        var (a, b, s, bare, page) = Go(Dash(memory), async c => (await c.Get("/cinder/health", K), await c.Get("/health", K), await c.Get("/api/status", K), await c.Get("/cinder", K), await c.Get("/", K)));
        Assert.Equal((200, 200, 200, 302, "/cinder/"), (a.Status, b.Status, s.Status, bare.Status, bare.Header("Location")));
        Assert.Contains("data-base=\"/cinder\"", page.Text);
    }

    [Fact]
    public void Root_mount()
    {
        var (status, body) = Go(Dash(memory, basePath: ""), async c => ((await c.Get("/health", K)).Status, (await c.Get("/", K)).Text));
        Assert.Equal(200, status);
        Assert.Contains("data-base=\"\"", body);
    }

    [Fact]
    public void Status_payload()
    {
        memory.AddFact("likes cats");
        memory.SetOptin(1, true);
        memory.SetOptin(2, false);
        memory.SetOptin(3, false);
        memory.SetState("profile_on", "0");
        var d = Dash(memory);
        d.Board.Add("decision", info: new JsonObject { ["author"] = "mia", ["channel"] = 123456789012345678, ["direct"] = true, ["result"] = "answered", ["rounds"] = 2, ["tools"] = new JsonArray("reply_to"), ["ms"] = 40 });
        d.Board.Add("heard", "hello cinder", new JsonObject { ["name"] = "mia", ["ms"] = 900 });
        d.Board.Add("packets", info: new JsonObject { ["counts"] = new JsonObject { ["mia"] = 50 } });
        d.Client.GetType();
        var bot = (KitBot)d.Client;
        bot.Voice = new KitVoice();
        var r = Go(d, c => c.Get("/cinder/api/status", K));
        Assert.Equal(200, r.Status);
        Assert.True(!r.Text.Contains("Infinity") && !r.Text.Contains("NaN"));
        var s = r.Obj;
        Assert.Null(s["bot"]!["latency_ms"]);
        Assert.Equal("ned", (string?)s["bot"]!["owner"]);
        Assert.Equal("{\"ollama\":true,\"whisper\":false}", s["services"]!.ToJsonString());
        Assert.Equal(6000.0, (double)s["gpu"]!["cards"]![0]!["used_mb"]!);
        Assert.Equal("[\"llm\"]", s["gpu"]!["manager"]!["resident"]!.ToJsonString());
        Assert.True((long)s["gate"]!["crew"]! == 3 && (long)s["gate"]!["opted_in"]! == 1 && (long)s["gate"]!["opted_out"]! == 2);
        Assert.True(!(bool)s["switches"]!["profile"]! && (bool)s["switches"]!["web"]! && !(bool)s["switches"]!["screen"]!);
        Assert.Equal(1, (long)s["memory"]!["facts"]!);
        Assert.Equal("[{\"id\":\"123456789012345678\",\"name\":\"general\"}]", s["channels"]!.ToJsonString());
        Assert.Equal("general", (string?)s["decisions"]![0]!["channel_name"]);
        Assert.False(((JsonObject)s["decisions"]![0]!).ContainsKey("text"));
        Assert.Equal("hello cinder", (string?)s["heard"]![0]!["text"]);
        Assert.Equal(50, (long)s["voice"]!["packets"]![0]!["total"]!);
        Assert.Equal(24, s["hours"]!.AsArray().Count);
    }

    [Fact]
    public void Vram_cached()
    {
        var calls = 0;
        var now = 0.0;
        var c = new Cached(() => Task.FromResult<object?>((long)++calls), 2, () => now);
        var a = c.Get().GetAwaiter().GetResult();
        var b = c.Get().GetAwaiter().GetResult();
        now = 2.5;
        Assert.Equal((1L, 1L, 2L), ((long)a!, (long)b!, (long)c.Get().GetAwaiter().GetResult()!));
    }

    [Fact]
    public void Redaction()
    {
        var r = new Redactor(["supersecretvalue123"]);
        var token = "MTIzNDU2Nzg5MDEyMzQ1Njc4.GaBcDe.abcdefghijklmnopqrstuvwxyz12345";
        string[] lines =
        [
            "login with " + token,
            "Authorization: Bot abcdefghijklmnopqrstuvwxyz0123",
            "Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123",
            "DEEPSEEK_API_KEY=sk-abcdef1234567890",
            "url?token=hunter2hunter2&x=1",
            "{\"api_key\": \"abc123xyz\"}",
            "\u001b[31mkey is supersecretvalue123\u001b[0m",
        ];
        var output = string.Join("\n", lines.Select(r.Invoke));
        foreach (var secret in new[] { token, "abcdefghijklmnopqrstuvwxyz0123", "sk-abcdef", "hunter2", "abc123xyz", "supersecretvalue123", "\u001b" })
            Assert.False(output.Contains(secret, StringComparison.Ordinal));
        Assert.Equal("cinder is up as Cinder#1234", r.Invoke("cinder is up as Cinder#1234"));
    }

    [Fact]
    public void Tee_captures_and_redacts()
    {
        var b = new Board { Redact = new Redactor(["topsecret99"]) };
        var stream = new StringWriter();
        var tee = new Tee(stream, b.Log);
        tee.Write("hello ");
        tee.Write("world topsecret99\nsecond");
        Assert.Equal(["hello world [hidden]"], b.Logs.ToList());
        tee.Write("\n");
        Assert.Equal("second", b.Logs.Last());
        Assert.Contains("topsecret99", stream.ToString());
    }

    [Fact]
    public void Rings_capped()
    {
        var b = new Board();
        for (var i = 0; i < 300; i++)
        {
            b.Log(Py.F("line %d", i));
            b.Add("heard", Py.F("x%d", i), new JsonObject { ["name"] = "a" });
            b.Add("decision", info: new JsonObject { ["author"] = "a", ["channel"] = 1, ["result"] = "quiet" });
        }
        Assert.True(b.Logs.Count == 300 && b.Logs.Last() == "line 299");
        Assert.Equal(50, b.Heard.Count);
        Assert.Equal(50, b.Decisions.Count);
        Assert.Equal(300, b.PerHour().Sum(h => h.Long("quiet")));
    }

    [Fact]
    public void Hours_roll_off()
    {
        var now = 100 * 3600.0;
        var b = new Board(() => now);
        b.Add("decision", info: new JsonObject { ["result"] = "answered" });
        now += 30 * 3600;
        b.Add("decision", info: new JsonObject { ["result"] = "skipped" });
        var hours = b.PerHour();
        Assert.Equal(0, hours.Sum(h => h.Long("answered")));
        Assert.Equal(1, hours.Sum(h => h.Long("skipped")));
        Assert.Single(b.Hours);
    }

    [Fact]
    public void Controls()
    {
        var d = Dash(memory);
        var cl = (KitBot)d.Client;
        var output = Go(d, async c => new
        {
            screen = (await Post(c, d, "/cinder/api/screen", new Row { ["on"] = true })).Status,
            pings = (await Post(c, d, "/cinder/api/pings", new Row { ["on"] = false })).Status,
            unload = (await Post(c, d, "/cinder/api/unload")).Status,
            say = (await Post(c, d, "/cinder/api/say", new Row { ["channel"] = "123456789012345678", ["text"] = "hi all" })).Text,
            sayBad = (await Post(c, d, "/cinder/api/say", new Row { ["channel"] = "42", ["text"] = "hi" })).Status,
            restart = (await Post(c, d, "/cinder/api/restart")).Status,
            health = (await c.Get("/cinder/health", K)).Obj,
        });
        Assert.True(output.screen == 200 && output.pings == 200 && output.unload == 200 && output.restart == 200);
        Assert.True(memory.ScreenOn());
        Assert.Equal("off", memory.GetState("pings"));
        Assert.Equal(1, cl.KitGpu.Unloaded);
        Assert.Equal([(123456789012345678L, "hi all")], cl.Sender.Sent);
        Assert.Equal("{\"ok\": true, \"id\": \"777\"}", output.say);
        Assert.Equal(1, memory.Recent(123456789012345678)[^1].Long("is_bot"));
        Assert.Equal(400, output.sayBad);
        Assert.True(Py.Truthy(PyJson.ToPlain(output.health["restart_requested"])));
    }

    [Fact]
    public void Clear_notes_needs_confirm()
    {
        memory.AddFact("a");
        memory.AddFact("b");
        var now = 1000.0;
        var d = Dash(memory, clock: () => now);
        var (first, wrong, late, ok, reuse) = Go(d, async c =>
        {
            var first = (await Post(c, d, "/cinder/api/notes/clear")).Obj;
            Assert.Equal(2, memory.Count("facts"));
            var wrong = (await Post(c, d, "/cinder/api/notes/clear", new Row { ["confirm"] = "nope" })).Status;
            Assert.Equal(2, memory.Count("facts"));
            var again = (await Post(c, d, "/cinder/api/notes/clear")).Obj;
            now += 120;
            var late = (await Post(c, d, "/cinder/api/notes/clear", new Row { ["confirm"] = (string?)again["confirm"] })).Status;
            Assert.Equal(2, memory.Count("facts"));
            var fresh = (await Post(c, d, "/cinder/api/notes/clear")).Obj;
            var ok = (await Post(c, d, "/cinder/api/notes/clear", new Row { ["confirm"] = (string?)fresh["confirm"] })).Text;
            var reuse = (await Post(c, d, "/cinder/api/notes/clear", new Row { ["confirm"] = (string?)fresh["confirm"] })).Status;
            return (first, wrong, late, ok, reuse);
        });
        Assert.True((long)first["facts"]! == 2 && ((string?)first["confirm"])!.Length > 0);
        Assert.True(wrong == 409 && late == 409 && reuse == 409);
        Assert.Equal("{\"ok\": true, \"cleared\": 2}", ok);
        Assert.Equal(0, memory.Count("facts"));
    }

    [Fact]
    public void Csrf_shape()
    {
        var d = Dash(memory);
        var output = Go(d, async c =>
        {
            var plain = await c.Request("POST", "/cinder/api/restart", new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["Content-Type"] = "text/plain", ["X-Cinder-Ask"] = "1" }, "{}"u8.ToArray());
            var noAsk = await c.Post("/cinder/api/restart", new Row(), K);
            var cross = await Post(c, d, "/cinder/api/restart", extra: new() { ["Sec-Fetch-Site"] = "cross-site" });
            return (plain.Status, noAsk.Status, cross.Status);
        });
        Assert.Equal((403, 403, 403), output);
        Assert.Null(d.Restart);
    }

    [Fact]
    public void Core_records_decisions()
    {
        var r = new CoreRig();
        WebMod.Board.Decisions.Clear();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        WebMod.WatchTools(tools);
        var (core, _, _) = r.Build([Llm.Call("reply_to", CoreRig.Args(("message_id", 1), ("text", "hey"))), Llm.Say("")], tools: tools);
        Assert.Equal("answered", r.Run(core, new Incoming(1, 10, 1, 7, "mia", "cinder you there", Mentioned: true)));
        r.Run(core, new Incoming(2, 10, 2, 7, "bo", "x"));
        var last = WebMod.Board.Decisions.ToList()[^2..];
        var (first, second) = (last[0], last[1]);
        Assert.True((string?)first["author"] == "mia" && (bool)first["direct"]! && (string?)first["result"] == "answered");
        Assert.True(Equals(first["rounds"], 1L) && ((List<object?>)first["tools"]!).SequenceEqual(["reply_to"]));
        Assert.DoesNotContain("cinder you there", Py.JsonDumps(first));
        Assert.Equal("ignored", (string?)second["result"]);
    }

    [Fact]
    public void Record_event_heard()
    {
        WebMod.Board.Heard.Clear();
        WebMod.RecordEvent("heard", "stop", new JsonObject { ["name"] = "mia", ["ms"] = 800 });
        Assert.Equal("stop", WebMod.Board.Heard.Last().Str("text"));
    }
}

public sealed class KitVoice : IVoice
{
    public bool Connected { get; set; }
    public long? ChannelId { get; set; }
    public bool Talking { get; set; }
    public IReadOnlyDictionary<long, JsonObject> Counts => new Dictionary<long, JsonObject>();
    public IVoiceLink? Link => null;
    public ITtsClient? Tts { get; set; }
    public VoiceConnector? Connector { get; set; }
    public Func<long, string?>? Namer { get; set; }
    public Func<int>? Crowd { get; set; }
    public readonly List<long> Joined = new();
    public readonly List<string> Left = new();
    public readonly List<string> Said = new();

    public Task JoinVc(long channelId)
    {
        Joined.Add(channelId);
        return Task.CompletedTask;
    }

    public Task LeaveVc(string reason = "asked")
    {
        Left.Add(reason);
        return Task.CompletedTask;
    }

    public void SetListener(VoiceListener listener)
    {
    }

    public Task Speak(string text)
    {
        Said.Add(text);
        return Task.CompletedTask;
    }
}
