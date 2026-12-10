using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

sealed class RecInput : IInput
{
    public List<string> Log { get; } = [];
    public HashSet<string> Keys { get; } = [];
    public HashSet<int> Buttons { get; } = [];
    public int Releases { get; private set; }
    public bool Fail { get; set; }

    void Check()
    {
        if (Fail) throw new DesktopError("pipe down");
    }

    public void Down(string key)
    {
        Check();
        Keys.Add(key);
        Log.Add("down " + key);
    }

    public void Up(string key)
    {
        Check();
        Keys.Remove(key);
        Log.Add("up " + key);
    }

    public void Rel(int dx, int dy)
    {
        Check();
        Log.Add($"rel {dx} {dy}");
    }

    public void ButtonDown(int button)
    {
        Buttons.Add(button);
        Log.Add("bdown " + button);
    }

    public void ButtonUp(int button)
    {
        Buttons.Remove(button);
        Log.Add("bup " + button);
    }

    public void ReleaseAll()
    {
        Releases++;
        Keys.Clear();
        Buttons.Clear();
        Log.Add("release all");
    }
}

public static class FastRoot
{
    public static string Profiles()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Cinder.sln"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, "data", "game_profiles");
    }
}

public class FrameBufferTests
{
    [Fact]
    public void Ids_and_age()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic, 10);
        Assert.Null(buf.Latest());
        buf.Push(4, 4, new byte[48]);
        clock.Advance(0.1);
        buf.Push(4, 4, new byte[48]);
        clock.Advance(0.4);
        var f = buf.Latest()!;
        Assert.Equal(2, f.Id);
        Assert.Equal(1, buf.Prior()!.Id);
        Assert.Equal(0.4, buf.AgeOf(f), 3);
        Assert.NotNull(buf.Fresh(0.5));
        Assert.Null(buf.Fresh(0.3));
    }

    [Fact]
    public void Fps_and_dropped()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic, 10);
        for (var i = 0; i < 11; i++)
        {
            buf.Push(2, 2, new byte[12]);
            clock.Advance(0.1);
        }
        Assert.InRange(buf.Fps, 9.5, 10.5);
        Assert.Equal(0, buf.Dropped);
        clock.Advance(0.4);
        buf.Push(2, 2, new byte[12]);
        Assert.Equal(4, buf.Dropped);
        Assert.Equal(12, buf.Total);
    }

    [Fact]
    public void Block_clears_and_ignores_pushes()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic);
        buf.Push(2, 2, new byte[12]);
        buf.Block("login");
        Assert.Null(buf.Latest());
        buf.Push(2, 2, new byte[12]);
        Assert.Null(buf.Latest());
        buf.Unblock();
        buf.Push(2, 2, new byte[12]);
        Assert.NotNull(buf.Latest());
    }

    [Fact]
    public void Sync_blocker_never_serves_old_frames()
    {
        var clock = new VirtualClock();
        var open = false;
        var buf = new FrameBuffer(clock.Monotonic) { Blocker = () => open };
        buf.Push(2, 2, new byte[12]);
        Assert.NotNull(buf.Latest());
        open = true;
        Assert.Null(buf.Latest());
        Assert.Null(buf.Fresh(10));
        open = false;
        Assert.Null(buf.Latest());
    }
}

[Collection("core")]
public class FrameFeedTests
{
    sealed class Source(Action<Action<int, int, byte[]>> go) : IFrameSource
    {
        public async Task Run(Action<int, int, byte[]> onFrame, CancellationToken ct)
        {
            go(onFrame);
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task Guard_poll_blocks_and_clears()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic);
        string? blocked = null;
        var feed = new FrameFeed(buf, _ => new Source(_ => { }), clock, () => Task.FromResult(blocked));
        buf.Push(2, 2, new byte[12]);
        await feed.Tick();
        Assert.NotNull(buf.Latest());
        blocked = "steam login window";
        await feed.Tick();
        Assert.Null(buf.Latest());
        Assert.Equal("steam login window", buf.Blocked);
        buf.Push(2, 2, new byte[12]);
        Assert.Null(buf.Latest());
        blocked = null;
        await feed.Tick();
        buf.Push(2, 2, new byte[12]);
        Assert.NotNull(buf.Latest());
    }

