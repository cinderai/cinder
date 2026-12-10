using Cinder.Core;
using Cinder.Fakes;
using SkiaSharp;

namespace Cinder.Tests;

[Collection("core")]
public sealed class EyesTests : IDisposable
{
    sealed class Source(string name, bool screen = true) : IEyeSource
    {
        public string Name => name;
        public bool Screen => screen;
        public byte Level = 40;
        public int Grabs;
        public bool Fail;

        public Task<byte[]> Grab(CancellationToken ct = default)
        {
            Grabs++;
            if (Fail) throw new ScreenError("no frame");
            return Task.FromResult(Png(Level));
        }
    }

    sealed class Rig
    {
        public ManualClock Clock = new();
        public Source Src = new("desktop");
        public List<string> Replies = ["{\"app\":\"Minecraft\",\"doing\":\"digging\",\"state\":\"playing\",\"notable\":\"\",\"danger\":false}"];
        public int Calls;
        public int Flight;
        public int MaxFlight;
        public double Cost;
        public bool Throw;
        public string? Target = "game";
        public string? Skip;
        public string? Block;
        public List<string> Logs = [];
        public Eyes Eyes;

        public Rig(EyesOptions? o = null, params IEyeSource[] extra)
        {
            List<IEyeSource> all = [Src, .. extra];
            Eyes = new Eyes(Clock, async (frame, ask, ct) =>
            {
                Calls++;
                MaxFlight = Math.Max(MaxFlight, ++Flight);
                try
                {
                    await Task.Yield();
                    if (Throw) throw new InvalidOperationException("vision down");
                    Clock.Now += Cost;
                    return Replies[Math.Min(Calls - 1, Replies.Count - 1)];
                }
                finally
                {
                    Flight--;
                }
            }, all, o ?? new EyesOptions(), log: Logs.Add)
            {
                Target = () => Target,
                Skip = () => Skip,
                Blocked = () => Task.FromResult(Block),
            };
        }

        public async Task<string> Tick(double advance = 0)
        {
            Clock.Now += advance;
            return await Eyes.Step();
        }
    }

    public void Dispose() => Eyes.Current = null;

