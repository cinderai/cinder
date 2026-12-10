using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class ProgressTests
{
    class Edits : FakeSurface
    {
        public readonly List<string> Edited = new();
        public bool Fail;
        public Func<long, long, string, Task>? Hook;

        public override async Task EditStatus(long channelId, long messageId, string text)
        {
            if (Hook != null)
            {
                await Hook(channelId, messageId, text);
                return;
            }
            Edited.Add(text);
            if (Fail) throw new RuntimeError("discord down");
        }
    }

    class Status : Edits
    {
        public readonly List<string> Sent = new();

        public override Task<long?> SendStatus(long channelId, string text)
        {
            Sent.Add(text);
            return Task.FromResult<long?>(77);
        }
    }

    class Feed(IEnumerable<object?> snaps) : FakeImage
    {
        readonly List<object?> snaps = snaps.ToList();
        public int Calls;

        public override bool Polls => true;

        public override Task<JsonNode?> Progress(CancellationToken ct = default)
        {
            Calls += 1;
            var snap = snaps.Count > 1 ? Pop() : snaps[0];
            if (snap is Exception err) throw err;
            return Task.FromResult(((JsonNode?)snap)?.DeepClone());
        }

        object? Pop()
        {
            var first = snaps[0];
            snaps.RemoveAt(0);
            return first;
        }
    }

    static JsonObject Load(int pct) => new() { ["phase"] = "loading", ["tier"] = "sfw", ["percent"] = pct };

    static JsonObject Gen(int pct) => new() { ["phase"] = "generating", ["tier"] = "sfw", ["percent"] = pct };

    [Fact]
    public void Poller_edits_only_on_change()
    {
        var v = new Vloop();
        var s = new Edits();
        var feed = new Feed([Load(10), Load(10), new RuntimeError("blip"), Load(42), Gen(57), Gen(57), new JsonObject { ["phase"] = "idle", ["percent"] = 100 }]);
        v.Run(() => Progress.Watch<bool>(s, 1, 5, feed, "sfw", async _ =>
        {
            await v.Clock.Sleep(0.15);
            return true;
        }, v.Platform, 0.01));
        Assert.Equal(["Loading sfw image model... 10%", "Loading sfw image model... 42%", "Generating sfw image... 57%"], s.Edited);
    }

    class Live(Func<int> next) : FakeImage
    {
        public override bool Polls => true;

        public override Task<JsonNode?> Progress(CancellationToken ct = default) => Task.FromResult<JsonNode?>(Gen(next()));
    }

    [Fact]
    public void Poller_never_edits_faster_than_gap()
    {
        var v = new Vloop();
        var s = new Edits();
        var n = 0;
        var stamps = new List<double>();
        s.Hook = (_, _, _) =>
        {
            stamps.Add(v.Clock.Monotonic());
            return Task.CompletedTask;
        };
        v.Run(() => Progress.Watch<bool>(s, 1, 5, new Live(() => n++), "sfw", async _ =>
        {
            await v.Clock.Sleep(0.4);
            return true;
        }, v.Platform, 0.05));
        Assert.InRange(stamps.Count, 3, 9);
        Assert.All(stamps.Zip(stamps.Skip(1)), p => Assert.True(p.Second - p.First >= 0.045));
    }

    [Fact]
    public void Poller_swallows_edit_errors_and_stops()
    {
        var v = new Vloop();
        var s = new Edits { Fail = true };
        var feed = new Feed([Gen(1), Gen(2), Gen(3)]);
        var calls = v.Run(async () =>
        {
            await Progress.Watch<bool>(s, 1, 5, feed, "sfw", async _ =>
            {
                await v.Clock.Sleep(0.05);
                return true;
            }, v.Platform, 0.01);
            var calls = feed.Calls;
            await v.Clock.Sleep(0.05);
            return calls;
        });
        Assert.True(s.Edited.Count > 0 && feed.Calls == calls);
    }

    [Fact]
    public void Poller_404_falls_back_quietly()
    {
        var v = new Vloop();
        var s = new Edits();
        var feed = new Feed([null]);
        v.Run(() => Progress.Watch<bool>(s, 1, 5, feed, "sfw", async _ =>
        {
            await v.Clock.Sleep(0.08);
            return true;
        }, v.Platform, 0.01));
        Assert.True(s.Edited.Count == 0 && feed.Calls == 1);
    }

    [Fact]
    public void Poller_skips_without_placeholder()
    {
        var v = new Vloop();
        var s = new Edits();
        var feed = new Feed([Gen(5)]);
        var poll = v.Run(() => Progress.Watch<Poller?>(s, 1, null, feed, "sfw", async p =>
        {
            await v.Clock.Sleep(0.03);
            return p;
        }, v.Platform, 0.01));
        Assert.True(poll == null && feed.Calls == 0);
    }

    sealed class FakeClient(Exception? answer) : ImageClient("http://x")
    {
        public override Task<(byte[] Data, string Kind)> Request(string method, string path, double wait = 300, JsonNode? json = null, byte[]? data = null, string? contentType = null, CancellationToken ct = default)
        {
            Assert.True((method, path) == ("GET", "/progress") && wait <= 5);
            if (answer != null) throw answer;
            return Task.FromResult(("{\"phase\": \"loading\", \"percent\": 3}"u8.ToArray(), "application/json"));
        }
    }

    [Fact]
    public void Image_client_progress()
    {
        Assert.Equal(3L, PyJson.ToPlain(new FakeClient(null).Progress().GetAwaiter().GetResult()!["percent"]));
        Assert.Null(new FakeClient(new ServiceError("image 404", 404)).Progress().GetAwaiter().GetResult());
        Assert.Throws<ServiceError>(() => new FakeClient(new ServiceError("image 500", 500)).Progress().GetAwaiter().GetResult());
    }

    class SlowImage(IClock clock, IEnumerable<object?> snaps, bool fail = false) : FakeImage
    {
        public readonly Feed Feed = new(snaps);
        public int? PollsAtEnd;

        public override bool Polls => true;

        public override Task<JsonNode?> Progress(CancellationToken ct = default) => Feed.Progress(ct);

        public override async Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
        {
            await clock.Sleep(0.12);
            PollsAtEnd = Feed.Calls;
            if (fail) throw new RuntimeError("cuda oom");
            return await base.Generate(prompt, width, height, selfPortrait, refs, refScale, tier, ct);
        }
    }

    static T Gapped<T>(Func<T> work)
    {
        var was = Progress.WatchGap;
        Progress.WatchGap = 0.01;
        try
        {
            return work();
        }
        finally
        {
            Progress.WatchGap = was;
        }
    }

    [Fact]
    public void Render_shows_live_progress_then_picture()
    {
        var v = new Vloop(mono: 0);
        var image = new SlowImage(v.Clock, [Load(20), Gen(50), Gen(97)]);
        var b = new BenchOn(v, image);
        b.Ctx.TriggerText = "draw a cup of tea";
        var output = Gapped(() => v.Run(async () =>
        {
            var o = await b.Tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "a cup of tea" }, b.Ctx);
            await v.Clock.Sleep(0.05);
            return o;
        }));
        Assert.Contains("image posted", output);
        var kinds = b.Surface.Events.Where(e => (string)e[0]! is "status" or "edit_status" or "image" or "replaced").ToList();
        Assert.True(Ev.Match(kinds[0], ["status", 10L, "Generating sfw image..."]));
        var texts = kinds.Where(e => (string)e[0]! == "edit_status").Select(e => (string)e[2]!).ToList();
        Assert.Equal(["Loading sfw image model... 20%", "Generating sfw image... 50%", "Generating sfw image... 97%"], texts);
        Assert.True((string)kinds[^2][0]! == "image" && (string)kinds[^1][0]! == "replaced");
        Assert.Equal(image.Feed.Calls, image.PollsAtEnd);
    }

    [Fact]
    public void Render_failure_stops_poller()
    {
        var v = new Vloop();
        var image = new SlowImage(v.Clock, [Gen(10)], fail: true);
        var b = new BenchOn(v, image);
        b.Ctx.TriggerText = "draw a cup of tea";
        var (output, calls) = Gapped(() => v.Run(async () =>
        {
            var o = await b.Tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "a cup of tea" }, b.Ctx);
            var calls = image.Feed.Calls;
            await v.Clock.Sleep(0.05);
            return (o, calls);
        }));
        Assert.StartsWith("error:", output);
        Assert.Equal(calls, image.Feed.Calls);
        Assert.True((string)b.Surface.Events[^1][0]! == "edit_status" && ((string)b.Surface.Events[^1][2]!).Contains("Couldn't make"));
    }

    sealed class BenchOn
    {
        public readonly FakeSurface Surface = new();
        public readonly Tools Tools;
        public readonly RunContext Ctx = new() { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };

        public BenchOn(Vloop v, IImageClient image)
        {
            var memory = new Memory(":memory:", v.Clock, v.Platform.Random);
            Tools = new Tools(Surface, memory, v.Platform, image: image, deepseek: new FakeDeepSeek(), voice: new FakeVoice(), selfId: 99, screen: new FakeScreen(), clock: new ManualClock());
        }
    }

    [Fact]
    public void Placeholder_never_has_prompt()
    {
        Assert.Equal("Loading sfw image model... 42%", Progress.Line(Load(42), "sfw"));
        Assert.Equal("Generating sfw image... 57%", Progress.Line(Gen(57), "sfw"));
        Assert.Equal("Loading sfw image model... 3%", Progress.Line(new JsonObject { ["phase"] = "loading", ["percent"] = 3, ["prompt"] = "secret words" }, "sfw"));
        Assert.Null(Progress.Line(new JsonObject { ["phase"] = "idle" }, "sfw"));
        Assert.EndsWith("100%", Progress.Line(new JsonObject { ["phase"] = "loading", ["percent"] = 250 }, "sfw"));
    }

    static RunContext Ctx(long channel, bool force = true, bool voice = false) => new() { ChannelId = channel, Force = force, ViaVoice = voice };

    static T Fresh<T>(Func<T> work)
    {
        var was = Progress.Woke;
        Progress.Woke = new();
        try
        {
            return work();
        }
        finally
        {
            Progress.Woke = was;
        }
    }

    [Fact]
    public void Wake_message_for_slow_llm_reload() => Fresh(() =>
    {
        var v = new Vloop();
        var s = new Status();
        async Task<List<string>> Slow()
        {
            await v.Clock.Sleep(0.12);
            return ["image"];
        }
        var output = v.Run(() => Progress.Wake(s, Ctx(3), Slow, v.Platform, after: 0.03, gap: 0.03));
        Assert.Equal(["image"], output);
        Assert.Equal(["Waking up my brain... 0s"], s.Sent);
        Assert.StartsWith("Brain's awake", s.Edited[^1]);
        var s2 = new Status();
        v.Run(() => Progress.Wake(s2, Ctx(3), Slow, v.Platform, after: 0.03, gap: 0.03));
        Assert.Empty(s2.Sent);
        return true;
    });

    [Fact]
    public void Wake_quiet_when_fast_or_not_direct() => Fresh(() =>
    {
        var v = new Vloop();
        var s = new Status();
        Task<List<string>> Fast() => Task.FromResult(new List<string>());
        async Task<List<string>> Slow()
        {
            await v.Clock.Sleep(0.08);
            return [];
        }
        v.Run(() => Progress.Wake(s, Ctx(4), Fast, v.Platform, after: 0.03));
        v.Run(() => Progress.Wake(s, Ctx(5, force: false), Slow, v.Platform, after: 0.03));
        v.Run(() => Progress.Wake(s, Ctx(6, voice: true), Slow, v.Platform, after: 0.03));
        Assert.True(s.Sent.Count == 0 && s.Edited.Count == 0);
        return true;
    });

    sealed class SleepyGpu(IClock clock) : IGpu
    {
        public IReadOnlyDictionary<string, IModelService> Clients { get; } = new Dictionary<string, IModelService>();
        public bool Locked => false;
        public bool AnyLoading => false;
        public string? Held { get; set; }

        public async Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default)
        {
            await clock.Sleep(0.1, ct);
            return [];
        }

        public Task Release(string name, CancellationToken ct = default) => Task.CompletedTask;

        public Task ReleaseAll(CancellationToken ct = default) => Task.CompletedTask;

        public JsonObject Status() => new();
    }

    [Fact]
    public void Agent_wakes_brain_on_slow_direct_ping() => Fresh(() =>
    {
        var (after, every) = (Progress.WakeAfter, Progress.WakeEvery);
        Progress.WakeAfter = 0.03;
        Progress.WakeEvery = 0.03;
        try
        {
            var b = new Bench();
            b.Ctx.Force = true;
            b.Ctx.TriggerText = "cinder you there";
            b.Ask(new Agent(new FakeLLM([Llm.Say("yeah im here, was napping")]), b.Tools, "persona", b.Platform, gpu: new SleepyGpu(b.V.Clock)), "mia: cinder you there");
            Assert.True(b.Surface.Has("status", 10L, "Waking up my brain... 0s"));
            Assert.Contains(b.Surface.Events, e => (string)e[0]! == "edit_status" && ((string)e[2]!).StartsWith("Brain's awake", StringComparison.Ordinal));
        }
        finally
        {
            (Progress.WakeAfter, Progress.WakeEvery) = (after, every);
        }
        return true;
    });
}
