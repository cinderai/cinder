using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

sealed class DeskStage(string mode, params string[] blocked) : IShareStage
{
    public bool Enabled => true;
    public bool OwnerOn => true;
    public bool HerOn => true;
    public bool InVoice => true;
    public int Viewers => 1;
    public string SetLive(bool on) => "";
    public void SetScreen(bool on) { }
    public void SetEnabled(bool on) { }
    public string StreamMode => mode;
    public bool StreamBlocked(string windowLine) => blocked.Any(b => windowLine.Contains(b, StringComparison.OrdinalIgnoreCase));
}

public class WindowLayoutTests
{
    static (Box, bool) R(int x, int y, int w, int h, bool hidden = false) => (new Box(x, y, w, h), hidden);

    [Fact]
    public void Parsers_read_wmctrl_xprop_and_xwininfo()
    {
        var list = WindowLayout.ParseList("0x04200007  0 100  50   800  600  xterm.XTerm  cinder-host cinder@cinder-host: ~  (two)\n0x00000002 -1 0 0 1920 30 xfce4-panel.Xfce4-panel cinder-host xfce4-panel\njunk\n");
        Assert.Equal(2, list.Count);
        Assert.Equal((0x4200007L, 0, new Box(100, 50, 800, 600), "xterm.XTerm", "cinder@cinder-host: ~  (two)"), (list[0].Id, list[0].Desk, list[0].Box, list[0].Class, list[0].Title));
        Assert.Equal("XTerm", list[0].App);
        Assert.True(list[1].Sticky);
        Assert.Equal("0x04200007", list[0].IdText);
        Assert.Equal([0x3L, 0x1L, 0x4200007L], WindowLayout.ParseStacking("_NET_CLIENT_LIST_STACKING(WINDOW): window id # 0x3, 0x1, 0x4200007\n"));
        Assert.Empty(WindowLayout.ParseStacking("_NET_CLIENT_LIST_STACKING:  not found.\n"));
        var state = WindowLayout.ParseState("_NET_WM_STATE(ATOM) = _NET_WM_STATE_MAXIMIZED_VERT, _NET_WM_STATE_MAXIMIZED_HORZ, _NET_WM_STATE_ABOVE\n");
        Assert.Equal(new WinState(false, true, false, true), state);
        Assert.True(WindowLayout.ParseState("_NET_WM_STATE_HIDDEN, _NET_WM_STATE_FULLSCREEN").Hidden);
        Assert.Equal(new Box(0, 30, 1920, 1050), WindowLayout.ParseWorkArea("_NET_WORKAREA(CARDINAL) = 0, 30, 1920, 1050, 0, 30, 1920, 1050\n"));
        Assert.Null(WindowLayout.ParseWorkArea("_NET_WORKAREA:  not found."));
        Assert.Equal(new Box(10, 20, 300, 200), WindowLayout.ParseXwininfo("  Absolute upper-left X:  10\n  Absolute upper-left Y:  20\n  Relative upper-left X:  0\n  Width: 300\n  Height: 200\n"));
        Assert.Null(WindowLayout.ParseXwininfo("nothing"));
    }

    [Fact]
    public void Stacking_puts_the_top_window_first_and_unknown_ones_last()
    {
        var a = new WinInfo(1, 0, new Box(0, 0, 1, 1), "a.A", "h", "a");
        var b = new WinInfo(2, 0, new Box(0, 0, 1, 1), "b.B", "h", "b");
        var c = new WinInfo(3, 0, new Box(0, 0, 1, 1), "c.C", "h", "c");
        Assert.Equal([2L, 1L, 3L], WindowLayout.TopFirst([a, b, c], [3, 1, 2]).Select(w => w.Id));
        Assert.Equal([2L, 1L, 3L], WindowLayout.TopFirst([a, b, c], [1, 2]).Select(w => w.Id));
        Assert.Equal([3L, 2L, 1L], WindowLayout.TopFirst([a, b, c], []).Select(w => w.Id));
    }

    [Fact]
    public void Visible_percent_handles_overlap_hidden_and_offscreen()
    {
        var pct = WindowLayout.VisiblePercent([R(0, 0, 500, 500), R(250, 250, 500, 500), R(50, 50, 100, 100), R(0, 0, 400, 400, hidden: true), R(900, 900, 200, 200)], 1000, 1000);
        Assert.Equal([100, 75, 0, 0, 25], pct);
    }