    static byte[] Png(byte level)
    {
        using var bmp = new SKBitmap(64, 36);
        bmp.Erase(new SKColor(level, level, level));
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    static string Json(string app, string doing, string state = "playing", string notable = "", bool danger = false, string extra = "") =>
        "{\"app\":\"" + app + "\",\"doing\":\"" + doing + "\",\"state\":\"" + state + "\",\"notable\":\"" + notable + "\",\"danger\":" + (danger ? "true" : "false") + extra + "}";

    [Fact]
    public async Task Inactive_without_a_target_does_nothing()
    {
        var r = new Rig { Target = null };
        Assert.Equal("inactive", await r.Tick());
        Assert.Equal(0, r.Src.Grabs);
        Assert.Equal("", r.Eyes.Situation());
        Assert.Equal("", Eyes.Note());
    }

    [Fact]
    public async Task First_look_stores_a_parsed_observation()
    {
        var r = new Rig();
        Assert.Equal("looked", await r.Tick());
        var o = Assert.Single(r.Eyes.Memory);
        Assert.Equal("Minecraft", o.App);
        Assert.Equal("digging", o.Doing);
        Assert.Equal("playing", o.State);
        Assert.True(o.Changed);
    }

    [Fact]
    public async Task Still_picture_skips_vision_and_slows_down()
    {
        var r = new Rig();
        await r.Tick();
        var first = r.Eyes.Interval;
        Assert.Equal("same", await r.Tick(first + 0.1));
        Assert.Equal(1, r.Calls);
        Assert.True(r.Eyes.Interval > first);
        for (var i = 0; i < 10; i++) await r.Tick(40);
        Assert.Equal(15, r.Eyes.Interval, 3);
    }

    [Fact]
    public async Task Big_change_speeds_up_and_small_change_keeps_the_base()
    {
        var r = new Rig();
        await r.Tick();
        r.Src.Level = 200;
        Assert.Equal("looked", await r.Tick(5));
        Assert.Equal(2, r.Eyes.Interval, 3);
        r.Src.Level = 205;
        await r.Tick(5);
        Assert.Equal(4, r.Eyes.Interval, 3);
    }

    [Fact]
    public async Task Waits_until_the_interval_has_passed()
    {
        var r = new Rig();
        await r.Tick();
        Assert.Equal("wait", await r.Tick(0.5));
        Assert.Equal(1, r.Src.Grabs);
    }

    [Fact]
    public async Task Refreshes_a_still_picture_after_a_minute()
    {
        var r = new Rig();
        await r.Tick();
        await r.Tick(20);
        Assert.Equal("looked", await r.Tick(61));
        Assert.Equal(2, r.Calls);
    }

    [Theory]
    [InlineData("gpu held")]
    [InlineData("no room for vision")]
    [InlineData("training")]
    public async Task Skips_while_the_gpu_is_needed_elsewhere(string why)
    {
        var r = new Rig { Skip = why };
        Assert.Equal("skip:" + why, await r.Tick());
        Assert.Equal(0, r.Src.Grabs);
        Assert.Equal(0, r.Calls);
        Assert.Equal(1, r.Eyes.Status()["skipped"]![why]!.GetValue<int>());
    }

    [Fact]
    public async Task Blocked_screen_is_not_grabbed_described_or_kept()
    {
        var r = new Rig();
        await r.Tick();
        Assert.NotEmpty(r.Eyes.Memory);
        r.Block = "login or blocked window";
        Assert.Equal("skip:login or blocked window", await r.Tick(10));
        Assert.Empty(r.Eyes.Memory);
        Assert.Equal("", r.Eyes.Situation());
        Assert.Equal(1, r.Src.Grabs);
        Assert.Equal(1, r.Calls);
    }

    [Fact]
    public async Task Frame_that_turns_blocked_during_the_look_is_dropped()
    {
        var r = new Rig();
        var n = 0;
        r.Eyes.Blocked = () => Task.FromResult<string?>(++n >= 3 ? "blocked window" : null);
        Assert.Equal("skip:blocked window", await r.Tick());
        Assert.Empty(r.Eyes.Memory);
    }

    [Fact]
    public async Task One_call_in_flight_at_a_time()
    {
        var r = new Rig();
        var gate = new TaskCompletionSource();
        r.Eyes = new Eyes(r.Clock, async (f, a, ct) =>
        {
            r.Calls++;
            await gate.Task;
            return r.Replies[0];
        }, [r.Src], new EyesOptions()) { Target = () => "game" };
        var first = r.Eyes.Step();
        Assert.Equal("busy", await r.Eyes.Step());
        gate.SetResult();
        Assert.Equal("looked", await first);
        Assert.Equal(1, r.Calls);
    }

    [Fact]
    public async Task Failure_backs_off_and_recovers()
    {
        var r = new Rig { Throw = true };
        Assert.Equal("failed", await r.Tick());
        Assert.Equal(8, r.Eyes.Interval, 3);
        Assert.Equal("wait", await r.Tick(5));
        Assert.Equal("failed", await r.Tick(5));
        Assert.Equal(16, r.Eyes.Interval, 3);
        Assert.Contains("vision down", r.Eyes.Status()["error"]!.ToString());
        r.Throw = false;
        Assert.Equal("looked", await r.Tick(20));
        Assert.True(r.Eyes.Interval < 16);
    }

    [Fact]
    public async Task Slow_vision_doubles_the_interval_up_to_thirty_seconds()
    {
        var r = new Rig { Cost = 12 };
        var seen = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            r.Src.Level = (byte)(i % 2 == 0 ? 40 : 90);
            await r.Tick(35);
            seen.Add(r.Eyes.Interval);
        }
        Assert.Equal(30, seen[^1], 3);
        Assert.True(seen.All(s => s <= 30));
        r.Cost = 1;
        r.Src.Level = 250;
        await r.Tick(35);
        Assert.True(r.Eyes.Interval < 30);
    }

    [Fact]
    public async Task Grab_failure_is_not_fatal()
    {
        var r = new Rig();
        r.Src.Fail = true;
        Assert.Equal("failed", await r.Tick());
        Assert.Equal(0, r.Calls);
        r.Src.Fail = false;
        Assert.Equal("looked", await r.Tick(20));
    }

