using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class DeskAskTests
{
    static BrowserWish? B(string text) => DeskAsk.Browser(CinderCore.Asked(text));

    static WindowWish? W(string text) => DeskAsk.Window(CinderCore.Asked(text));

    [Fact]
    public void Browser_asks_that_only_open_it()
    {
        foreach (var text in new[] { "open brave", "cinder open the browser", "hey can you open chrome pls", "launch firefox", "open your browser", "pull up the web", "open brave browser" })
        {
            var wish = B(text);
            Assert.True(wish != null, text);
            Assert.Null(wish!.Url);
        }
    }

    [Fact]
    public void Browser_asks_with_a_site_or_a_search_carry_the_address()
    {
        Assert.Equal("https://youtube.com", B("go to youtube.com")!.Url);
        Assert.Equal("https://www.youtube.com", B("cinder go to youtube")!.Url);
        Assert.Equal("https://www.reddit.com", B("go to reddit")!.Url);
        Assert.Equal("https://www.reddit.com", B("open brave and go to reddit")!.Url);
        Assert.Equal("https://goome.wtf", B("open brave to goome.wtf")!.Url);
        Assert.Equal("https://example.com/a?b=1", B("visit https://example.com/a?b=1")!.Url);
        var search = B("cinder open brave and search for how tall mount everest is")!;
        Assert.Equal("how tall mount everest is", search.Query);
        Assert.Equal("https://search.brave.com/search?q=how%20tall%20mount%20everest%20is", search.Url);
        Assert.Equal("cats & dogs", B("search for cats & dogs? in the browser")!.Query);
        Assert.Equal("https://search.brave.com/search?q=cats%20%26%20dogs", B("search for cats & dogs? in the browser")!.Url);
        Assert.Equal("funny cats", B("search for funny cats on google please")!.Query);
        Assert.Equal("funny cats", B("search in brave for funny cats")!.Query);
        Assert.Equal("funny cats", B("search google for funny cats")!.Query);
        Assert.Equal("funny cats", B("open brave and google funny cats")!.Query);
    }

    [Fact]
    public void Browser_asks_that_are_jokes_negations_or_past_tense_do_nothing()
    {
        foreach (var text in new[] { "did you open brave", "don't open it", "open your butt", "I opened brave yesterday", "do not open brave", "why did you open the browser", "google how tall is everest", "go to bed", "go to the store", "i went to youtube.com", "search for socks", "tell me about brave", "go to localhost" })
            Assert.True(B(text) == null, text);
    }

    [Fact]
    public void Unsafe_addresses_are_refused_not_opened()
    {
        foreach (var text in new[] { "go to http://localhost/admin", "go to http://192.168.10.1", "go to http://10.0.0.5/x", "go to file:///etc/passwd", "go to javascript:alert(1)", "go to https://user:pw@example.com", "go to http://example.com:8080", "go to http://foo.local" })
        {
            var wish = B(text);
            Assert.True(wish is { Refused: true }, text);
        }
        Assert.True(DeskAsk.Safe("https://example.com/x?y=1"));
        Assert.False(DeskAsk.Safe("ftp://example.com"));
        Assert.False(DeskAsk.Safe("https://[::1]/"));
    }

    [Fact]
    public void Search_urls_stay_short_enough_to_type()
    {
        var url = DeskAsk.SearchUrl(new string('é', 300));
        Assert.True(url.Length <= 400, url.Length.ToString());
        Assert.StartsWith("https://search.brave.com/search?q=%C3%A9", url);
    }

    [Fact]
    public void Window_asks_map_to_actions_and_names()
    {
        var cases = new (string Text, string Action, string? Window)[]
        {
            ("put your browser on the left half of the screen", "tile_left", "Brave"),
            ("cinder move this window to the right half", "tile_right", null),
            ("snap brave left", "tile_left", "Brave"),
            ("tile it right", "tile_right", null),
            ("tile left", "tile_left", null),
            ("put pinta on the right side", "tile_right", "Pinta"),
            ("move the terminal to the left half please", "tile_left", "xterm"),
            ("maximize the browser", "maximize", "Brave"),
            ("minimize steam", "minimize", "Steam"),
            ("maximise it", "maximize", null),
            ("fullscreen discord", "fullscreen", "Discord"),
            ("make minecraft fullscreen", "fullscreen", "Minecraft"),
            ("make it full screen", "fullscreen", null),
            ("bring the file manager to the front", "raise", "Thunar"),
            ("bring roblox to the top", "raise", "Sober"),
            ("send your editor to the back", "lower", "Mousepad"),
            ("center the drawing window", "center", "Pinta"),
            ("make your browser always on top", "always_on_top", "Brave"),
            ("keep brave on top", "always_on_top", "Brave"),
            ("restore the web window", "restore", "Brave"),
            ("put vesktop on the left half of the screen", "tile_left", "vesktop"),
            ("minimize the vesktop window", "minimize", "vesktop"),
            ("unmaximize this", "unmaximize", null),
        };
        foreach (var (text, action, window) in cases)
        {
            var wish = W(text);
            Assert.True(wish != null, text);
            Assert.Equal((action, window), (wish!.Action, wish.Window));
        }
    }

    [Fact]
    public void Window_asks_that_are_not_requests_do_nothing()
    {
        foreach (var text in new[] { "did you minimize brave", "don't maximize it", "i maximized brave yesterday", "lower your voice", "raise your hand", "center your thoughts", "minimize the damage", "move the cat to the left", "raise it", "put it on the left lane", "i like the left half", "close brave", "how do i tile windows" })
            Assert.True(W(text) == null, text);
    }
}