    [Fact]
    public void A_fullscreen_window_on_top_hides_everything_below()
    {
        var pct = WindowLayout.VisiblePercent([R(0, 0, 1000, 1000), R(10, 10, 300, 300), R(500, 500, 400, 400)], 1000, 1000);
        Assert.Equal([100, 0, 0], pct);
    }

    [Fact]
    public void Two_windows_that_split_a_third_add_up()
    {
        var pct = WindowLayout.VisiblePercent([R(0, 0, 500, 1000), R(500, 0, 500, 1000), R(0, 0, 1000, 1000)], 1000, 1000);
        Assert.Equal([100, 100, 0], pct);
    }

    [Fact]
    public void Covered_by_names_the_biggest_windows_above_and_ignores_slivers()
    {
        var rects = new List<(Box, bool)> { R(0, 0, 60, 100), R(0, 0, 40, 100), R(95, 0, 50, 100), R(0, 0, 100, 100), R(0, 0, 200, 200, hidden: true) };
        Assert.Equal([0, 1], WindowLayout.CoveredBy(rects, 3, 1000, 1000));
        Assert.Empty(WindowLayout.CoveredBy(rects, 4, 1000, 1000));
        Assert.Empty(WindowLayout.CoveredBy(rects, 0, 1000, 1000));
    }

    static WinView V(int id, string app, string title, Box box, WinState state = default, bool focused = false, bool blocked = false, int visible = 100, params int[] under) =>
        new(new WinInfo(id, 0, box, app.ToLowerInvariant() + "." + app, "h", title), state, focused, blocked, visible, under);

    [Fact]
    public void Note_lists_windows_with_state_cover_and_stream_view()
    {
        var views = new List<WinView>
        {
            V(1, "Brave", "YouTube - Brave", new Box(0, 0, 1920, 1080), new WinState(true, false, false, false), focused: true),
            V(2, "XTerm", "cinder@cinder-host: ~", new Box(100, 100, 800, 600), visible: 0, under: 0),
            V(3, "Pinta", "Unsaved Image 1", new Box(0, 0, 1000, 700), new WinState(false, false, true, false), visible: 0),
        };
        var note = WindowLayout.Note(views, 1920, 1080, "live");
        Assert.Contains("1. Brave \"YouTube - Brave\" 1920x1080+0+0, fullscreen, focused, 100% visible", note);
        Assert.Contains("2. XTerm \"cinder@cinder-host: ~\" 800x600+100+100, 0% visible, covered by #1 Brave", note);
        Assert.Contains("3. Pinta \"Unsaved Image 1\", minimized", note);
        Assert.EndsWith("stream viewers can see: #1 Brave", note);
        Assert.True(note.Length <= WindowLayout.NoteCap);
    }

    [Fact]
    public void Note_says_plainly_when_the_stream_is_hidden_and_marks_the_blocked_window()
    {
        var views = new List<WinView> { V(1, "Vesktop", "Discord", new Box(0, 0, 500, 500), blocked: true), V(2, "Brave", "News", new Box(0, 0, 1000, 1000), visible: 75) };
        var note = WindowLayout.Note(views, 1920, 1080, "hidden");
        Assert.Contains("[blocked: hides your stream]", note);
        Assert.Contains("your stream is hidden right now because a blocked window is open (#1 Vesktop)", note);
        Assert.DoesNotContain("viewers can see", note);
        Assert.DoesNotContain("Discord", note);
        Assert.Contains("1. Vesktop 500x500+0+0, 100% visible [blocked", note);
        Assert.Contains("it stays hidden until that window is closed", note);
        Assert.DoesNotContain("viewers", WindowLayout.Note(views, 1920, 1080, "off"));
    }

    [Fact]
    public void Note_stays_short_with_many_windows()
    {
        var views = Enumerable.Range(1, 12).Select(i => V(i, "App" + i, "A fairly long window title number " + i, new Box(i * 10, i * 10, 800, 600), visible: 100 - i)).ToList();
        var note = WindowLayout.Note(views, 1920, 1080, "live");
        Assert.True(note.Length <= WindowLayout.NoteCap, note.Length + "\n" + note);
        Assert.Contains("more windows", note);
        Assert.Equal("", WindowLayout.Note([], 1920, 1080, "live"));
    }
}