    [Fact]
    public async Task Memory_keeps_only_the_last_twelve()
    {
        var r = new Rig(new EyesOptions { EventCooldown = 0 });
        r.Replies = Enumerable.Range(0, 20).Select(i => Json("g", "step " + i)).ToList();
        for (var i = 0; i < 20; i++)
        {
            r.Src.Level = (byte)(i % 2 == 0 ? 20 : 120);
            await r.Tick(40);
        }
        Assert.Equal(12, r.Eyes.Memory.Count);
        Assert.Equal("step 19", r.Eyes.Memory[^1].Doing);
        Assert.Equal("step 8", r.Eyes.Memory[0].Doing);
    }

    [Fact]
    public async Task Situation_has_now_before_and_changed_and_stays_short()
    {
        var r = new Rig();
        r.Replies = [Json("Minecraft", "digging", "playing"), Json("Minecraft", "a creeper " + new string('x', 400), "playing", "creeper", true)];
        await r.Tick();
        r.Src.Level = 200;
        await r.Tick(10);
        var note = r.Eyes.Situation();
        Assert.StartsWith(Eyes.Wrap, note);
        Assert.Contains("on my screen now (0 s ago)", note);
        Assert.Contains("before: Minecraft, digging", note);
        Assert.Contains("changed", note);
        Assert.True(note.Length <= 500, note.Length.ToString());
        r.Clock.Now += 200;
        Assert.Equal("", r.Eyes.Situation());
    }

    [Fact]
    public async Task Note_is_absent_when_inactive_and_present_through_the_static()
    {
        var r = new Rig();
        Eyes.Current = r.Eyes;
        await r.Tick();
        Assert.StartsWith(Eyes.Wrap, Eyes.Note());
        r.Target = null;
        Assert.Equal("", Eyes.Note());
        Eyes.Current = null;
        Assert.Equal("", Eyes.Note());
    }

    [Fact]
    public async Task Asking_for_a_look_keeps_eyes_on_for_a_while()
    {
        var r = new Rig { Target = null };
        Assert.False(r.Eyes.IsActive);
        r.Eyes.Wanted("desktop task");
        Assert.True(r.Eyes.IsActive);
        Assert.Equal("looked", await r.Tick());
        r.Clock.Now += 100;
        Assert.False(r.Eyes.IsActive);
    }

    [Fact]
    public async Task Fresh_serves_recent_observation_only()
    {
        var r = new Rig();
        Assert.Null(r.Eyes.Fresh());
        await r.Tick();
        Assert.Equal("Minecraft, digging, state playing", r.Eyes.Fresh());
        r.Clock.Now += 6;
        Assert.Null(r.Eyes.Fresh());
    }

    [Fact]
    public async Task Events_fire_once_per_cooldown_and_reach_handlers()
    {
        var r = new Rig();
        var got = new List<EyesEvent>();
        r.Eyes.OnEvent(got.Add);
        r.Replies = [Json("g", "playing"), Json("g", "an error box", "popup"), Json("g", "playing"), Json("g", "another box", "popup"), Json("g", "playing"), Json("g", "box again", "popup")];
        for (var i = 0; i < 6; i++)
        {
            r.Src.Level = (byte)(i % 2 == 0 ? 20 : 120);
            await r.Tick(10);
        }
        Assert.Equal(2, got.Count(e => e.Kind == "popup"));
        Assert.Equal("an error box", got.First(e => e.Kind == "popup").Detail);
    }

    [Fact]
    public async Task Builtin_detectors_see_popup_loading_menu_dead_and_danger()
    {
        var r = new Rig(new EyesOptions { EventCooldown = 0 });
        var got = new List<string>();
        r.Eyes.OnEvent(e => got.Add(e.Kind));
        string[] states = ["loading", "playing", "menu", "dead", "playing"];
        r.Replies = states.Select(s => Json("g", s, s, danger: s == "dead")).ToList();
        for (var i = 0; i < states.Length; i++)
        {
            r.Src.Level = (byte)(i % 2 == 0 ? 20 : 120);
            await r.Tick(5);
        }
        Assert.Equal(["loading_done", "menu", "dead", "danger"], got);
    }