[Collection("core")]
public class DeskAskCoreTests
{
    static (CinderCore Core, CoreRig Rig, FakeDesktopRunner Runner, List<string> Order) Build(bool on = true)
    {
        var rig = new CoreRig();
        var runner = new FakeDesktopRunner { WindowsText = "0x01  0 cinder-host Firefox\n0x05  0 cinder-host New Tab - Brave\n" };
        var desk = new Cinder.Core.Desktop(rig.Memory, rig.Platform, runner, Path.Join(Path.GetTempPath(), "cinder-none.json"), sleep: _ => Task.CompletedTask);
        var tools = new Tools(rig.Surface, rig.Memory, rig.Platform, selfId: 99, desktop: desk);
        var order = new List<string>();
        tools.Around = (name, args, ctx, run) =>
        {
            order.Add(name + " " + (args is JsonObject o ? string.Join(",", o.Select(kv => kv.Value!.ToJsonString())) : ""));
            return run();
        };
        rig.Memory.SetState("desktop_on", on ? "1" : "0");
        var (core, _, _) = rig.Build([], tools: tools);
        return (core, rig, runner, order);
    }

    static RunContext Ctx(string text) => new() { ChannelId = 10, GuildId = 1, AuthorId = 7, AuthorName = "mia", TriggerText = text };

    [Fact]
    public void Browser_request_runs_open_focus_address_bar_type_and_enter_in_order()
    {
        var (core, rig, runner, order) = Build();
        var ctx = Ctx("cinder open brave and search for how tall mount everest is");
        var note = rig.V.Run(() => core.BrowserRequest(CoreRig.Msg(ctx.TriggerText, mentioned: true), ctx, "base"));
        Assert.Equal(["desktop_open \"browser\"", "desktop_focus \"Brave\"", "desktop_wait 1", "desktop_key \"ctrl\\u002Bl\"", "desktop_wait 1", "desktop_type \"https://search.brave.com/search?q=how%20tall%20mount%20everest%20is\"", "desktop_key \"Return\""], order);
        Assert.Equal([["exo-open", "--launch", "WebBrowser"]], runner.Spawned);
        Assert.StartsWith("base\n\n", note);
        Assert.Contains("You already opened the browser and loaded a search for 'how tall mount everest is'", note);
        Assert.Contains("page_snapshot", note);
        Assert.Contains("desktop_look", note);
        Assert.Null(Aware.Undone("ok opening it now", ctx.Outcomes, ctx.TriggerText));
    }

    [Fact]
    public void Open_only_skips_the_address_bar()
    {
        var (core, rig, _, order) = Build();
        var ctx = Ctx("open the browser");
        var note = rig.V.Run(() => core.BrowserRequest(CoreRig.Msg(ctx.TriggerText, mentioned: true), ctx, ""));
        Assert.Equal(["desktop_open \"browser\""], order);
        Assert.StartsWith("You already opened the browser: opening browser", note);
    }

    [Fact]
    public void Without_the_guard_the_open_nudge_would_fire_and_with_the_pre_run_it_does_not()
    {
        var text = "open brave";
        Assert.NotNull(Aware.Undone("on it", [], text));
        var (core, rig, _, _) = Build();
        var ctx = Ctx(text);
        rig.V.Run(() => core.BrowserRequest(CoreRig.Msg(text, mentioned: true), ctx, ""));
        Assert.Null(Aware.Undone("on it", ctx.Outcomes, text));
    }