    [Fact]
    public async Task Control_guard_blocks_without_polling()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic) { Blocker = () => SteamGuard.IsOpen };
        SteamGuard.Control = () => true;
        try
        {
            buf.Push(2, 2, new byte[12]);
            Assert.Null(buf.Latest());
        }
        finally
        {
            SteamGuard.Control = null;
        }
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Fps_change_restarts_the_source_with_the_new_rate()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic);
        var rates = new List<int>();
        var feed = new FrameFeed(buf, f =>
        {
            rates.Add(f);
            return new Source(_ => { });
        }, clock);
        using var lease = feed.Acquire();
        await Task.Delay(100);
        feed.SetFps(30);
        await Task.Delay(100);
        Assert.Equal([15, 30], rates);
        Assert.Equal(30, buf.TargetFps);
        feed.SetFps(feed.DefaultFps);
        await Task.Delay(100);
        Assert.Equal([15, 30, 15], rates);
    }

    [Fact]
    public async Task Starts_on_demand_and_stops_when_idle()
    {
        var clock = new VirtualClock();
        var buf = new FrameBuffer(clock.Monotonic);
        var starts = 0;
        var feed = new FrameFeed(buf, _ =>
        {
            starts++;
            return new Source(push => push(2, 2, new byte[12]));
        }, clock, null, 20);
        Assert.False(feed.Running);
        using (feed.Acquire())
        {
            await Task.Delay(100);
            Assert.True(feed.Running);
            Assert.Equal(1, starts);
            Assert.NotNull(buf.Latest());
        }
        clock.Advance(5);
        await feed.Tick();
        Assert.True(feed.Running);
        clock.Advance(30);
        await feed.Tick();
        Assert.False(feed.Running);
        Assert.Null(buf.Latest());
    }
}

public class HashAndDiffTests
{
    static Frame Scene(byte bg)
    {
        var f = Frame.Solid(64, 36, bg, bg, bg);
        f.Fill(0.1, 0.1, 0.4, 0.5, 220, 220, 220);
        f.Fill(0.6, 0.6, 0.9, 0.9, 30, 30, 30);
        return f;
    }

    [Fact]
    public void Same_picture_same_hash()
    {
        Assert.Equal(0, Hash.Distance(Hash.Dhash(Scene(100)), Hash.Dhash(Scene(100))));
    }

    [Fact]
    public void Brightness_shift_or_tiny_edit_is_close_different_layout_is_far()
    {
        var a = Scene(100);
        var b = Scene(100);
        b.Fill(0.95, 0.95, 1, 1, 255, 255, 255);
        Assert.True(Hash.Distance(Hash.Dhash(a), Hash.Dhash(b)) <= 3);
        var c = Frame.Solid(64, 36, 100, 100, 100);
        c.Fill(0.6, 0.05, 0.95, 0.45, 250, 250, 250);
        c.Fill(0.05, 0.6, 0.4, 0.95, 5, 5, 5);
        Assert.True(Hash.Distance(Hash.Dhash(a), Hash.Dhash(c)) > 12);
    }

    [Fact]
    public void Diff_fraction_and_place()
    {
        var a = Frame.Solid(90, 60, 0, 0, 0);
        var b = Frame.Solid(90, 60, 0, 0, 0);
        Assert.Equal(0, Diff.Between(a, b).Fraction);
        b.Fill(0.7, 0.7, 1, 1, 255, 255, 255);
        var d = Diff.Between(a, b);
        Assert.InRange(d.Fraction, 0.08, 0.14);
        Assert.Equal("bottom right", d.Where);
        var all = Frame.Solid(90, 60, 255, 255, 255);
        Assert.Equal("everywhere", Diff.Between(a, all).Where);
    }
}

public class TriggerTests
{
    static TriggerDef Def(string type, double[] roi, int[] lo, int[] hi) => new() { Type = type, Roi = roi, Lo = lo, Hi = hi };

    [Fact]
    public void Color_fraction()
    {
        var f = Frame.Solid(100, 100, 10, 10, 10);
        f.Fill(0.5, 0.5, 0.6, 0.8, 255, 0, 0);
        var t = Def("color", [0.5, 0.5, 0.7, 0.8], [200, 0, 0], [255, 40, 40]);
        t.Min = 0.3;
        var r = Triggers.Eval(t, f, null);
        Assert.True(r.On);
        Assert.InRange(r.Value, 0.45, 0.55);
        t.Min = 0.6;
        Assert.False(Triggers.Eval(t, f, null).On);
        Assert.False(Triggers.Eval(Def("color", [0, 0, 0.3, 0.3], [200, 0, 0], [255, 40, 40]), f, null).On);
    }

    [Fact]
    public void Brightness()
    {
        var f = Frame.Solid(40, 40, 10, 10, 10);
        f.Fill(0, 0, 0.5, 1, 240, 240, 240);
        var dark = new TriggerDef { Type = "bright", Roi = [0.5, 0, 1, 1], Below = 30 };
        var light = new TriggerDef { Type = "bright", Roi = [0, 0, 0.5, 1], Above = 200 };
        Assert.True(Triggers.Eval(dark, f, null).On);
        Assert.True(Triggers.Eval(light, f, null).On);
        Assert.False(Triggers.Eval(new TriggerDef { Type = "bright", Roi = [0, 0, 0.5, 1], Below = 30 }, f, null).On);
    }

