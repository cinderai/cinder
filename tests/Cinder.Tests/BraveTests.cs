using System.Text.Json;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public partial class DesktopTests
{
    [Theory]
    [InlineData("brave")]
    [InlineData("Brave Browser")]
    [InlineData("chrome")]
    [InlineData("web")]
    [InlineData("internet")]
    [InlineData("browser")]
    public void Browser_names_all_launch_the_browser(string app)
    {
        var (r, _, runner) = Make();
        Do(r, "desktop_open", new { app });
        Assert.Equal([["exo-open", "--launch", "WebBrowser"]], runner.Spawned);
    }

    [Fact]
    public void Human_click_is_one_chained_xdotool_call_ending_on_the_target()
    {
        var (r, d, runner) = Make();
        d.Human = true;
        var rng = new Random(5);
        d.Rng = rng.NextDouble;
        Do(r, "desktop_click", new { x = 800, y = 400 });
        var call = runner.Did("xdotool").Single(c => c[1] == "mousemove");
        Assert.Contains("mousedown", call);
        Assert.Contains("mouseup", call);
        Assert.DoesNotContain("--sync", call);
    }

    [Fact]
    public void Human_off_keeps_the_instant_click()
    {
        var (r, _, runner) = Make();
        Do(r, "desktop_click", new { x = 5, y = 6 });
        Assert.Equal(["xdotool", "mousemove", "--sync", "5", "6", "click", "--repeat", "1", "1"], runner.Did("xdotool")[^1]);
    }
}

public class HumanMouseTests
{
    static Func<double> Seeded(int seed) => new Random(seed).NextDouble;

    [Fact]
    public void Path_ends_exactly_on_the_target()
    {
        foreach (var (x0, y0, x1, y1) in new[] { (0, 0, 900, 500), (500, 500, 520, 510), (1900, 10, 20, 1000), (10, 10, 10, 10) })
            Assert.Equal((x1, y1), (HumanMouse.Path(x0, y0, x1, y1, Seeded(3))[^1].X, HumanMouse.Path(x0, y0, x1, y1, Seeded(3))[^1].Y));
    }

    [Fact]
    public void Path_is_deterministic_for_a_seed_and_differs_between_seeds()
    {
        var a = HumanMouse.Path(0, 0, 700, 300, Seeded(1));
        Assert.Equal(a, HumanMouse.Path(0, 0, 700, 300, Seeded(1)));
        Assert.NotEqual(a, HumanMouse.Path(0, 0, 700, 300, Seeded(2)));
    }

    [Fact]
    public void Path_duration_is_bounded_and_grows_with_distance()
    {
        Assert.InRange(HumanMouse.MoveMs(5), 150, 200);
        Assert.True(HumanMouse.MoveMs(100) < HumanMouse.MoveMs(1500));
        Assert.Equal(560, HumanMouse.MoveMs(100000));
        for (var seed = 0; seed < 30; seed++)
        {
            var path = HumanMouse.Path(0, 0, 100 + seed * 60, 50 + seed * 30, Seeded(seed));
            var total = path.Sum(p => p.DelayMs);
            Assert.InRange(total, 0, 560 + HumanMouse.FixMs);
        }
    }

    [Fact]
    public void Path_makes_steady_progress_toward_the_target()
    {
        var path = HumanMouse.Path(0, 0, 600, 0, Seeded(9));
        Assert.True(path.Count >= 5);
        var dists = path.Select(p => Math.Abs(p.X - 600)).ToList();
        var firstHalf = dists[path.Count / 2];
        Assert.True(firstHalf < 600);
        Assert.True(dists.Zip(dists.Skip(1)).Count(t => t.Second > t.First + 40) <= 2);
        Assert.All(path, p => Assert.InRange(p.Y, -200, 200));
    }

    [Fact]
    public void Long_moves_overshoot_then_correct_and_short_ones_do_not()
    {
        var far = HumanMouse.Path(0, 0, 1200, 0, Seeded(4));
        Assert.Contains(far, p => p.X > 1200);
        Assert.Equal(1200, far[^1].X);
        var near = HumanMouse.Path(0, 0, 150, 0, Seeded(4));
        Assert.DoesNotContain(near, p => p.X > 156);
    }

