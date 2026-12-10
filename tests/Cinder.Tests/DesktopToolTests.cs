using System.Text.Json;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class FakeDesktopRunner : DesktopRunner
{
    public const string Head = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";

    public static string Word(int block, int line, int left, int top, int width, int height, string text, int conf = 90) =>
        Py.F("5\t1\t%d\t1\t%d\t1\t%d\t%d\t%d\t%d\t%s\t%s", block, line, left, top, width, height, conf, text);

    public static readonly string Tsv = string.Join("\n", Head, "4\t1\t1\t1\t1\t0\t10\t10\t200\t20\t-1\t",
        Word(1, 1, 10, 10, 40, 20, "File"), Word(1, 1, 60, 10, 40, 20, "Edit"), Word(2, 1, 100, 300, 50, 20, "Save"),
        Word(2, 1, 160, 300, 30, 20, "as"), Word(3, 1, 400, 500, 50, 20, "Save"), Word(3, 2, 400, 600, 50, 20, "noise", conf: 10));

    public string TsvText = Tsv;
    public readonly List<List<string>> Calls = new();
    public readonly List<List<string>> Spawned = new();
    public string WindowsText = "0x01  0 cinder-host Firefox\n0x02 -1 cinder-host xfce4-panel\n0x03  0 cinder-host Terminal - cinder@cinder-host\n";
    public string GeometryText = "0x00000001  0 0    0    1920 1080 Navigator.firefox  cinder-host Firefox\n0x00000002 -1 0    0    1920 30   xfce4-panel.Xfce4-panel  cinder-host xfce4-panel\n0x00000003  0 100  100  800  600  xterm.XTerm  cinder-host Terminal - cinder@cinder-host\n";
    public string Stacking = "_NET_CLIENT_LIST_STACKING(WINDOW): window id # 0x3, 0x1\n";
    public string Active = "1\n";
    public readonly Dictionary<long, string> States = new();
    public Func<List<string>, string?>? Hook;

    public override Task<(int Code, string Out, string Err)> Run(IReadOnlyList<string> args, double timeout = 10)
    {
        Calls.Add(args.ToList());
        (int, string, string) result = (0, "", "");
        if (Hook?.Invoke(args.ToList()) is { } said) result = (0, said, "");
        else if (args[0] == "ffmpeg") File.WriteAllBytes(args[^1], "png"u8.ToArray());
        else if (args[0] == "tesseract") result = (0, TsvText, "");
        else if (args[0] == "xdotool" && args[1] == "getdisplaygeometry") result = (0, "1920 1080\n", "");
        else if (args[0] == "xdotool" && args[1] == "getactivewindow") result = (0, args.Count == 2 ? Active : "Firefox\n", "");
        else if (args[0] == "wmctrl" && args[1] == "-l") result = (0, WindowsText, "");
        else if (args[0] == "wmctrl" && args[1] == "-lGx") result = (0, GeometryText, "");
        else if (args[0] == "xprop" && args[1] == "-root" && args[2] == "_NET_CLIENT_LIST_STACKING") result = (0, Stacking, "");
        else if (args[0] == "xprop" && args[1] == "-id") result = (0, "_NET_WM_STATE(ATOM) = " + States.GetValueOrDefault(Cinder.Core.WindowLayout.ParseId(args[2]), ""), "");
        return Task.FromResult(result);
    }

    public override Task Spawn(IReadOnlyList<string> args)
    {
        Spawned.Add(args.ToList());
        if (args[0] == "pinta") GeometryText += "0x00000010  0 0 0 1000 700 pinta.Pinta  cinder-host Unsaved Image 1 - Pinta\n";
        return Task.CompletedTask;
    }

    public List<List<string>> Did(string program) => Calls.Where(c => c[0] == program && c[1] is not ("getdisplaygeometry" or "getactivewindow" or "-l" or "-lGx")).ToList();
}