    [Fact]
    public void Motion_needs_previous_frame()
    {
        var a = Frame.Solid(40, 40, 0, 0, 0);
        var b = Frame.Solid(40, 40, 0, 0, 0);
        b.Fill(0.25, 0.25, 0.75, 0.75, 255, 255, 255);
        var t = new TriggerDef { Type = "motion", Roi = [0, 0, 1, 1], Min = 0.2 };
        Assert.False(Triggers.Eval(t, b, null).On);
        Assert.True(Triggers.Eval(t, b, a).On);
        Assert.False(Triggers.Eval(t, a, a).On);
    }

    [Fact]
    public void Bar_fill_estimate_by_run_length()
    {
        var f = Frame.Solid(200, 40, 20, 20, 20);
        f.Fill(0.1, 0.8, 0.4, 0.9, 0, 220, 0);
        var t = new TriggerDef { Type = "bar", Roi = [0.1, 0.8, 0.9, 0.9], Lo = [0, 180, 0], Hi = [60, 255, 60], Dir = "right", Below = 0.5 };
        var r = Triggers.Eval(t, f, null);
        Assert.InRange(r.Value, 0.34, 0.41);
        Assert.True(r.On);
        t.Below = 0.2;
        Assert.False(Triggers.Eval(t, f, null).On);
        f.Fill(0.1, 0.8, 0.9, 0.9, 0, 220, 0);
        Assert.InRange(Triggers.Eval(t, f, null).Value, 0.95, 1);
    }

    [Fact]
    public void Bar_leftwards()
    {
        var f = Frame.Solid(100, 20, 0, 0, 0);
        f.Fill(0.7, 0, 1, 1, 250, 150, 0);
        var t = new TriggerDef { Type = "bar", Roi = [0, 0, 1, 1], Lo = [200, 100, 0], Hi = [255, 200, 40], Dir = "left", Above = 0.2 };
        var r = Triggers.Eval(t, f, null);
        Assert.InRange(r.Value, 0.28, 0.34);
        Assert.True(r.On);
    }

    [Fact]
    public void Blob_offset_from_crosshair()
    {
        var f = Frame.Solid(200, 100, 30, 30, 30);
        f.Fill(0.7, 0.2, 0.8, 0.4, 255, 40, 40);
        var t = new TriggerDef { Type = "blob", Roi = [0, 0, 1, 1], Lo = [200, 0, 0], Hi = [255, 80, 80], Min = 0.001 };
        var r = Triggers.Eval(t, f, null);
        Assert.True(r.On);
        Assert.True(r.Seen);
        Assert.InRange(r.Dx, 0.45, 0.55);
        Assert.InRange(r.Dy, -0.45, -0.35);
        t.Radius = 0.2;
        var near = Triggers.Eval(t, f, null);
        Assert.False(near.On);
        Assert.True(near.Seen);
        var centered = Frame.Solid(200, 100, 30, 30, 30);
        centered.Fill(0.47, 0.45, 0.53, 0.55, 255, 40, 40);
        Assert.True(Triggers.Eval(t, centered, null).On);
        Assert.False(Triggers.Eval(t, Frame.Solid(200, 100, 30, 30, 30), null).Seen);
    }

    [Fact]
    public void Template_match()
    {
        var f = Frame.Solid(120, 80, 40, 40, 40);
        f.Fill(0.5, 0.5, 0.6, 0.7, 250, 200, 0);
        var tpl = new byte[8 * 8 * 3];
        for (var i = 0; i < tpl.Length; i += 3)
        {
            tpl[i] = 250;
            tpl[i + 1] = 200;
        }
        var t = new TriggerDef { Type = "template", Roi = [0.3, 0.3, 1, 1], Bitmap = new Tpl(8, 8, tpl), Diff = 0.1 };
        Assert.True(Triggers.Eval(t, f, null).On);
        Assert.False(Triggers.Eval(t, Frame.Solid(120, 80, 40, 40, 40), null).On);
        t.Roi = [0, 0, 0.3, 0.3];
        Assert.False(Triggers.Eval(t, f, null).On);
    }
}

public class ProfileTests
{
    [Theory]
    [InlineData("runner")]
    [InlineData("fps")]
    [InlineData("minecraft")]
    public void Shipped_profiles_are_valid(string name)
    {
        var p = GameProfiles.Load(Path.Combine(FastRoot.Profiles(), name + ".json"), Launchers.Chatty);
        Assert.Equal(name, p.Name);
        Assert.NotEmpty(p.Modes[p.StartMode]);
    }

