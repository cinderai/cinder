using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public class SimTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    sealed class SimTools : IToolbox
    {
        public ISurface? Surface { get; set; }
        public ToolAround? Around { get; set; }
        public Action<byte[], string, bool>? OnImage { get; set; }
        public JsonArray SchemasFor(string? text, bool voice = false) => new();
        public void LogOwn(RunContext ctx, string text, long messageId) { }

        public Task<string> Dispatch(string name, JsonNode? args, RunContext ctx) =>
            Around != null ? Around(name, args, ctx, () => Task.FromResult(name == "boom" ? "error: boom failed: no" : "done")) : Task.FromResult("done");
    }

    sealed class SimCore(Memory memory, SimTools tools) : IMessageHandler
    {
        public readonly List<Incoming> Got = new();
        public TaskCompletionSource? Gate;
        public double? Seen => null;
        public double? Poked => null;
        public bool AnyLocked => false;

        public async Task<string> OnMessage(Incoming msg)
        {
            Got.Add(msg);
            var ctx = new RunContext { ChannelId = msg.ChannelId };
            await tools.Dispatch("look", new JsonObject { ["q"] = "x", ["token"] = "hunter2" }, ctx);
            await tools.Dispatch("boom", null, ctx);
            if (Gate != null) await Gate.Task;
            memory.LogMessage(msg.ChannelId, 99, "Cinder", "hi ned", messageId: 4, isBot: true);
            return "answered";
        }

        public void Steer(long channelId, string? hint) { }
        public Task<RunResult> Nudge(long channelId, string hint) => Task.FromResult(new RunResult());
    }

    (Dash, SimCore, KitBot) Rig(long dm = 4242)
    {
        var bot = Bot(memory);
        var tools = new SimTools();
        var core = new SimCore(memory, tools);
        bot.Tools = tools;
        bot.Core = core;
        bot.Sender.DmChannel = dm;
        return (Dash(memory, bot: bot), core, bot);
    }

    [Fact]
    public void Sim_runs_as_the_owner_and_captures()
    {
        var (d, core, _) = Rig();
        var o = Go(d, async c => (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "hey cinder", ["wait"] = 10 })).Obj);
        var m = core.Got.Single();
        Assert.Equal(5, m.AuthorId);
        Assert.Equal("ned", m.AuthorName);
        Assert.True(m.Dm && m.Mentioned && !m.ViaVoice);
        Assert.Equal(4242, m.ChannelId);
        Assert.True((bool)o["done"]!);
        Assert.Equal("answered", (string)o["result"]!);
        Assert.Equal("hi ned", (string)o["replies"]![0]!);
        var tools = (JsonArray)o["tools"]!;
        Assert.Equal(2, tools.Count);
        Assert.Equal("look", (string)tools[0]!["name"]!);
        Assert.True((bool)tools[1]!["failed"]!);
    }

    [Fact]
    public void Sim_voice_mode_is_via_voice()
    {
        var (d, core, _) = Rig();
        Go(d, async c => (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "yo", ["mode"] = "voice", ["wait"] = 10 })).Status);
        var m = core.Got.Single();
        Assert.True(m.ViaVoice && !m.Dm && m.AuthorId == 5);
    }

    [Fact]
    public void Sim_falls_back_to_a_known_dm_channel()
    {
        var (d, core, bot) = Rig(0);
        memory.MarkDmChannel(777);
        memory.LogMessage(777, 5, "ned", "earlier");
        Go(d, async c => (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "yo", ["wait"] = 10 })).Status);
        Assert.Equal(777, core.Got.Single().ChannelId);
    }

    [Fact]
    public void Sim_refuses_bad_input_and_needs_the_guards()
    {
        var (d, core, _) = Rig();
        var o = Go(d, async c => new
        {
            empty = (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "  " })).Status,
            big = (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = new string('a', 1001) })).Status,
            mode = (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "a", ["mode"] = "x" })).Status,
            noCsrf = (await c.Post("/cinder/api/sim", new Row { ["text"] = "a" }, Ask)).Status,
            noKey = (await c.Post("/cinder/api/sim", new Row { ["text"] = "a" }, new Dictionary<string, string>())).Status,
            noAsk = (await c.Post("/cinder/api/sim", new Row { ["text"] = "a" }, new Dictionary<string, string>(Csrf(d)) { ["X-Cinder-Key"] = Key })).Status,
        });
        Assert.Equal([400, 400, 400, 403, 401, 403], [o.empty, o.big, o.mode, o.noCsrf, o.noKey, o.noAsk]);
        Assert.Empty(core.Got);
    }

    [Fact]
    public void Sim_is_rate_limited()
    {
        var (d, core, _) = Rig();
        var codes = Go(d, async c =>
        {
            var l = new List<int>();
            for (var i = 0; i < 13; i++) l.Add((await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "m" + i, ["wait"] = 5 })).Status);
            return l;
        });
        Assert.Equal(12, codes.Count(s => s == 200));
        Assert.Equal(429, codes[^1]);
        Assert.Equal(12, core.Got.Count);
    }

    [Fact]
    public void Sim_can_be_polled_by_id()
    {
        var (d, core, _) = Rig();
        core.Gate = new TaskCompletionSource();
        var o = Go(d, async c =>
        {
            var first = (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "slow", ["wait"] = 0.2 })).Obj;
            var id = (string)first["id"]!;
            var mid = (await c.Get("/cinder/api/sim?id=" + id, K)).Obj;
            core.Gate.SetResult();
            await Task.Delay(300);
            var last = (await c.Get("/cinder/api/sim?id=" + id, K)).Obj;
            var none = (await c.Get("/cinder/api/sim?id=zzz", K)).Status;
            return (first, mid, last, none);
        });
        Assert.False((bool)o.first["done"]!);
        Assert.Equal(2, ((JsonArray)o.first["tools"]!).Count);
        Assert.False((bool)o.mid["done"]!);
        Assert.True((bool)o.last["done"]!);
        Assert.Equal("hi ned", (string)o.last["replies"]![0]!);
        Assert.Equal(404, o.none);
    }

    [Fact]
    public void Sim_runs_get_distinct_ids()
    {
        var (d, core, _) = Rig();
        var ids = Go(d, async c =>
        {
            var l = new List<string>();
            for (var i = 0; i < 12; i++) l.Add((string)(await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "a" + i, ["wait"] = 5 })).Obj["id"]!);
            return l;
        });
        Assert.Equal(12, ids.Distinct().Count());
        Assert.Equal(12, core.Got.Count);
    }

    [Fact]
    public void Sim_redacts_secrets_in_tool_args()
    {
        var (d, _, _) = Rig();
        d.Board.Redact = new Redactor(["hunter2"]);
        var o = Go(d, async c => (await Post(c, d, "/cinder/api/sim", new Row { ["text"] = "hey", ["wait"] = 10 })).Obj);
        Assert.DoesNotContain("hunter2", o.ToJsonString());
    }
}