    [Fact]
    public void Browser_request_waits_for_the_brave_window_and_says_so_when_it_never_shows()
    {
        var (core, rig, runner, order) = Build();
        runner.WindowsText = "0x01  0 cinder-host Firefox\n";
        var ctx = Ctx("go to youtube.com");
        var note = rig.V.Run(() => core.BrowserRequest(CoreRig.Msg(ctx.TriggerText, mentioned: true), ctx, ""));
        Assert.Equal(["desktop_open \"browser\""], order);
        Assert.Contains("no Brave window showed up", note);
        Assert.DoesNotContain("You already opened", note);
    }

    [Fact]
    public void Browser_request_does_nothing_when_the_computer_is_off_or_it_is_not_a_request()
    {
        var (core, rig, runner, order) = Build(on: false);
        Assert.Equal("base", rig.V.Run(() => core.BrowserRequest(CoreRig.Msg("open brave", mentioned: true), Ctx("open brave"), "base")));
        Assert.Equal("base", rig.V.Run(() => core.WindowRequest(CoreRig.Msg("maximize brave", mentioned: true), Ctx("maximize brave"), "base")));
        Assert.Empty(order);
        Assert.Empty(runner.Spawned);
        var (core2, rig2, _, order2) = Build();
        Assert.Equal("base", rig2.V.Run(() => core2.BrowserRequest(CoreRig.Msg("did you open brave", mentioned: true), Ctx("did you open brave"), "base")));
        Assert.Equal("base", rig2.V.Run(() => core2.WindowRequest(CoreRig.Msg("i minimized brave yesterday", mentioned: true), Ctx("x"), "base")));
        Assert.Empty(order2);
    }

    [Fact]
    public void Unsafe_or_blocked_targets_open_nothing()
    {
        var (core, rig, runner, order) = Build();
        var note = rig.V.Run(() => core.BrowserRequest(CoreRig.Msg("go to http://192.168.10.1", mentioned: true), Ctx("x"), ""));
        Assert.Contains("You did not open anything", note);
        note = rig.V.Run(() => core.BrowserRequest(CoreRig.Msg("open brave and search for porn", mentioned: true), Ctx("x"), ""));
        Assert.Contains("You did not open anything", note);
        Assert.Empty(order);
        Assert.Empty(runner.Spawned);
    }

    [Fact]
    public void Window_request_dispatches_desktop_window_with_the_resolved_name()
    {
        var (core, rig, runner, order) = Build();
        runner.GeometryText += "0x00000005  0 0 0 800 600 Navigator.Brave-browser  cinder-host New Tab - Brave\n";
        var ctx = Ctx("put your browser on the left half of the screen");
        var note = rig.V.Run(() => core.WindowRequest(CoreRig.Msg(ctx.TriggerText, mentioned: true), ctx, "base"));
        Assert.Equal(["desktop_window \"tile_left\",\"Brave\""], order);
        Assert.Contains("You already ran desktop_window (tile_left on Brave) for this message and it said: put New Tab - Brave on the left half", note);
        Assert.Contains("don't do it again", note);
        Assert.Contains(runner.Calls, c => c[0] == "wmctrl" && c.Contains("-e") && c.Contains("0x00000005"));
    }

    [Fact]
    public void Window_request_without_a_noun_uses_the_focused_window_and_reports_failures()
    {
        var (core, rig, _, order) = Build();
        var ctx = Ctx("maximize it");
        var note = rig.V.Run(() => core.WindowRequest(CoreRig.Msg(ctx.TriggerText, mentioned: true), ctx, ""));
        Assert.Equal(["desktop_window \"maximize\""], order);
        Assert.Contains("(maximize)", note);
        var (core2, rig2, _, _) = Build();
        var ctx2 = Ctx("minimize steam");
        var miss = rig2.V.Run(() => core2.WindowRequest(CoreRig.Msg(ctx2.TriggerText, mentioned: true), ctx2, ""));
        Assert.Contains("no window matching", miss);
    }

    [Fact]
    public void The_desktop_tools_are_offered_for_these_asks()
    {
        foreach (var text in new[] { "cinder go to reddit", "put your browser on the left half of the screen", "search for cats in the browser", "cinder open brave", "send your editor to the back" })
            Assert.Contains("desktop_open", Tools.Offered(text).Select(s => (string)s!["function"]!["name"]!));
        Assert.DoesNotContain("desktop_open", Tools.Offered("how was your day").Select(s => (string)s!["function"]!["name"]!));
    }
}