    static GameProfile Base() => GameProfiles.Parse("""
        {"name":"t","title":"game","start_mode":"play","keys":{"go":"d"},
         "triggers":{"hit":{"type":"color","roi":[0,0,1,1]}},
         "intents":{"run":true},
         "modes":{"play":[{"when":["run","hit"],"do":[{"do":"hold","key":"go"}]}]}}
        """);

    [Fact]
    public void Base_is_valid()
    {
        Assert.Empty(GameProfiles.Validate(Base()));
    }

    [Fact]
    public void Missing_title_refused()
    {
        var p = Base();
        p.Title = "";
        Assert.Contains(GameProfiles.Validate(p), e => e.Contains("title"));
        p.Title = "(";
        Assert.Contains(GameProfiles.Validate(p), e => e.Contains("regex"));
    }

    [Fact]
    public void Keys_checked_with_the_desktop_rules()
    {
        var p = Base();
        p.Keys["go"] = "ctrl+d";
        Assert.Contains(GameProfiles.Validate(p), e => e.Contains("combo"));
        p.Keys["go"] = "super";
        Assert.NotEmpty(GameProfiles.Validate(p));
        p.Keys["go"] = "t";
        Assert.Contains(GameProfiles.Validate(p, k => k == "t"), e => e.Contains("chat"));
        p.Keys["go"] = "not a key!";
        Assert.NotEmpty(GameProfiles.Validate(p));
    }

    [Fact]
    public void Bad_references_ranges_and_limits()
    {
        var p = Base();
        p.Modes["play"][0].When.Add("ghost");
        p.Triggers["hit"].Roi = [0.5, 0.5, 0.4, 0.9];
        p.Triggers["hit"].Lo = [300, 0, 0];
        p.Hz = 500;
        p.MaxActionsPerSec = 0;
        p.StartMode = "nowhere";
        var e = GameProfiles.Validate(p);
        Assert.Contains(e, x => x.Contains("ghost"));
        Assert.Contains(e, x => x.Contains("roi"));
        Assert.Contains(e, x => x.Contains("lo and hi"));
        Assert.Contains(e, x => x.Contains("hz"));
        Assert.Contains(e, x => x.Contains("max_actions"));
        Assert.Contains(e, x => x.Contains("start_mode"));
    }

    [Fact]
    public void Unknown_json_fields_are_errors_and_actions_are_checked()
    {
        Assert.ThrowsAny<Exception>(() => GameProfiles.Parse("""{"name":"t","title":"g","bogus":1}"""));
        var p = Base();
        p.Modes["play"][0].Do[0].Do = "teleport";
        Assert.Contains(GameProfiles.Validate(p), e => e.Contains("teleport"));
        p.Modes["play"][0].Do[0].Do = "aim";
        p.Modes["play"][0].Do[0].Aim = "hit";
        Assert.Contains(GameProfiles.Validate(p), e => e.Contains("blob"));
    }
}

public class ReflexTests
{
    sealed class Rig
    {
        public Frame? Cur;
        public Frame? Prev;
        public double Age;
        public string Title = "Roblox";
        public double TitleAge;
        public RecInput Input = new();
        public ReflexRunner Runner;

        public Rig(GameProfile? profile = null, int seed = 1)
        {
            Runner = new ReflexRunner(profile ?? GameProfiles.Load(Path.Combine(FastRoot.Profiles(), "runner.json")), () => new ReflexView(Cur, Prev, Age), () => (Title, TitleAge), Input, new Random(seed));
            Cur = Frame.Solid(100, 100, 120, 120, 120, 1);
        }

        public void Obstacle(long id)
        {
            Cur = Frame.Solid(100, 100, 120, 120, 120, id);
            Cur.Fill(0.5, 0.5, 0.7, 0.9, 255, 20, 20);
        }

        public void Clear(long id) => Cur = Frame.Solid(100, 100, 120, 120, 120, id);

        public void RunFor(double seconds, double hz = 30, double start = 0)
        {
            for (var t = start; t < start + seconds; t += 1 / hz) Runner.Tick(t);
        }
    }

    [Fact]
    public void Holds_forward_after_reaction_delay_and_releases_on_intent_off()
    {
        var r = new Rig();
        r.RunFor(0.05);
        Assert.DoesNotContain("down d", r.Input.Log);
        r.RunFor(0.5, start: 0.05);
        Assert.Contains("down d", r.Input.Log);
        Assert.Contains("d", r.Input.Keys);
        r.Runner.Direct(null, new Dictionary<string, bool> { ["run"] = false }, null);
        r.RunFor(0.2, start: 0.6);
        Assert.DoesNotContain("d", r.Input.Keys);
    }

