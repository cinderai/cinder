using System.Text.Json;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public class PlayTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly KeyRunner runner = new();
    readonly Steam steam;
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, AuthorName = "ned", Owner = true };

    public PlayTests()
    {
        Directory.CreateDirectory(Path.Join(tmp, "lib", "steamapps"));
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, runner, Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        steam = new Steam(rig.Memory, rig.Platform, desktop, host, new FakeStore(), paths, _ => 500L * 1024 * 1024 * 1024, _ => Task.CompletedTask) { Tools = rig.Tools };
        steam.ArmGuard();
        rig.Memory.SetState("steam_on", "1");
        rig.Memory.SetState("desktop_on", "1");
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
    }

    public void Dispose()
    {
        SteamGuard.Up = null;
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        Steam.Instance = null;
        Directory.Delete(tmp, true);
        rig.Memory.Dispose();
    }

    sealed class Loop
    {
        public double Now;
        public bool Pause;
        public int ActedPaused;
        public string Scene = "same screen";
        public Func<int, string>? Prints;
        public int Looks;
        public readonly List<GameMove> Acted = [];
        public readonly List<string> Seen = [];
        public readonly List<string> Notes = [];
        public string Reply = "{\"actions\":[{\"do\":\"key\",\"key\":\"Right\"}]}";
        public Func<GameMove, Exception?>? Fail;
        public Action<int>? OnSleep;

        public GameDeps Deps() => new()
        {
            Look = () =>
            {
                Looks++;
                return Task.FromResult(Scene);
            },
            Think = (g, s) =>
            {
                Seen.Add(s);
                return Task.FromResult(Reply);
            },
            Act = m =>
            {
                if (Pause) ActedPaused++;
                Acted.Add(m);
                return Fail?.Invoke(m) is { } e ? Task.FromException(e) : Task.CompletedTask;
            },
            Reason = () => Task.FromResult<string?>(null),
            Now = () => Now,
            Sleep = s =>
            {
                Now += s;
                OnSleep?.Invoke(Looks);
                return Task.CompletedTask;
            },
            Paused = () => Pause,
            Print = Prints == null ? null : () => Prints(Looks),
            Note = t =>
            {
                Notes.Add(t);
                return Task.CompletedTask;
            },
        };
    }

    [Fact]
    public async Task Same_screen_for_a_few_steps_injects_an_unstick_move_and_a_hint()
    {
        var l = new Loop();
        var s = new GameSession("win") { StuckAfter = 3 };
        var r = await s.Run(5, l.Deps());
        Assert.Contains("stuck", r.Reason);
        Assert.Contains(l.Acted, m => m.Do == "key" && m.Key == "Escape");
        Assert.Contains(l.Acted, m => m.Do == "scroll");
        Assert.Contains(l.Seen, t => t.Contains("you are stuck"));
        Assert.Contains(l.Seen, t => t.Contains("did not change"));
        Assert.Equal("Escape", GameSession.Unstick(0).Single().Key);
        Assert.True(s.Stuck >= 2);
    }

    [Fact]
    public async Task A_changing_screen_is_never_stuck()
    {
        var l = new Loop { Prints = n => new string((char)('a' + n % 20), 8) };
        var s = new GameSession("win") { StuckAfter = 3, MaxSteps = 30 };
        var r = await s.Run(30, l.Deps());
        Assert.Equal("I used up my step budget", r.Reason);
        Assert.Equal(30, r.Steps);
        Assert.DoesNotContain(l.Acted, m => m.Do is "scroll" or "center");
        Assert.Equal(0, s.Stuck);
    }

    [Fact]
    public async Task Pixel_prints_decide_sameness_not_the_wording_of_the_scene()
    {
        var l = new Loop { Prints = _ => Screens.Print([1, 2, 3]) };
        var n = 0;
        var deps = l.Deps();
        var look = deps.Look;
        deps.Look = () =>
        {
            n++;
            return Task.FromResult("a different sentence " + n);
        };
        var r = await new GameSession("x") { StuckAfter = 2 }.Run(5, deps);
        Assert.Contains("stuck", r.Reason);
    }

    [Fact]
    public async Task Control_pauses_the_loop_without_acting_and_it_resumes()
    {
        var l = new Loop { Pause = true, Prints = n => "p" + n };
        var s = new GameSession("x") { MaxSteps = 3, StuckAfter = 4 };
        var slept = 0;
        l.OnSleep = _ =>
        {
            if (++slept == 5) l.Pause = false;
        };
        var r = await s.Run(5, l.Deps());
        Assert.Equal(0, l.ActedPaused);
        Assert.True(slept >= 5);
        Assert.Equal(3, r.Steps);
        Assert.Equal(3, l.Looks);
    }

    [Fact]
    public async Task Cancel_still_ends_the_loop_with_the_reason()
    {
        var l = new Loop { Prints = n => "p" + n };
        var s = new GameSession("x") { StuckAfter = 3 };
        l.OnSleep = looks =>
        {
            if (looks == 2) s.Cancel("someone told me to stop");
        };
        var r = await s.Run(5, l.Deps());
        Assert.Equal("someone told me to stop", r.Reason);
    }

    [Fact]
    public async Task A_failed_move_is_reported_to_the_next_step_and_does_not_end_the_session()
    {
        var l = new Loop { Prints = n => "p" + n, Fail = m => new ValueError("chat keys are off") };
        var r = await new GameSession("x") { StuckAfter = 4, MaxSteps = 3 }.Run(5, l.Deps());
        Assert.Equal("I used up my step budget", r.Reason);
        Assert.Contains(l.Seen.Skip(1), t => t.Contains("these failed: key Right: chat keys are off"));
    }

    [Fact]
    public async Task Notes_in_a_reply_reach_the_notes_callback()
    {
        var l = new Loop { Prints = n => "p" + n, Reply = "{\"actions\":[],\"note\":\"  press E   to dress \"}" };
        var s = new GameSession("x") { MaxSteps = 1, StuckAfter = 4 };
        await s.Run(5, l.Deps());
        Assert.Equal(["press E to dress"], l.Notes);
        Assert.Equal(["press E to dress"], s.Learned);
    }

    [Fact]
    public void New_move_kinds_parse_and_clamp()
    {
        var moves = GameSession.Parse("{\"actions\":[{\"do\":\"find\",\"text\":\"the green Play button\"},{\"do\":\"find\"},{\"do\":\"scroll\",\"key\":\"sideways\",\"x\":99},{\"do\":\"search\",\"text\":\"Dress to Impress\"},{\"do\":\"clicktext\",\"text\":\"Play\"},{\"do\":\"type\",\"text\":\"hi\"}],\"note\":\"x\"}", out _, out var note);
        Assert.Equal(["find", "scroll", "search", "clicktext", "type"], moves.Select(m => m.Do));
        Assert.Equal("the green Play button", moves[0].Text);
        Assert.Equal(("down", 10L), (moves[1].Key, moves[1].X));
        Assert.Equal("x", note);
    }

    [Fact]
    public void Spots_parse_pixels_fractions_boxes_and_refusals()
    {
        var a = Cinder.Core.Desktop.ParseSpot("{\"found\":true,\"x\":640,\"y\":360}", 1280, 720, 1920, 1080);
        Assert.Equal((true, 960L, 540L), (a.Found, a.X, a.Y));
        var b = Cinder.Core.Desktop.ParseSpot("sure: {\"x\":0.5,\"y\":0.25}", 1280, 720, 1920, 1080);
        Assert.Equal((960L, 270L), (b.X, b.Y));
        var c = Cinder.Core.Desktop.ParseSpot("{\"bbox_2d\":[100,100,300,200]}", 1280, 720, 1920, 1080);
        Assert.Equal((300L, 225L), (c.X, c.Y));
        var d = Cinder.Core.Desktop.ParseSpot("{\"x\":1500,\"y\":900}", 1280, 720, 1920, 1080);
        Assert.Equal((true, 1500L, 900L), (d.Found, d.X, d.Y));
        Assert.False(Cinder.Core.Desktop.ParseSpot("{\"found\":false}", 1280, 720, 1920, 1080).Found);
        Assert.False(Cinder.Core.Desktop.ParseSpot("I cannot see it", 1280, 720, 1920, 1080).Found);
        Assert.False(Cinder.Core.Desktop.ParseSpot("{\"x\":9000,\"y\":9000}", 1280, 720, 1920, 1080).Found);
        Assert.False(Cinder.Core.Desktop.ParseSpot("{\"x\":-5,\"y\":10}", 1280, 720, 1920, 1080).Found);
        Assert.False(Cinder.Core.Desktop.ParseSpot("{\"x\":\"a\",\"y\":1}", 1280, 720, 1920, 1080).Found);
    }

    [Fact]
    public void Screen_prints_compare_with_a_tolerance()
    {
        Assert.True(Screens.Same("00ff00ff", "01fe00ff"));
        Assert.False(Screens.Same(new string('0', 336), new string('F', 336)));
        Assert.False(Screens.Same("", "00"));
        Assert.True(Screens.Same(Screens.Print([9, 9]), Screens.Print([9, 9])));
        Assert.False(Screens.Same(Screens.Print([9, 9]), Screens.Print([9, 8])));
    }

    FakeDesktopRunner Desk(out Cinder.Core.Desktop d, out ToolRig r)
    {
        r = new ToolRig();
        var run = new FakeDesktopRunner();
        d = new Cinder.Core.Desktop(r.Memory, r.Platform, run, Path.Join(tmp, "missing.json"), sleep: _ => Task.CompletedTask);
        r.Add(d);
        r.Memory.SetState("desktop_on", "1");
        return run;
    }

    [Fact]
    public void Click_desc_uses_the_picture_model_and_checks_the_screen_changed()
    {
        var run = Desk(out var d, out var r);
        string? asked = null;
        d.Locate = (jpeg, ask) =>
        {
            asked = ask;
            return Task.FromResult("{\"found\":true,\"x\":1280,\"y\":720}");
        };
        var said = d.ClickDesc(owner, "the green Play button").Result;
        Assert.Contains("clicked", said);
        Assert.Contains("1280,720", said);
        Assert.Contains("the green Play button", asked);
        Assert.Contains("did NOT change", said);
        Assert.Contains(run.Calls, c => c[0] == "xdotool" && c.Contains("mousemove"));
    }

    [Fact]
    public async Task Click_desc_prefers_a_single_text_match_and_says_when_nothing_is_seen()
    {
        var run = Desk(out var d, out var r);
        var asked = 0;
        d.Locate = (j, a) =>
        {
            asked++;
            return Task.FromResult("{\"found\":false}");
        };
        Assert.Contains("clicked 'Edit'", await d.ClickDesc(owner, "Edit"));
        Assert.Equal(0, asked);
        var err = await Assert.ThrowsAsync<ValueError>(() => d.ClickDesc(owner, "the dress tile"));
        Assert.Contains("couldn't see", err.PyStr);
        Assert.Equal(1, asked);
        d.Locate = null;
        err = await Assert.ThrowsAsync<ValueError>(() => d.ClickDesc(owner, "the dress tile"));
        Assert.Contains("can't look at pictures", err.PyStr);
    }

    [Fact]
    public void Click_desc_obeys_the_control_pause_and_the_off_switch()
    {
        var run = Desk(out var d, out var r);
        d.Locate = (j, a) => Task.FromResult("{\"found\":true,\"x\":10,\"y\":10}");
        r.Memory.SetState("desktop_on", "0");
        Assert.Contains("off right now", d.ClickDesc(owner, "x").Result);
        Assert.DoesNotContain(run.Calls, c => c[0] == "xdotool" && c.Contains("click"));
    }

    [Fact]
    public void Search_types_into_the_search_box_and_refuses_odd_text()
    {
        var run = Desk(out var d, out var r);
        run.TsvText = string.Join("\n", FakeDesktopRunner.Head, FakeDesktopRunner.Word(1, 1, 100, 20, 60, 20, "Search"), FakeDesktopRunner.Word(2, 1, 100, 300, 60, 20, "Dress"));
        var said = d.SearchBox(owner, "Dress to Impress").Result;
        Assert.Contains("searched 'Dress to Impress'", said);
        var typed = run.Calls.Where(c => c[0] == "xdotool" && c[1] == "type").ToList();
        Assert.Single(typed);
        Assert.Equal("Dress to Impress", typed[0][^1]);
        Assert.Contains(run.Calls, c => c[0] == "xdotool" && c.Contains("Return"));
        Assert.Contains("error", d.SearchBox(owner, "hello; rm -rf /").Result);
        Assert.Contains("error", d.SearchBox(owner, new string('a', 70)).Result);
    }

    [Fact]
    public void Scroll_to_stops_when_the_text_shows_up_and_gives_up_after_eight()
    {
        var run = Desk(out var d, out var r);
        var said = d.ScrollTo(owner, "Save as", "down", true).Result;
        Assert.Contains("found and clicked 'Save as' at 145,310 after 0 scrolls", said);
        said = d.ScrollTo(owner, "nothing like this").Result;
        Assert.Contains("never saw", said);
        Assert.Equal(8, run.Calls.Count(c => c[0] == "xdotool" && c[1] == "click" && c.Contains("5")));
    }

    [Fact]
    public void Notes_save_dedupe_cap_slug_and_refuse_secrets()
    {
        var n = new GameNotes(Path.Join(tmp, "notes"));
        Assert.Equal("dress_to_impress", GameNotes.Slug("Dress To Impress!"));
        Assert.Throws<ValueError>(() => GameNotes.Slug("???"));
        Assert.Contains("saved a note", n.Add("Dress to Impress", "  the theme is at the top  "));
        Assert.Contains("already", n.Add("dress to impress", "The theme is at the top"));
        Assert.Throws<ValueError>(() => n.Add("x", "   "));
        Assert.Throws<ValueError>(() => n.Add("x", "token MTIzNDU2Nzg5MDEyMzQ1Njc4OTA.abcdef.abcdefghijklmnopqrstuvwxyz1"));
        for (var i = 0; i < 60; i++) n.Add("big", "note " + i);
        var saved = n.Saved("big");
        Assert.Equal(GameNotes.MaxNotes, saved.Count);
        Assert.Equal("note 59", saved[^1]);
        n.Add("long", new string('z', 999));
        Assert.Equal(GameNotes.MaxLen, n.Saved("long")[0].Length);
        var read = n.Read("Dress to Impress");
        Assert.Contains("what I learned myself", read);
        Assert.Contains("the theme is at the top", read);
        Assert.Contains("THEME", read);
        Assert.Contains("desktop_search", n.Read("anything", "roblox"));
        Assert.Contains("WASD", n.Read("Minecraft"));
        Assert.Contains("obby", n.Read("Tower of Hell obby"));
        Assert.Contains("tycoon", n.Read("Cafe Tycoon"));
        Assert.Contains("Play or New Game", n.Read("Portal 2", "steam"));
    }

    [Fact]
    public async Task Notes_and_profile_tools_work_and_profiles_are_checked()
    {
        steam.Notes = new GameNotes(Path.Join(tmp, "notes"));
        var dir = Path.Join(tmp, "profiles");
        steam.Fast = new FastKit { Perception = null!, ProfilesDir = dir, Latest = () => null };
        Assert.Contains("saved a note", await steam.WriteNote("Cat Game", "jump with space"));
        Assert.Contains("jump with space", await steam.ReadNotes("Cat Game"));
        Assert.Contains("starter tips", await steam.ReadNotes("zzz"));
        var good = """{"title":"cat game","start_mode":"play","keys":{"go":"d"},"intents":{"run":true},"modes":{"play":[{"when":["run"],"do":[{"do":"hold","key":"go"}]}]}}""";
        Assert.Contains("saved the profile catgame", await steam.WriteProfile("catgame", good));
        Assert.Contains("updated", await steam.WriteProfile("catgame", good));
        Assert.True(File.Exists(Path.Join(dir, "catgame.json.bak")));
        var loaded = GameProfiles.Load(Path.Join(dir, "catgame.json"), Launchers.Chatty);
        Assert.Equal("catgame", loaded.Name);
        Assert.Equal("d", loaded.KeyFor("go"));
        var bad = await Assert.ThrowsAsync<ValueError>(() => steam.WriteProfile("evil", good.Replace("\"d\"", "\"slash\"").Replace("hold", "mash")));
        Assert.Contains("not saved", bad.PyStr);
        await Assert.ThrowsAsync<ValueError>(() => steam.WriteProfile("../x", good));
        await Assert.ThrowsAsync<ValueError>(() => steam.WriteProfile("junk", "{not json"));
        Assert.False(File.Exists(Path.Join(dir, "evil.json")));
    }

    [Fact]
    public void Every_shipped_profile_loads()
    {
        var folder = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "game_profiles"));
        Assert.True(Directory.Exists(folder), folder);
        foreach (var file in Directory.GetFiles(folder, "*.json")) GameProfiles.Load(file, Launchers.Chatty);
        Assert.True(File.Exists(Path.Join(folder, "roblox_obby.json")));
    }

    [Fact]
    public async Task A_session_can_start_from_a_launcher_with_a_game_name_and_loads_notes()
    {
        steam.Notes = new GameNotes(Path.Join(tmp, "notes"));
        steam.Notes.Add("Dress to Impress", "pick the theme first");
        steam.Decide = _ => Task.FromResult("{}");
        steam.AvailableMb = () => 9000;
        steam.StuckAfter = 0;
        steam.MaxSteps = 0;
        runner.WindowsText = "0x01  0 cinder-host Roblox\n";
        var said = await steam.StartSession(owner, 5L, "dress up", "", "Dress to Impress");
        Assert.Contains("Dress to Impress", said);
        Assert.Contains("pick the theme first", said);
        Assert.Equal("Dress to Impress", steam.Session!.Game);
        Assert.True(steam.Session.InLauncher);
        Assert.Equal(0, steam.Session.StuckAfter);
        Steam.Heard("cinder stop playing", false);
        for (var i = 0; i < 400 && !steam.Session.Done; i++) await Task.Delay(10);
        Assert.Equal("someone told me to stop", steam.Session.Reason);
    }

    [Fact]
    public async Task A_session_without_a_game_or_launcher_window_is_refused()
    {
        runner.WindowsText = "0x01  0 cinder-host Firefox\n";
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, "x", "", "Dress to Impress"));
        Assert.Contains("no game is running", err.PyStr);
        err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, "x"));
        Assert.Contains("no game is running", err.PyStr);
    }

    [Fact]
    public async Task Control_on_refuses_to_start_and_session_acts_do_nothing()
    {
        var run = Desk(out var d, out var r);
        SteamGuard.Control = () => true;
        try
        {
            var err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, "x", "", "g"));
            Assert.Equal(RemoteControl.Refusal, err.PyStr);
            Assert.Contains(RemoteControl.Refusal, d.ClickDesc(owner, "x").Result);
            Assert.Contains(RemoteControl.Refusal, d.SearchBox(owner, "x").Result);
        }
        finally
        {
            SteamGuard.Control = null;
        }
    }

    static List<Row> Lines(params (string Text, long X, long Y)[] items) =>
        items.Select(i => new Row { ["text"] = i.Text, ["x"] = i.X, ["y"] = i.Y, ["words"] = new List<Row>() }).ToList();

    [Fact]
    public void Join_flow_declines_chat_and_age_popups_and_never_allows_them()
    {
        var step = RobloxJoin.Decide(Lines(("Allow chat?", 500, 300), ("Allow", 400, 400), ("Not now", 600, 400)));
        Assert.Equal((JoinKind.Decline, 600L), (step.Kind, step.X));
        step = RobloxJoin.Decide(Lines(("Verify your age to use voice chat", 500, 300), ("Verify", 400, 400)));
        Assert.Equal((JoinKind.Decline, -1L), (step.Kind, step.X));
        step = RobloxJoin.Decide(Lines(("Enable microphone", 1, 1), ("Enable", 2, 2), ("No thanks", 70, 80)));
        Assert.Equal("No thanks", step.Text);
    }

    [Fact]
    public void Join_flow_waits_on_loading_clicks_play_and_finishes()
    {
        Assert.Equal(JoinKind.Wait, RobloxJoin.Decide(Lines(("Loading...", 1, 1), ("Play", 5, 5))).Kind);
        var play = RobloxJoin.Decide(Lines(("Dress to Impress", 1, 1), ("Play", 700, 800)));
        Assert.Equal((JoinKind.Play, 700L, 800L), (play.Kind, play.X, play.Y));
        Assert.Equal(JoinKind.Done, RobloxJoin.Decide(Lines(("Playground", 1, 1), ("Shop", 2, 2))).Kind);
    }

    [Fact]
    public async Task Join_drive_runs_the_screens_in_order_and_stops_cleanly()
    {
        var screens = new Queue<List<Row>>([Lines(("Loading", 1, 1)), Lines(("Allow chat", 1, 1), ("Not now", 9, 9)), Lines(("Play", 3, 3)), Lines(("Playing", 1, 1)), Lines(("x", 1, 1))]);
        var acted = new List<JoinStep>();
        var log = await RobloxJoin.Drive(() => Task.FromResult(screens.Count > 0 ? screens.Dequeue() : Lines()), s =>
        {
            acted.Add(s);
            return Task.CompletedTask;
        }, _ => Task.CompletedTask, () => false);
        Assert.Equal([JoinKind.Decline, JoinKind.Play], acted.Select(a => a.Kind));
        Assert.Equal("nothing left to click", log[^1]);
        var stopped = await RobloxJoin.Drive(() => Task.FromResult(Lines(("Loading", 1, 1))), _ => Task.CompletedTask, _ => Task.CompletedTask, () => true);
        Assert.Equal(["stopped"], stopped);
        var forever = await RobloxJoin.Drive(() => Task.FromResult(Lines(("Play", 1, 1))), _ => Task.CompletedTask, _ => Task.CompletedTask, () => false);
        Assert.Contains("keeps showing up", forever[^1]);
    }

    static byte[] Png(Func<int, int, SkiaSharp.SKColor> paint)
    {
        using var bmp = new SkiaSharp.SKBitmap(320, 180);
        for (var y = 0; y < 180; y++)
            for (var x = 0; x < 320; x++) bmp.SetPixel(x, y, paint(x, y));
        using var image = SkiaSharp.SKImage.FromBitmap(bmp);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public void Real_screenshots_get_a_tolerant_print_not_the_hash_fallback()
    {
        var a = Screens.Print(Png((x, y) => new SkiaSharp.SKColor((byte)(x * 255 / 320), (byte)(y * 255 / 180), 90)));
        var b = Screens.Print(Png((x, y) => new SkiaSharp.SKColor((byte)(x * 255 / 320), (byte)(y * 255 / 180), 91)));
        var c = Screens.Print(Png((x, y) => new SkiaSharp.SKColor(250, 20, 20)));
        Assert.DoesNotContain("h", a[..1]);
        Assert.Equal(Screens.Cols * Screens.Rows * 2, a.Length);
        Assert.True(Screens.Same(a, b));
        Assert.False(Screens.Same(a, c));
    }

    [Fact]
    public async Task Stuck_detection_runs_when_the_fast_kit_is_present_and_no_profile_is_used()
    {
        steam.AvailableMb = () => 9000;
        steam.Decide = _ => Task.FromResult("{\"actions\":[]}");
        runner.WindowsText = "0x01  0 cinder-host Roblox\n";
        var clock = SystemClock.Instance;
        var buffer = new FrameBuffer(clock.Monotonic);
        var perception = new Perception(new FrameFeed(buffer, _ => new NoFrames(), clock), new VisionQueue((j, b, ct) => Task.FromResult("a menu"), clock), null, () => Task.FromResult<IReadOnlyList<string>>(["Roblox"]), () => Task.FromResult("Roblox"), clock);
        steam.Fast = new FastKit { Perception = perception, ProfilesDir = Path.Join(tmp, "p"), Latest = () => buffer.Latest() };
        await steam.StartSession(owner, 5L, "x", "", "Some Game");
        for (var i = 0; i < 600 && !steam.Session!.Done; i++) await Task.Delay(10);
        Assert.Equal("stuck on the same screen, giving up", steam.Session!.Reason);
        Assert.True(steam.Session.Stuck > 0);
    }

    sealed class NoFrames : IFrameSource
    {
        public async Task Run(Action<int, int, byte[]> onFrame, CancellationToken ct) => await Task.Delay(Timeout.Infinite, ct);
    }

    [Fact]
    public async Task Search_and_play_stay_out_of_roblox_home_and_running_games()
    {
        var run = Desk(out var d, out var r);
        Launchers.OtherKind = "roblox";
        Steam.OtherNow = "Roblox";
        var err = await Assert.ThrowsAsync<ValueError>(() => d.DoSearchChecked("Dress to Impress"));
        Assert.Contains("roblox_play", err.PyStr);
        Assert.Contains("roblox_play", await d.SearchBox(owner, "Dress to Impress"));
        runner.WindowsText = "0x01  0 cinder-host Roblox\n";
        err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, "x", "", "Dress to Impress"));
        Assert.Contains("roblox_play", err.PyStr);
        Launchers.OtherKind = "";
        Steam.OtherNow = "";
        Steam.NowPlaying = "Portal 2";
        Assert.Contains("not typing", await d.SearchBox(owner, "cats"));
        Assert.DoesNotContain(run.Calls, c => c[0] == "xdotool" && c[1] == "type");
    }
}