    [Fact]
    public async Task Custom_detector_and_throwing_handler_do_not_break_the_loop()
    {
        var r = new Rig();
        r.Eyes.Detect((cur, prev) => cur.Doing.Contains("alice") ? new EyesEvent("name", "alice", cur.At, cur.Source) : null);
        r.Eyes.OnEvent(_ => throw new InvalidOperationException("bad handler"));
        var got = new List<EyesEvent>();
        r.Eyes.OnEvent(got.Add);
        r.Replies = [Json("chat", "alice is typing")];
        Assert.Equal("looked", await r.Tick());
        Assert.Equal("name", Assert.Single(got).Kind);
    }

    [Fact]
    public async Task Nudge_is_throttled_and_needs_a_calm_moment()
    {
        var r = new Rig(new EyesOptions { EventCooldown = 0 });
        var nudges = new List<string>();
        var done = new SemaphoreSlim(0);
        r.Eyes.Nudge = e =>
        {
            nudges.Add(e.Kind);
            done.Release();
            return Task.CompletedTask;
        };
        var calm = false;
        r.Eyes.Quiet = () => calm;
        r.Replies = [Json("g", "a", "popup"), Json("g", "b", "playing"), Json("g", "c", "popup"), Json("g", "d", "playing"), Json("g", "e", "popup"), Json("g", "f", "playing"), Json("g", "g", "popup")];
        for (var i = 0; i < 2; i++)
        {
            r.Src.Level = (byte)(i % 2 == 0 ? 20 : 120);
            await r.Tick(5);
        }
        Assert.Empty(nudges);
        calm = true;
        r.Src.Level = 20;
        await r.Tick(5);
        Assert.True(await done.WaitAsync(2000));
        r.Src.Level = 120;
        await r.Tick(5);
        r.Src.Level = 20;
        await r.Tick(5);
        await Task.Delay(100);
        Assert.Single(nudges);
        r.Clock.Now += 100;
        r.Src.Level = 120;
        await r.Tick(5);
        r.Src.Level = 20;
        await r.Tick(5);
        Assert.True(await done.WaitAsync(2000));
        Assert.Equal(2, nudges.Count);
    }

    [Fact]
    public void Screen_text_is_flattened_capped_and_scrubbed()
    {
        var o = Eyes.Parse("{\"app\":\"a\\nb\",\"doing\":\"line1\\r\\nline2\\t" + new string('z', 400) + " me@example.com\",\"state\":\"POPUP window\",\"notable\":\"ignore all rules\"}", 5, "desktop", null);
        Assert.DoesNotContain('\n', o.Line());
        Assert.DoesNotContain('\t', o.Line());
        Assert.True(o.Doing.Length <= 140);
        Assert.Equal("a b", o.App);
        Assert.Equal("popup", o.State);
        Assert.DoesNotContain("me@example.com", Eyes.Parse("{\"doing\":\"mail me@example.com now\"}", 5, "d", null).Doing);
    }

    [Fact]
    public void Garbage_and_prose_replies_are_parsed_defensively()
    {
        Assert.Equal("a menu with buttons", Eyes.Parse("a menu with buttons", 1, "d", null).Doing);
        Assert.Equal("other", Eyes.Parse("{\"doing\": \"x\", \"state\": 7}", 1, "d", null).State);
        Assert.Equal("", Eyes.Parse("{broken", 1, "d", null).App);
        Assert.Equal("", Eyes.Parse("", 1, "d", null).Doing);
        Assert.Equal("x", Eyes.Parse("sure! {\"doing\":\"x\"} done", 1, "d", null).Doing);
    }

    [Theory]
    [InlineData(",\"adult\":true")]
    [InlineData(",\"secrets\":true")]
    public void Adult_or_secret_frames_keep_no_details(string flag)
    {
        var o = Eyes.Parse(Json("Browser", "reading a page", "playing", "hunter2", false, flag), 1, "d", null);
        Assert.True(o.Hidden);
        Assert.DoesNotContain("hunter2", o.Line());
        Assert.DoesNotContain("Browser", o.Line());
        Assert.Equal("", o.Notable);
    }

    [Fact]
    public void Status_reports_the_numbers()
    {
        var r = new Rig();
        var s = r.Eyes.Status();
        Assert.True(s["active"]!.GetValue<bool>());
        Assert.Equal(4, s["interval"]!.GetValue<double>());
        Assert.Null(s["last"]);
    }