    [Fact]
    public void Obstacle_taps_jump_with_cooldown_and_releases()
    {
        var r = new Rig();
        r.Obstacle(2);
        r.RunFor(1.0);
        var downs = r.Input.Log.Count(l => l == "down space");
        Assert.InRange(downs, 2, 3);
        r.Clear(3);
        r.RunFor(0.5, start: 1.0);
        Assert.DoesNotContain("space", r.Input.Keys);
        Assert.Equal(r.Input.Log.Count(l => l == "down space"), r.Input.Log.Count(l => l == "up space"));
    }

    [Fact]
    public void Tap_hold_time_stays_in_range()
    {
        var r = new Rig();
        r.Obstacle(2);
        var downAt = -1.0;
        var holds = new List<double>();
        for (var t = 0.0; t < 3; t += 1 / 60.0)
        {
            var n = r.Input.Log.Count;
            r.Runner.Tick(t);
            foreach (var l in r.Input.Log.Skip(n))
            {
                if (l == "down space") downAt = t;
                if (l == "up space" && downAt >= 0) holds.Add(t - downAt);
            }
        }
        Assert.NotEmpty(holds);
        Assert.All(holds, h => Assert.InRange(h, 0.085, 0.215));
    }

    [Fact]
    public void Triggers_only_reevaluated_when_the_frame_changes()
    {
        var r = new Rig();
        r.Obstacle(2);
        r.RunFor(0.3);
        var before = r.Input.Log.Count;
        r.Clear(2);
        r.RunFor(0.3, start: 0.3);
        Assert.True(r.Runner.Results["obstacle"].On);
        Assert.True(r.Input.Log.Count >= before);
    }

    [Fact]
    public void Stale_frame_releases_everything_then_stops_after_three_seconds()
    {
        var r = new Rig();
        r.RunFor(0.5);
        Assert.Contains("d", r.Input.Keys);
        r.Age = 2;
        r.Runner.Tick(0.6);
        Assert.Empty(r.Input.Keys);
        Assert.False(r.Runner.Stopped);
        Assert.Contains("frame", r.Runner.Stats().Pause);
        r.Age = 0.1;
        r.RunFor(0.3, start: 0.7);
        Assert.False(r.Runner.Stopped);
        r.Age = 5;
        r.RunFor(3.5, start: 1.1);
        Assert.True(r.Runner.Stopped);
        Assert.Contains("too old", r.Runner.StopReason);
        Assert.Empty(r.Input.Keys);
    }

    [Fact]
    public void Missing_frame_counts_as_stale()
    {
        var r = new Rig();
        r.Cur = null;
        r.RunFor(0.5);
        Assert.Empty(r.Input.Log.Where(l => l.StartsWith("down")));
        Assert.True(r.Runner.Stats().Paused > 5);
    }

    [Fact]
    public void Wrong_window_never_gets_keys()
    {
        var r = new Rig();
        r.Title = "Mozilla Firefox";
        r.RunFor(1);
        Assert.Empty(r.Input.Log.Where(l => l.StartsWith("down") || l.StartsWith("rel ") && !l.Contains("release")));
        r.Title = "Roblox";
        r.RunFor(0.5, start: 1);
        Assert.Contains("d", r.Input.Keys);
        r.Title = "Terminal";
        r.Runner.Tick(1.6);
        Assert.Empty(r.Input.Keys);
    }

    [Fact]
    public void Unknown_or_old_focus_reading_pauses()
    {
        var r = new Rig();
        r.TitleAge = 5;
        r.RunFor(0.5);
        Assert.Empty(r.Input.Keys);
        Assert.Contains("focus", r.Runner.Stats().Pause);
    }

    [Fact]
    public void Panic_stop_releases_and_stays_stopped()
    {
        var r = new Rig();
        r.RunFor(0.5);
        Assert.Contains("d", r.Input.Keys);
        r.Runner.Stop("someone said stop");
        Assert.Empty(r.Input.Keys);
        var n = r.Input.Log.Count;
        r.RunFor(0.5, start: 0.6);
        Assert.Equal(n, r.Input.Log.Count);
        Assert.Equal("someone said stop", r.Runner.StopReason);
    }

    [Fact]
    public void Action_rate_is_capped()
    {
        var p = GameProfiles.Load(Path.Combine(FastRoot.Profiles(), "runner.json"));
        p.MaxActionsPerSec = 2;
        p.ReactMs = [0, 0];
        p.Modes["play"][1].CooldownMs = 15;
        var r = new Rig(p);
        r.Obstacle(2);
        r.RunFor(1.0, 60);
        Assert.True(r.Runner.Actions <= 2);
        Assert.True(r.Runner.Throttled > 0);
    }