    [Fact]
    public void Pause_hold_and_aim_stay_in_range()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var rnd = Seeded(seed);
            Assert.InRange(HumanMouse.PauseMs(rnd), 40, 140);
            Assert.InRange(HumanMouse.HoldMs(rnd), 50, 120);
            var (x, y) = HumanMouse.Aim(100, 100, 2, rnd);
            Assert.InRange(x, 98, 102);
            Assert.InRange(y, 98, 102);
        }
    }

    [Fact]
    public void Script_total_added_latency_stays_under_a_second()
    {
        for (var seed = 0; seed < 30; seed++)
        {
            var rnd = Seeded(seed);
            var path = HumanMouse.Path(0, 0, 1800, 1000, rnd);
            var script = HumanMouse.Script(path, "1", false, rnd);
            double ms = 0;
            for (var i = 0; i < script.Count; i++)
                if (script[i] == "sleep") ms += double.Parse(script[i + 1], System.Globalization.CultureInfo.InvariantCulture) * 1000;
            Assert.True(ms < 900, ms.ToString());
            Assert.Equal(["mousedown", "1"], script.Skip(script.IndexOf("mousedown")).Take(2));
            Assert.Equal("mouseup", script[^2]);
        }
    }
}

public class AppAskTests
{
    static List<(string, string)> None() => [];

    [Theory]
    [InlineData("Cinder, can you open brave?")]
    [InlineData("open the browser")]
    [InlineData("launch steam for me")]
    [InlineData("go to youtube.com")]
    [InlineData("can you open up chrome")]
    [InlineData("search for cat videos")]
    [InlineData("pull up google")]
    [InlineData("browse the web a bit")]
    [InlineData("open the terminal")]
    public void Requests_with_a_target_and_no_tool_get_nudged(string ask)
    {
        Assert.NotNull(Aware.Undone("sure, opening it", None(), ask));
        Assert.NotNull(Aware.Undone("on it", None(), ask));
    }

    [Theory]
    [InlineData("hey cinder")]
    [InlineData("lol good morning")]
    [InlineData("open your butt")]
    [InlineData("can you open the door")]
    [InlineData("I opened brave yesterday")]
    [InlineData("don't open brave")]
    [InlineData("did you open brave?")]
    [InlineData("that joke was a start")]
    [InlineData("tell me a joke about chrome")]
    [InlineData("what a fun run")]
    [InlineData("")]
    public void Non_requests_never_nudge(string chat)
    {
        Assert.Null(Aware.Undone("sure, opening it", None(), chat));
    }

    [Fact]
    public void Ran_tools_or_honest_refusals_do_not_nudge()
    {
        Assert.Null(Aware.Undone("on it", [("desktop_open", "opening browser")], "open brave"));
        Assert.Null(Aware.Undone("on it", [("web_search", "results")], "search for cats"));
        Assert.Null(Aware.Undone("i can't, my computer is off", None(), "open brave"));
    }

    [Fact]
    public void Claiming_open_without_a_successful_open_is_caught()
    {
        Assert.NotNull(Aware.Unsupported("I opened brave", None(), "open brave"));
        Assert.NotNull(Aware.Unsupported("brave is open now", [("desktop_look", "screen")], "open brave"));
        Assert.NotNull(Aware.Unsupported("I opened brave", [("desktop_open", "error: I can only open x")], "open brave"));
        Assert.Null(Aware.Unsupported("I opened brave", [("desktop_open", "opening browser, give it a second then look")], "open brave"));
        Assert.Null(Aware.Unsupported("I opened brave", None(), "what's up"));
    }

    [Fact]
    public void Check_fresh_bounces_a_promise_once()
    {
        var r = new ToolRig();
        r.Memory.SetState("desktop_on", "1");
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, TriggerText = "Cinder, can you open brave?", ViaVoice = true };
        var tools = r.Tools;
        var err = Assert.Throws<ValueError>(() => tools.CheckFresh(ctx, "sure, opening it for you now"));
        Assert.Contains("desktop_open", err.Message);
        tools.CheckFresh(ctx, "sure, opening it for you now");
    }

    [Fact]
    public void Desktop_tools_are_offered_for_browsing_words()
    {
        var r = new ToolRig(bare: true);
        Assert.DoesNotContain("desktop_open", r.Names("google the weather"));
        foreach (var ask in new[] { "open brave", "go on youtube", "browse the internet", "pull up google", "go to reddit.com" })
            Assert.Subset(r.Names(ask), Tools.Desktop);
    }
}
