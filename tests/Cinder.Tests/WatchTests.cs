using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class WatchTests : IDisposable
{
    readonly Memory memory = new(":memory:");
    readonly List<Tabs> made = new();

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    readonly List<string> Argv = new();

    static RunResult Turn(int calls, int errors, bool failed = false) => new() { ToolCalls = calls, Errors = errors, Failed = failed ? "llm timed out" : "" };

    Tabs Setup(double since, double now = 1764870000.0)
    {
        var t = Build(memory, new ManualClock { Now = now });
        made.Add(t);
        t.D.TrainArgv = (cmd, force) =>
        {
            Argv.Add(cmd);
            return ["python3", "-c", "print('base-model')"];
        };
        var folder = t.D.Adapters;
        Directory.CreateDirectory(folder);
        var state = new TrainState(folder);
        state.Promote("cinder-new");
        state.Data["watch"] = ToolHealth.Watch("cinder-new", "base-model", since);
        state.Save();
        return t;
    }

    [Fact]
    public void Health_stats_and_verdict()
    {
        var now = 1764870000.0;
        for (var i = 0; i < 30; i++) ToolHealth.Record(memory, "good", Turn(2, 0), now + i);
        for (var i = 0; i < 30; i++) ToolHealth.Record(memory, "bad", Turn(3, 2, i % 3 == 0), now + i);
        var good = ToolHealth.Stats(memory, "good", now - 10, now + 7200);
        var bad = ToolHealth.Stats(memory, "bad", now - 10, now + 7200);
        Assert.Equal(30, good.Turns);
        Assert.Equal(60, good.Calls);
        Assert.False(ToolHealth.Verdict(good, null).Degraded);
        Assert.True(ToolHealth.Verdict(bad, good).Degraded);
        Assert.False(ToolHealth.Verdict(new HealthStats(5, 9, 9, 5, 5), good).Degraded);
        Assert.Equal(0, ToolHealth.Stats(memory, "none", 0, now * 2).Turns);
    }

    [Fact]
    public void Looping_turns_alone_can_degrade()
    {
        var before = new HealthStats(100, 150, 5, 2, 0);
        var now = new HealthStats(40, 60, 8, 1, 6);
        Assert.True(ToolHealth.Verdict(now, before).Degraded);
    }

    [Fact]
    public void A_degrading_model_is_rolled_back_by_the_watchdog()
    {
        var clock = 1764870000.0;
        var t = Setup(clock - 3600);
        for (var i = 0; i < 40; i++) ToolHealth.Record(memory, "cinder-new", Turn(3, 3, i % 2 == 0), clock - 1800 + i);
        for (var i = 0; i < 40; i++) ToolHealth.Record(memory, "base-model", Turn(2, 0), clock - 86400 + i);
        var rolled = t.D.WatchTick().GetAwaiter().GetResult();
        Assert.True(rolled);
        var last = (JsonObject)JsonNode.Parse(memory.GetState(Dash.WatchLastKey)!)!;
        Assert.Equal("rolled_back", (string)last["outcome"]!);
        Assert.Contains("tool errors", (string)last["why"]!);
        Assert.Equal(["rollback"], Argv);
    }

    [Fact]
    public void A_healthy_model_clears_the_watch_after_24_hours()
    {
        var clock = 1764870000.0;
        var t = Setup(clock - 90000);
        for (var i = 0; i < 40; i++) ToolHealth.Record(memory, "cinder-new", Turn(2, 0), clock - 3600 + i);
        Assert.False(t.D.WatchTick().GetAwaiter().GetResult());
        var last = (JsonObject)JsonNode.Parse(memory.GetState(Dash.WatchLastKey)!)!;
        Assert.Equal("cleared", (string)last["outcome"]!);
        Assert.Equal(["cinder-new"], new TrainState(t.D.Adapters).ActiveList);
        Assert.False(new TrainState(t.D.Adapters).Data.ContainsKey("watch"));
    }

    [Fact]
    public void Too_little_data_keeps_watching()
    {
        var clock = 1764870000.0;
        var t = Setup(clock - 3600);
        for (var i = 0; i < 5; i++) ToolHealth.Record(memory, "cinder-new", Turn(3, 3, true), clock - 600 + i);
        Assert.False(t.D.WatchTick().GetAwaiter().GetResult());
        Assert.Equal(["cinder-new"], new TrainState(t.D.Adapters).ActiveList);
        Assert.Null(memory.GetState(Dash.WatchLastKey));
    }

    [Fact]
    public void The_quick_check_stores_its_result()
    {
        var t = Build(memory);
        made.Add(t);
        t.D.ToolQuickRun = m => Task.FromResult(new ToolScore(m, 10, 9, 0, 0, 0.9, 0, new JsonObject(), [new ToolCaseRun("x", "reply", false, 0, false, "said nothing", [])]));
        var output = Run(t.D, async c =>
        {
            var r = await Post(c, t.D, "/api/training/toolcheck", new Row());
            await t.D.ToolQuickJob!;
            return r.Status;
        });
        Assert.Equal(200, output);
        var last = (JsonObject)JsonNode.Parse(memory.GetState(Dash.ToolLastKey)!)!;
        Assert.Equal("done", (string)last["state"]!);
        Assert.Equal(0.9, (double)last["score"]!);
    }
}