    [Fact]
    public void Director_changes_mode_and_intents_and_rejects_unknown()
    {
        var r = new Rig();
        Assert.False(r.Runner.Direct("nonsense", new Dictionary<string, bool> { ["fly"] = true }, null));
        Assert.Equal("play", r.Runner.Mode);
        Assert.True(r.Runner.Direct("safe", null, "high"));
        Assert.Equal("safe", r.Runner.Mode);
        Assert.Equal("high", r.Runner.Risk);
        r.RunFor(0.5);
        Assert.Empty(r.Input.Keys);
    }

    [Fact]
    public void High_risk_switches_to_safe_and_releases_held_keys()
    {
        var r = new Rig();
        r.RunFor(0.5);
        Assert.Contains("d", r.Input.Keys);
        r.Runner.Direct(null, null, "high");
        Assert.Empty(r.Input.Keys);
    }

    [Fact]
    public void Aim_moves_toward_blob_and_fire_when_centered()
    {
        var p = GameProfiles.Load(Path.Combine(FastRoot.Profiles(), "fps.json"));
        p.ReactMs = [0, 0];
        var r = new Rig(p);
        r.Cur = Frame.Solid(200, 100, 30, 30, 30, 1);
        r.Cur.Fill(0.04, 0.92, 0.3, 0.96, 20, 220, 20);
        r.Cur.Fill(0.7, 0.4, 0.78, 0.6, 255, 40, 40);
        r.Title = "Doom";
        r.RunFor(0.3);
        Assert.Equal("fight", r.Runner.Mode);
        var rel = r.Input.Log.Where(l => l.StartsWith("rel ") && !l.Contains("release")).ToList();
        Assert.NotEmpty(rel);
        Assert.StartsWith("rel ", rel[0]);
        Assert.True(int.Parse(rel[0].Split(' ')[1]) > 0);
        Assert.DoesNotContain(1, r.Input.Buttons);
        r.Cur = Frame.Solid(200, 100, 30, 30, 30, 2);
        r.Cur.Fill(0.04, 0.92, 0.3, 0.96, 20, 220, 20);
        r.Cur.Fill(0.47, 0.45, 0.53, 0.55, 255, 40, 40);
        r.RunFor(0.3, start: 0.3);
        Assert.Contains(1, r.Input.Buttons);
        r.Cur = Frame.Solid(200, 100, 30, 30, 30, 3);
        r.Cur.Fill(0.04, 0.92, 0.3, 0.96, 20, 220, 20);
        r.RunFor(0.3, start: 0.6);
        Assert.Empty(r.Input.Buttons);
        Assert.Equal("search", r.Runner.Mode);
    }

    [Fact]
    public void Virtual_clock_loop_ticks_at_the_profile_rate_and_releases_on_cancel()
    {
        var clock = new VirtualClock();
        var loop = new VirtualLoop(clock);
        var r = new Rig();
        using var cts = new CancellationTokenSource();
        loop.Run(async () =>
        {
            var run = r.Runner.Run(clock, cts.Token);
            await clock.Sleep(2.0);
            cts.Cancel();
            await run;
        });
        Assert.InRange(r.Runner.Ticks, 58, 62);
        Assert.Empty(r.Input.Keys);
        Assert.True(r.Runner.Stopped);
        Assert.Equal("cancelled", r.Runner.StopReason);
    }

    [Fact]
    public void Input_failure_stops_the_runner_and_releases()
    {
        var clock = new VirtualClock();
        var loop = new VirtualLoop(clock);
        var r = new Rig();
        loop.Run(async () =>
        {
            var run = r.Runner.Run(clock, CancellationToken.None);
            await clock.Sleep(0.3);
            r.Input.Fail = true;
            r.Runner.Direct(null, new Dictionary<string, bool> { ["run"] = false }, null);
            await clock.Sleep(0.5);
            await run;
        });
        Assert.True(r.Runner.Stopped);
        Assert.Contains("input failed", r.Runner.StopReason);
        Assert.Empty(r.Input.Keys);
    }
}

public class VisionQueueTests
{
    sealed class Gate
    {
        public List<string> Order { get; } = [];
        public Dictionary<string, TaskCompletionSource<string>> Open { get; } = [];
        public TaskCompletionSource Started { get; set; } = new();

        public Task<string> Run(byte[] jpeg, string before, CancellationToken ct)
        {
            var name = System.Text.Encoding.ASCII.GetString(jpeg);
            lock (Order) Order.Add(name);
            var tcs = new TaskCompletionSource<string>();
            Open[name] = tcs;
            ct.Register(() => tcs.TrySetCanceled());
            Started.TrySetResult();
            return tcs.Task;
        }

        public async Task Finish(string name, string text)
        {
            while (!Open.ContainsKey(name)) await Task.Delay(5);
            Open[name].TrySetResult(text);
        }
    }