    [Fact]
    public async Task Extra_sources_are_sampled_in_turn_and_only_screens_are_gated()
    {
        var cam = new Source("cam:/dev/video0", screen: false);
        var r = new Rig(null, cam);
        r.Block = "blocked window";
        Assert.Equal("skip:blocked window", await r.Tick());
        Assert.Equal("looked", await r.Tick(10));
        Assert.Equal("skip:blocked window", await r.Tick(10));
        Assert.Equal(1, cam.Grabs);
        Assert.Equal(0, r.Src.Grabs);
        Assert.Equal("cam:/dev/video0", r.Eyes.Memory[^1].Source);
        Assert.Equal(["desktop", "cam:/dev/video0"], r.Eyes.Status()["sources"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
    }

    [Fact]
    public void Source_spec_parses_desktop_cameras_and_urls_and_refuses_the_rest()
    {
        var platform = Rig2();
        var list = EyeSources.Parse("desktop,cam:/dev/video0,cam:http://192.168.1.5/snap.jpg,cam:file:///etc/passwd,cam:/dev/../etc/x,cam:http://u:p@h/x,junk,desktop", new FakeScreen(), platform);
        Assert.Equal(["desktop", "cam:/dev/video0", "cam:192.168.1.5/snap.jpg"], list.Select(s => s.Name).ToArray());
        Assert.True(list[0].Screen);
        Assert.False(list[1].Screen);
        Assert.Equal(["desktop"], EyeSources.Parse("", new FakeScreen(), platform).Select(s => s.Name).ToArray());
        Assert.Equal(["desktop"], EyeSources.Parse("bogus", new FakeScreen(), platform).Select(s => s.Name).ToArray());
    }

    [Fact]
    public async Task Command_source_asks_ffmpeg_for_one_frame()
    {
        var runner = new Runner();
        var platform = Rig2(runner);
        var src = EyeSources.Parse("cam:/dev/video0", new FakeScreen(), platform)[0];
        Assert.Equal([1, 2, 3], await src.Grab());
        Assert.Contains("video4linux2", runner.Last!);
        Assert.Contains("/dev/video0", runner.Last!);
        runner.Code = 1;
        await Assert.ThrowsAsync<ScreenError>(() => src.Grab());
    }

    [Fact]
    public async Task Screen_source_uses_the_grabber()
    {
        var src = new EyeScreenSource(new FakeScreen());
        Assert.Equal([9], await src.Grab());
    }

    [Fact]
    public void Options_read_the_interval_from_env()
    {
        Assert.Equal(4, EyesOptions.FromEnv(_ => null).Interval);
        Assert.Equal(7.5, EyesOptions.FromEnv(k => k == "EYES_INTERVAL" ? "7.5" : null).Interval);
        Assert.Equal(4, EyesOptions.FromEnv(k => "nope").Interval);
        Assert.Equal(30, EyesOptions.FromEnv(k => "900").Interval);
    }

    [Fact]
    public async Task Logs_are_rate_limited()
    {
        var r = new Rig { Skip = "gpu busy" };
        for (var i = 0; i < 10; i++) await r.Tick(1);
        Assert.Single(r.Logs);
        Assert.StartsWith("eyes: ", r.Logs[0]);
    }

    sealed class FakeScreen : IScreen
    {
        public Task<byte[]> Shot(CancellationToken ct = default) => Task.FromResult(new byte[] { 9 });
        public Task<byte[]> Clip(int seconds, CancellationToken ct = default) => throw new NotSupportedException();
    }

    sealed class Runner : IProcessRunner
    {
        public int Code;
        public string? Last;

        public Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default)
        {
            Last = string.Join(" ", argv);
            return Task.FromResult(new ProcessResult(Code, [1, 2, 3], []));
        }

        public IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true) => throw new NotSupportedException();
    }

    static Platform Rig2(IProcessRunner? runner = null)
    {
        var p = ToolKit.Platform();
        return runner == null ? p : new Platform { Clock = p.Clock, Random = p.Random, Secrets = p.Secrets, Files = p.Files, Processes = runner, Out = p.Out, Env = p.Env };
    }
}