public partial class DesktopTests
{
    static string Window(ToolRig r, object args) => Do(r, "desktop_window", args);

    [Fact]
    public void Window_actions_send_the_right_wmctrl_and_xdotool_commands()
    {
        var cases = new (object Args, string Say, string Program, string[] Command)[]
        {
            (new { action = "fullscreen", window = "terminal" }, "made Terminal - cinder@cinder-host fullscreen", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "add,fullscreen"]),
            (new { action = "unfullscreen", window = "terminal" }, "took Terminal - cinder@cinder-host out of fullscreen", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,fullscreen"]),
            (new { action = "maximize", window = "terminal" }, "maximized Terminal - cinder@cinder-host", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "add,maximized_vert,maximized_horz"]),
            (new { action = "unmaximize", window = "terminal" }, "unmaximized Terminal - cinder@cinder-host", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,maximized_vert,maximized_horz"]),
            (new { action = "minimize", window = "terminal" }, "minimized Terminal - cinder@cinder-host", "xdotool", ["xdotool", "windowminimize", "0x00000003"]),
            (new { action = "restore", window = "terminal" }, "restored Terminal - cinder@cinder-host", "wmctrl", ["wmctrl", "-i", "-a", "0x00000003"]),
            (new { action = "raise", window = "terminal" }, "raised Terminal - cinder@cinder-host to the top", "xdotool", ["xdotool", "windowraise", "0x00000003"]),
            (new { action = "lower", window = "terminal" }, "pushed Terminal - cinder@cinder-host to the bottom", "xdotool", ["xdotool", "windowlower", "0x00000003"]),
            (new { action = "always_on_top", window = "terminal" }, "Terminal - cinder@cinder-host stays on top now", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "add,above"]),
            (new { action = "always_on_top", window = "terminal", on = false }, "Terminal - cinder@cinder-host no longer stays on top", "wmctrl", ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,above"]),
            (new { action = "move", window = "terminal", x = 40, y = 60 }, "moved Terminal - cinder@cinder-host to 40,60", "xdotool", ["xdotool", "windowmove", "0x00000003", "40", "60"]),
            (new { action = "resize", window = "terminal", width = 640, height = 480 }, "resized Terminal - cinder@cinder-host to 640x480", "xdotool", ["xdotool", "windowsize", "0x00000003", "640", "480"]),
        };
        foreach (var (args, say, program, command) in cases)
        {
            var (r, _, runner) = Make();
            Assert.Equal(say, Window(r, args));
            Assert.Equal([command.ToList()], runner.Did(program));
        }
    }

    [Fact]
    public void Tiling_and_centering_use_the_work_area_and_undo_maximized_first()
    {
        var (r, _, runner) = Make();
        runner.Hook = a => a[0] == "xprop" && a[1] == "-root" && a[2] == "_NET_WORKAREA" ? "_NET_WORKAREA(CARDINAL) = 0, 30, 1920, 1050, 0, 30, 1920, 1050" : null;
        runner.States[3] = "_NET_WM_STATE_MAXIMIZED_VERT, _NET_WM_STATE_MAXIMIZED_HORZ";
        Assert.Equal("put Terminal - cinder@cinder-host on the left half", Window(r, new { action = "tile_left", window = "terminal" }));
        Assert.Equal("put Terminal - cinder@cinder-host on the right half", Window(r, new { action = "tile_right", window = "terminal" }));
        Assert.Equal("centered Terminal - cinder@cinder-host", Window(r, new { action = "center", window = "terminal" }));
        Assert.Equal([
            ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,maximized_vert,maximized_horz"],
            ["wmctrl", "-i", "-r", "0x00000003", "-e", "0,0,30,960,1050"],
            ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,maximized_vert,maximized_horz"],
            ["wmctrl", "-i", "-r", "0x00000003", "-e", "0,960,30,960,1050"],
            ["wmctrl", "-i", "-r", "0x00000003", "-b", "remove,maximized_vert,maximized_horz"],
            ["wmctrl", "-i", "-r", "0x00000003", "-e", "0,560,255,800,600"],
        ], runner.Did("wmctrl"));
    }