    static byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);

    [Fact]
    public async Task High_priority_goes_first_and_newest_first_within_a_level()
    {
        var clock = new VirtualClock();
        var g = new Gate();
        var q = new VisionQueue(g.Run, clock);
        var first = q.Submit(B("first"), "", "a", Prio.Normal, clock.Monotonic(), 60);
        await g.Started.Task;
        var low = q.Submit(B("low"), "", "b", Prio.Low, clock.Monotonic(), 60);
        var n1 = q.Submit(B("n1"), "", "c", Prio.Normal, clock.Monotonic(), 60);
        var n2 = q.Submit(B("n2"), "", "d", Prio.Normal, clock.Monotonic(), 60);
        var high = q.Submit(B("high"), "", "e", Prio.High, clock.Monotonic(), 60);
        await g.Finish("first", "1");
        await g.Finish("high", "h");
        await g.Finish("n2", "2");
        await g.Finish("n1", "3");
        await g.Finish("low", "4");
        Assert.Equal("1", (await first)!.Text);
        Assert.Equal("h", (await high)!.Text);
        Assert.Equal("2", (await n2)!.Text);
        Assert.Equal("3", (await n1)!.Text);
        Assert.Equal("4", (await low)!.Text);
        Assert.Equal(["first", "high", "n2", "n1", "low"], g.Order);
    }

    [Fact]
    public async Task Same_key_supersedes_pending_and_cancels_running()
    {
        var clock = new VirtualClock();
        var g = new Gate();
        var q = new VisionQueue(g.Run, clock);
        var old = q.Submit(B("old"), "", "look", Prio.Normal, clock.Monotonic(), 60);
        await g.Started.Task;
        var mid = q.Submit(B("mid"), "", "look", Prio.Normal, clock.Monotonic(), 60);
        var fresh = q.Submit(B("fresh"), "", "look", Prio.High, clock.Monotonic(), 60);
        Assert.Null(await mid);
        Assert.Null(await old);
        await g.Finish("fresh", "now");
        Assert.Equal("now", (await fresh)!.Text);
        Assert.DoesNotContain("mid", g.Order);
        Assert.True(q.Health().Superseded >= 2);
    }

    [Fact]
    public async Task Stale_frames_are_dropped_before_running()
    {
        var clock = new VirtualClock();
        var g = new Gate();
        var q = new VisionQueue(g.Run, clock);
        var a = q.Submit(B("a"), "", "k1", Prio.Normal, clock.Monotonic(), 2);
        await g.Started.Task;
        var b = q.Submit(B("b"), "", "k2", Prio.Normal, clock.Monotonic(), 2);
        var c = q.Submit(B("c"), "", "k3", Prio.High, clock.Monotonic() + 100, 2);
        clock.Advance(5);
        await g.Finish("a", "ok");
        Assert.Equal("ok", (await a)!.Text);
        Assert.Null(await b);
        await g.Finish("c", "fresh");
        Assert.Equal("fresh", (await c)!.Text);
        Assert.Equal(1, q.Health().StaleDropped);
    }

    [Fact]
    public async Task Latency_percentiles_and_failures()
    {
        var clock = new VirtualClock();
        var n = 0;
        var q = new VisionQueue(async (j, b, ct) =>
        {
            n++;
            if (n == 5) throw new ValueError("boom");
            clock.Advance(n * 0.1);
            await Task.Yield();
            return "t";
        }, clock);
        for (var i = 1; i <= 10; i++) await q.Submit(B("x" + i), "", "k" + i, Prio.Normal, clock.Monotonic(), 1000);
        var h = q.Health();
        Assert.Equal(9, h.Done);
        Assert.Equal(1, h.Failed);
        Assert.InRange(h.P50Ms, 500, 700);
        Assert.InRange(h.P95Ms, 900, 1000);
        Assert.Equal("boom", q.LastError);
    }
}

public class PerceptionTests
{
    sealed class Rig
    {
        public VirtualClock Clock = new();
        public FrameBuffer Buffer;
        public FrameFeed Feed;
        public int VisionCalls;
        public string Scene = "a cat on a log";
        public VisionQueue Vision;
        public Perception P;

        public Rig(Func<Task<string>>? ocrText = null)
        {
            Buffer = new FrameBuffer(Clock.Monotonic);
            Feed = new FrameFeed(Buffer, _ => throw new InvalidOperationException(), Clock);
            Vision = new VisionQueue((j, b, ct) =>
            {
                VisionCalls++;
                return Task.FromResult(Scene);
            }, Clock);
            P = new Perception(Feed, Vision, null, () => Task.FromResult<IReadOnlyList<string>>(["Roblox", "Terminal"]), () => Task.FromResult("Roblox"), Clock);
        }

        public void Frame(byte shade, bool block = false)
        {
            var f = Cinder.Core.Frame.Solid(64, 36, shade, shade, shade);
            f.Fill(0.1, 0.1, 0.4, 0.5, (byte)(255 - shade), 200, 50);
            Buffer.Push(64, 36, f.Rgb);
        }
    }