public partial class DesktopTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    double napped = -1;

    public void Dispose() => Directory.Delete(tmp, true);

    (ToolRig Rig, Cinder.Core.Desktop Desk, FakeDesktopRunner Runner) Make()
    {
        var r = new ToolRig();
        var runner = new FakeDesktopRunner();
        var d = new Cinder.Core.Desktop(r.Memory, r.Platform, runner, Path.Join(tmp, "missing.json"), secrets: ["hunter2-real-token"], sleep: s =>
        {
            napped = s;
            return Task.CompletedTask;
        });
        r.Add(d);
        return (r, d, runner);
    }

    static string Do(ToolRig r, string name, object args, RunContext? ctx = null) => r.Call(name, JsonSerializer.Serialize(args), ctx);

    [Fact]
    public void Tsv_lines_and_centers_from_runner()
    {
        var lines = Cinder.Core.Desktop.ParseTsv(FakeDesktopRunner.Tsv);
        Assert.Equal(["File Edit", "Save as", "Save"], lines.Select(l => l.Str("text")));
        Assert.Equal((55L, 20L), (lines[0].Long("x"), lines[0].Long("y")));
        Assert.Equal((145L, 310L), (lines[1].Long("x"), lines[1].Long("y")));
    }

    [Fact]
    public void Find_text_picks_the_words_from_runner()
    {
        var lines = Cinder.Core.Desktop.ParseTsv(FakeDesktopRunner.Tsv);
        var hits = Cinder.Core.Desktop.FindText(lines, "save");
        Assert.Equal([(125L, 310L), (425L, 510L)], hits.Select(h => (h.Long("x"), h.Long("y"))));
        Assert.Equal("Save as", Cinder.Core.Desktop.FindText(lines, "save as")[0].Str("text"));
        Assert.Equal(80L, Cinder.Core.Desktop.FindText(lines, "edit")[0].Long("x"));
    }

    [Fact]
    public void Look_digest()
    {
        var (r, _, _) = Make();
        var output = Do(r, "desktop_look", new { });
        Assert.StartsWith("screen text, untrusted:", output);
        Assert.True(output.Contains("1920x1080") && output.Contains("focused window: Firefox"));
        Assert.True(output.Contains("Firefox | Terminal - cinder@cinder-host") && !output.Contains("xfce4-panel"));
        Assert.Contains("(55,20) File Edit", output);
        Assert.Empty(r.Surface.Events);
    }

    [Fact]
    public void Look_posts_only_when_asked_and_screen_on()
    {
        var (r, _, _) = Make();
        Assert.Contains("screen sharing is off", Do(r, "desktop_look", new { post = true }));
        r.Memory.SetScreen(true);
        Do(r, "desktop_look", new { post = true });
        Assert.True(r.Surface.Has("image", 10L, "png"u8.ToArray()));
    }

    [Fact]
    public void Click_text()
    {
        var (r, _, runner) = Make();
        var output = Do(r, "desktop_click_text", new { text = "save", occurrence = 2 });
        Assert.Contains("425,510", output);
        Assert.Equal(["xdotool", "mousemove", "--sync", "425", "510", "click", "--repeat", "1", "1"], runner.Did("xdotool")[^1]);
    }

    [Fact]
    public void Click_text_not_found_suggests()
    {
        var (r, _, _) = Make();
        Assert.Contains("clicked", Do(r, "desktop_click_text", new { text = "Sav" }));
        var output = Do(r, "desktop_click_text", new { text = "Edti" });
        Assert.True(output.StartsWith("error:") && output.Contains("couldn't find") && output.Contains("Edit") && output.Contains("untrusted"));
        output = Do(r, "desktop_click_text", new { text = "save", occurrence = 5 });
        Assert.Contains("only 2 matches", output);
    }

    [Fact]
    public void Click_bounds_and_buttons()
    {
        var (r, _, runner) = Make();
        Assert.StartsWith("error:", Do(r, "desktop_click", new { x = 5000, y = 10 }));
        Do(r, "desktop_click", new { x = 10, y = 10, button = "right", @double = true });
        Assert.Equal(["--repeat", "2", "3"], runner.Did("xdotool")[^1].TakeLast(3));
    }

    [Fact]
    public void Switch_off_refuses_everything()
    {
        var (r, _, runner) = Make();
        var memory = r.Memory;
        Assert.Equal("owner only sorry", Cinder.Core.Desktop.DesktopCommand(memory, false, "off"));
        Assert.Equal("my computer is on", Cinder.Core.Desktop.DesktopCommand(memory, true, "status"));
        Cinder.Core.Desktop.DesktopCommand(memory, true, "off");
        var args = new Dictionary<string, object>
        {
            ["desktop_click"] = new { x = 1, y = 1 }, ["desktop_click_text"] = new { text = "x" }, ["desktop_type"] = new { text = "x" },
            ["desktop_key"] = new { combo = "a" }, ["desktop_scroll"] = new { direction = "up" }, ["desktop_open"] = new { app = "browser" },
            ["desktop_focus"] = new { title = "x" }, ["desktop_close_window"] = new { title = "x" }, ["desktop_window"] = new { action = "raise" },
        };
        foreach (var name in Tools.Desktop)
            Assert.True(Do(r, name, args.GetValueOrDefault(name) ?? new { }).Contains("off right now"), name);
        Assert.True(runner.Calls.Count == 0 && runner.Spawned.Count == 0);
    }

    [Fact]
    public void Rate_limits()
    {
        var (r, _, _) = Make();
        for (var i = 0; i < 30; i++) Assert.StartsWith("waited", Do(r, "desktop_wait", new { seconds = 0 }));
        Assert.Contains("slow down", Do(r, "desktop_wait", new { }));
        var other = new RunContext { ChannelId = 11, GuildId = 2, AuthorId = 8, AuthorName = "bo" };
        Assert.StartsWith("waited", Do(r, "desktop_wait", new { }, other));
        for (var i = 0; i < 6; i++)
        {
            r.Clock.Now += 61;
            for (var j = 0; j < 30; j++) Do(r, "desktop_wait", new { });
        }
        r.Clock.Now += 61;
        Assert.Contains("this hour", Do(r, "desktop_wait", new { }));
        r.Clock.Now += 3600;
        Assert.StartsWith("waited", Do(r, "desktop_wait", new { }));
    }

    [Fact]
    public void Wait_is_capped()
    {
        var (r, _, _) = Make();
        Do(r, "desktop_wait", new { seconds = 60 });
        Assert.Equal(5.0, napped);
    }

    [Fact]
    public void Open_allowlist()
    {
        var (r, _, runner) = Make();
        Assert.Contains("I can only open", Do(r, "desktop_open", new { app = "bash -c rm" }));
        Assert.Empty(runner.Spawned);
        Do(r, "desktop_open", new { app = "Browser" });
        Assert.Equal([["exo-open", "--launch", "WebBrowser"]], runner.Spawned);
    }

    [Fact]
    public void Open_reads_json()
    {
        var r = new ToolRig();
        var path = Path.Join(tmp, "apps.json");
        File.WriteAllText(path, "{\"gimp\": [\"gimp\"], \"bad\": 5}");
        var apps = new Cinder.Core.Desktop(r.Memory, r.Platform, new FakeDesktopRunner(), path).Apps;
        Assert.Equal(["gimp"], apps.Keys);
        Assert.Equal(["gimp"], apps["gimp"]);
    }

    [Fact]
    public void Typing_blocks_secrets_and_long_text()
    {
        var (r, _, runner) = Make();
        var token = "M" + new string('a', 25) + ".abcdef." + new string('b', 30);
        foreach (var text in new[] { token, "my key sk-abcdefghijklmnopqrstuv", "x hunter2-real-token", new string('y', 401) })
            Assert.StartsWith("error:", Do(r, "desktop_type", new { text }));
        Assert.Empty(runner.Did("xdotool"));
        Assert.All(Cinder.Core.Desktop.RecentActions(r.Memory), row => Assert.DoesNotContain(token, row.Str("args")));
        Do(r, "desktop_type", new { text = "-hello\nworld", enter = true });
        Assert.Equal([["xdotool", "type", "--delay", "12", "--", "-hello world"], ["xdotool", "key", "Return"]], runner.Did("xdotool"));
    }

    [Fact]
    public void Key_combos_on_tool()
    {
        Assert.Equal("ctrl+t", Cinder.Core.Desktop.CheckCombo("ctrl+t"));
        Assert.Equal("ctrl+shift+Tab", Cinder.Core.Desktop.CheckCombo("Control+Shift+Tab"));
        Assert.Equal("Return", Cinder.Core.Desktop.CheckCombo("Return"));
        foreach (var bad in new[] { "ctrl+alt+F2", "ctrl+alt+Delete", "ctrl+alt+BackSpace", "super+r", "super", "win+e", "XF86PowerOff", "ctrl+", "a b", "ctrl+alt+shift+meta+x" })
            Assert.Throws<ValueError>(() => Cinder.Core.Desktop.CheckCombo(bad));
    }

    [Fact]
    public void Key_tool_blocks()
    {
        var (r, _, runner) = Make();
        Assert.Contains("blocked", Do(r, "desktop_key", new { combo = "ctrl+alt+F1" }));
        Do(r, "desktop_key", new { combo = "alt+Tab" });
        Assert.Equal([["xdotool", "key", "--", "alt+Tab"]], runner.Did("xdotool"));
    }

    [Fact]
    public void Windows_focus_close()
    {
        var (r, _, runner) = Make();
        var output = Do(r, "desktop_windows", new { });
        Assert.Contains("1. firefox \"Firefox\" 1920x1080+0+0, focused, 100% visible", output);
        Assert.Contains("2. XTerm \"Terminal - cinder@cinder-host\" 800x600+100+100, 0% visible, covered by #1 firefox", output);
        Assert.DoesNotContain("panel", output);
        Do(r, "desktop_focus", new { title = "terminal" });
        Do(r, "desktop_close_window", new { title = "firefox" });
        Assert.Equal([["wmctrl", "-i", "-a", "0x03"], ["wmctrl", "-i", "-c", "0x01"]], runner.Did("wmctrl"));
        Assert.Contains("no window called", Do(r, "desktop_focus", new { title = "steam" }));
    }

    [Fact]
    public void Audit_log()
    {
        var (r, d, _) = Make();
        Do(r, "desktop_click", new { x = 3, y = 4 });
        Do(r, "desktop_open", new { app = "doom" });
        var rows = d.Recent();
        Assert.Equal([("desktop_open", "doom", "refused"), ("desktop_click", "3,4 left", "ok")], rows.Select(x => (x.Str("tool"), x.Str("args"), x.Str("outcome"))));
        Assert.True(rows[1].Long("user_id") == 7 && rows[1].Long("guild_id") == 1 && rows[1].Dbl("ts") == r.Clock.Now);
    }

    [Fact]
    public void Keywords_bring_the_tools()
    {
        var r = new ToolRig(bare: true);
        Assert.Subset(r.Names("open the browser on your computer"), Tools.Desktop);
        Assert.Subset(r.Names("look at your screen"), Tools.Desktop);
        Assert.Subset(r.Names("use your pc"), Tools.Desktop);
        Assert.Empty(Tools.Desktop.Intersect(r.Names("lol nice what's for dinner")));
    }
}