    [Fact]
    public void Window_defaults_to_the_focused_one_and_numbers_follow_the_last_list()
    {
        var (r, _, runner) = Make();
        Assert.Equal("minimized Firefox", Window(r, new { action = "minimize" }));
        Assert.Equal([["xdotool", "windowminimize", "0x00000001"]], runner.Did("xdotool"));
        Do(r, "desktop_windows", new { });
        runner.Stacking = "_NET_CLIENT_LIST_STACKING(WINDOW): window id # 0x1, 0x3\n";
        Assert.Equal("raised Terminal - cinder@cinder-host to the top", Window(r, new { action = "raise", window = 2 }));
        Assert.Equal(["xdotool", "windowraise", "0x00000003"], runner.Did("xdotool")[^1]);
        Assert.Contains("no window number 9", Window(r, new { action = "raise", window = "9" }));
    }

    [Fact]
    public void Raising_a_minimized_window_activates_it_instead()
    {
        var (r, _, runner) = Make();
        runner.States[3] = "_NET_WM_STATE_HIDDEN";
        Window(r, new { action = "raise", window = "terminal" });
        Assert.Equal([["wmctrl", "-i", "-a", "0x00000003"]], runner.Did("wmctrl"));
        Assert.Empty(runner.Did("xdotool"));
    }

    [Fact]
    public void Window_is_honest_about_bad_input_and_protected_windows()
    {
        var (r, d, runner) = Make();
        Assert.Contains("no window matching 'steam'", Window(r, new { action = "raise", window = "steam" }));
        Assert.Contains("part of the desktop", Window(r, new { action = "minimize", window = "xfce4-panel" }));
        Assert.Contains("action is one of", Window(r, new { action = "explode" }));
        Assert.Contains("move needs x and y", Window(r, new { action = "move", window = "terminal" }));
        Assert.Contains("resize needs width and height", Window(r, new { action = "resize", window = "terminal", width = 300 }));
        Assert.Contains("off the screen", Window(r, new { action = "move", window = "terminal", x = 5000, y = 10 }));
        Assert.Contains("size has to be between", Window(r, new { action = "resize", window = "terminal", width = 20, height = 20 }));
        Assert.Empty(runner.Did("wmctrl"));
        Assert.Empty(runner.Did("xdotool"));
        Assert.Contains(d.Recent(), x => x.Str("tool") == "desktop_window" && x.Str("outcome") == "refused");
    }

    [Fact]
    public void Blocked_windows_can_only_be_hidden()
    {
        var (r, d, runner) = Make();
        d.Stage = new DeskStage("hidden", "terminal");
        Assert.Contains("hidden from my stream", Window(r, new { action = "fullscreen", window = "terminal" }));
        Assert.Contains("hidden from my stream", Window(r, new { action = "raise", window = "terminal" }));
        Assert.Equal("minimized Terminal - cinder@cinder-host", Window(r, new { action = "minimize", window = "terminal" }));
        Assert.Equal("pushed Terminal - cinder@cinder-host to the bottom", Window(r, new { action = "lower", window = "terminal" }));
        Assert.Equal([["xdotool", "windowminimize", "0x00000003"], ["xdotool", "windowlower", "0x00000003"]], runner.Did("xdotool"));
        Assert.Empty(runner.Did("wmctrl"));
    }

    [Fact]
    public async Task Layout_note_reports_hidden_stream_and_stays_off_when_the_computer_is_off()
    {
        var (r, d, _) = Make();
        d.Stage = new DeskStage("hidden", "terminal");
        var note = await d.LayoutNote();
        Assert.Contains("1. firefox \"Firefox\" 1920x1080+0+0, focused, 100% visible", note);
        Assert.Contains("2. XTerm", note);
        Assert.Contains("[blocked: hides your stream]", note);
        Assert.Contains("your stream is hidden right now because a blocked window is open (#2 XTerm)", note);
        Assert.DoesNotContain("panel", note);
        Cinder.Core.Desktop.DesktopCommand(r.Memory, true, "off");
        Assert.Equal("", await d.LayoutNote());
    }