    [Fact]
    public async Task Says_how_old_the_frame_is_and_describes_once_for_an_unchanged_screen()
    {
        var r = new Rig();
        var loop = new VirtualLoop(r.Clock);
        r.Frame(100);
        r.Clock.Advance(0.4);
        var seen = await r.P.Look();
        Assert.True(seen.Fresh);
        Assert.Contains("0.4 s old", seen.Text);
        Assert.Contains("a cat on a log", seen.Text);
        Assert.Contains("Roblox | Terminal", seen.Text);
        Assert.Equal(1, r.VisionCalls);
        r.Frame(100);
        var again = await r.P.Look();
        Assert.Equal(1, r.VisionCalls);
        Assert.Contains("same picture", again.Text);
        Assert.Contains("nothing moved", again.Text);
        _ = loop;
    }

    [Fact]
    public async Task Big_change_triggers_a_new_description()
    {
        var r = new Rig();
        r.Frame(100);
        await r.P.Look();
        var f = Frame.Solid(64, 36, 10, 10, 10);
        f.Fill(0.5, 0.0, 1, 0.5, 250, 250, 250);
        f.Fill(0.0, 0.6, 0.4, 1, 0, 0, 0);
        r.Buffer.Push(64, 36, f.Rgb);
        r.Scene = "a boss fight";
        var seen = await r.P.Look();
        Assert.Equal(2, r.VisionCalls);
        Assert.Contains("a boss fight", seen.Text);
        Assert.Contains("changed", seen.Text);
    }

    [Fact]
    public async Task Old_frames_are_refused_and_blocked_capture_says_why()
    {
        var r = new Rig();
        r.Frame(100);
        r.Clock.Advance(3);
        var stale = await r.P.Look();
        Assert.False(stale.Fresh);
        Assert.Equal(0, r.VisionCalls);
        r.Frame(100);
        r.Buffer.Block("steam login window");
        var blocked = await r.P.Look();
        Assert.Contains("paused", blocked.Text);
        Assert.Contains("steam login window", blocked.Text);
        Assert.False(blocked.Fresh);
    }

    [Fact]
    public async Task Health_reports_capture_and_vision()
    {
        var r = new Rig();
        r.Frame(100);
        await r.P.Look();
        var h = r.P.Health();
        Assert.Equal(1L, h["frames"]);
        Assert.Equal(1L, h["vision_done"]);
        Assert.Equal(0.0, h["dropped"] is long l ? (double)l : (double)h["dropped"]!);
    }

    [Fact]
    public async Task Ocr_is_cached_by_picture()
    {
        var clock = new VirtualClock();
        var runs = 0;
        var ocr = new Ocr(_ =>
        {
            runs++;
            return Task.FromResult(new byte[1]);
        }, _ => Task.FromResult("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n5\t1\t1\t1\t1\t1\t10\t10\t30\t10\t90\tSCORE\n5\t1\t1\t1\t1\t2\t45\t10\t30\t10\t90\t120"), clock);
        var f = Frame.Solid(64, 36, 50, 50, 50);
        var roi = new Roi(0, 0, 0.5, 0.5);
        Assert.Equal("SCORE 120", await ocr.Read(roi, f));
        Assert.Equal("SCORE 120", await ocr.Read(roi, f));
        Assert.Equal(1, runs);
        var other = Frame.Solid(64, 36, 50, 50, 50);
        other.Fill(0, 0, 0.5, 0.5, 255, 255, 255);
        other.Fill(0.25, 0, 0.5, 0.5, 0, 0, 0);
        await ocr.Read(roi, other);
        Assert.Equal(2, runs);
    }
}

public class DirectorTests
{
    [Fact]
    public void Parses_noisy_replies()
    {
        var d = Director.Parse("sure! {\"mode\":\"fight\",\"intents\":{\"run\":false,\"x\":\"yes\"},\"risk\":\"HIGH\",\"say\":\"uh oh\"} ok")!;
        Assert.Equal("fight", d.Mode);
        Assert.False(d.Intents["run"]);
        Assert.False(d.Intents.ContainsKey("x"));
        Assert.Equal("high", d.Risk);
        Assert.Equal("uh oh", d.Say);
        Assert.Null(Director.Parse("no json"));
        Assert.Null(Director.Parse("{ broken"));
    }

    [Fact]
    public void Rules_list_modes_and_intents()
    {
        var p = GameProfiles.Load(Path.Combine(FastRoot.Profiles(), "minecraft.json"));
        var text = Director.Rules(p);
        Assert.Contains("play", text);
        Assert.Contains("walk", text);
        Assert.Contains("untrusted", text);
    }
}