    [Fact]
    public async Task Layout_note_survives_missing_tools()
    {
        var (_, d, runner) = Make();
        runner.Hook = a => throw new DesktopError(a[0] + " isn't installed");
        Assert.Equal("", await d.LayoutNote());
    }

    [Fact]
    public async Task Layout_note_notices_pinta()
    {
        var (_, d, runner) = Make();
        Assert.False(d.PaintSeen);
        await d.LayoutNote();
        Assert.False(d.PaintSeen);
        runner.GeometryText += "0x00000010  0 0 0 1000 700 pinta.Pinta  cinder-host Unsaved Image 1 - Pinta\n";
        Assert.Contains("Pinta", await d.LayoutNote());
        Assert.True(d.PaintSeen);
    }

    [Fact]
    public void Window_and_paint_keywords_bring_the_tools()
    {
        var r = new ToolRig(bare: true);
        foreach (var text in new[] { "tile your windows left and right", "minimize the terminal", "put terminal on top", "what can people see on stream", "make brave fullscreen" })
            Assert.Subset(r.Names(text), Tools.Desktop);
        foreach (var text in new[] { "draw a heart in paint", "open pinta", "do a quick sketch", "can you doodle something" })
            Assert.Subset(r.Names(text), Tools.Paint.Append("desktop_look").ToHashSet());
        Assert.Empty(Tools.Paint.Intersect(r.Names("lol nice what's for dinner")));
        Assert.Empty(Tools.Paint.Intersect(r.Names("open the browser")));
        Assert.Empty(Tools.Desktop.Intersect(r.Names("how was your day")));
        Assert.Subset(Tools.Offered("hi", false, paintOpen: true).Select(t => (string)t!["function"]!["name"]!).ToHashSet(), Tools.Paint);
    }
}

[Collection("core")]
public class DesktopNoteCoreTests
{
    static (CinderCore Core, FakeLLM Llm, CoreRig Rig, FakeDesktopRunner Runner) Build()
    {
        var r = new CoreRig();
        var llm = new FakeLLM([Llm.Say("ok")]);
        var runner = new FakeDesktopRunner();
        var desk = new Cinder.Core.Desktop(r.Memory, r.Platform, runner, Path.Join(Path.GetTempPath(), "cinder-none.json"), sleep: _ => Task.CompletedTask);
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99, desktop: desk);
        var core = new CinderCore(CoreRig.Config(), r.Memory, new Agent(llm, tools, "persona", r.Platform), new Decider(new FakeLLM([]), r.Platform, cooldown: 30), r.Surface, r.Platform);
        return (core, llm, r, runner);
    }

    static Incoming Said(string text) => new(1L << 60, 10, 1, 7, "mia", text, true, false, false, false, false, false);

    [Fact]
    public void Desktop_turns_get_the_layout_note_and_other_turns_do_not()
    {
        var (core, llm, r, runner) = Build();
        r.Run(core, Said("cinder minimize the terminal"));
        Assert.Contains("your desktop 1920x1080, windows top to bottom", CoreRig.System(llm));
        Assert.Contains("1. firefox", CoreRig.System(llm));
        var (core2, llm2, r2, runner2) = Build();
        r2.Run(core2, Said("cinder how was your day"));
        Assert.DoesNotContain("windows top to bottom", CoreRig.System(llm2));
        Assert.DoesNotContain(runner2.Calls, c => c[0] == "wmctrl");
        _ = runner;
    }

    [Fact]
    public void The_note_stays_out_when_her_computer_is_off()
    {
        var (core, llm, r, runner) = Build();
        Cinder.Core.Desktop.DesktopCommand(r.Memory, true, "off");
        r.Run(core, Said("cinder minimize the terminal"));
        Assert.DoesNotContain("windows top to bottom", CoreRig.System(llm));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Paint_words_show_the_note_and_the_paint_tools()
    {
        var (core, llm, r, _) = Build();
        r.Run(core, Said("cinder draw a heart"));
        Assert.Contains("windows top to bottom", CoreRig.System(llm));
        var names = llm.Calls[0].Tools!.Select(t => (string)t["function"]!["name"]!).ToList();
        Assert.Contains("paint_open", names);
        Assert.Contains("paint_do", names);
    }
}
