using System.Text;
using Cinder.Core;

namespace Cinder.Tests;

public class PopupTests
{
    sealed class Rig
    {
        public string Screen = "popup";
        public List<Row> Lines = [];
        public List<string> Did = [];
        public Func<string, string>? OnClick;
        public Func<string>? OnEscape;
        public bool Vision = true;
        public Func<bool> Covered = () => true;
        public Spot Found = new(false, 0, 0);
        public int Captures;
        public int AsksCovered;

        public PopupDeps Deps() => new()
        {
            Capture = () =>
            {
                Captures++;
                return Task.FromResult((Encoding.UTF8.GetBytes(Screen), Lines));
            },
            Click = (x, y) =>
            {
                Did.Add("click " + x + "," + y);
                if (OnClick != null) Screen = OnClick(x + "," + y);
                return Task.CompletedTask;
            },
            Escape = () =>
            {
                Did.Add("escape");
                if (OnEscape != null) Screen = OnEscape();
                return Task.CompletedTask;
            },
            Size = () => Task.FromResult((1920L, 1080L)),
            Sleep = _ => Task.CompletedTask,
            Covered = Vision ? _ =>
            {
                AsksCovered++;
                return Task.FromResult<bool?>(Covered());
            } : null,
            Locate = Vision ? (_, _) =>
            {
                Did.Add("locate");
                return Task.FromResult(Found);
            } : null,
        };
    }

    static Row W(string text, long x, long y)
    {
        var parts = text.Split(' ');
        var words = parts.Select((t, i) => new Row { ["text"] = t, ["left"] = x - 20 + i * 45, ["right"] = x + 20 + i * 45, ["top"] = y - 10, ["bottom"] = y + 10, ["x"] = x + i * 45, ["y"] = y }).ToList();
        return new Row { ["text"] = text, ["x"] = x, ["y"] = y, ["words"] = words };
    }

    [Fact]
    public async Task A_dismiss_word_is_clicked_and_the_closed_popup_is_verified()
    {
        var rig = new Rig { Lines = [W("OUR NEXT BIG UPDATE", 900, 300), W("Sign Up", 900, 700), W("Close", 1400, 250)] };
        var gone = false;
        rig.OnClick = _ =>
        {
            gone = true;
            return "game";
        };
        rig.Covered = () => !gone;
        var r = await Popups.Close(rig.Deps());
        Assert.True(r.Closed);
        Assert.Equal(["click 1400,250"], rig.Did);
        Assert.Equal(1, r.Attempts);
    }

    [Fact]
    public async Task Sign_up_buy_and_allow_are_never_clicked_even_when_they_are_the_only_choice()
    {
        var rig = new Rig { Lines = [W("Sign Up", 900, 700), W("Buy", 100, 100), W("Allow", 300, 300), W("Premium", 500, 500), W("Accept", 600, 600), W("Get", 700, 700)] };
        rig.Found = new Spot(true, 905, 702);
        var r = await Popups.Close(rig.Deps());
        Assert.False(r.Closed);
        Assert.Contains("couldn't close that popup safely", r.Say);
        Assert.DoesNotContain(rig.Did, d => d.StartsWith("click") && d != "click 76,540");
        Assert.Contains("escape", rig.Did);
    }

    [Theory]
    [InlineData("Sign Up")]
    [InlineData("Subscribe now")]
    [InlineData("Buy 100 Robux")]
    [InlineData("Allow")]
    [InlineData("Enable voice chat")]
    [InlineData("Get Premium")]
    [InlineData("Log in")]
    [InlineData("Install")]
    [InlineData("Claim")]
    [InlineData("Add Friend")]
    [InlineData("Accept")]
    [InlineData("Confirm purchase")]
    public void The_denylist_catches(string text) => Assert.True(Popups.Unsafe(text));

    [Theory]
    [InlineData("Close")]
    [InlineData("Not now")]
    [InlineData("Got it")]
    [InlineData("Skip")]
    public void The_denylist_lets_dismiss_words_through(string text) => Assert.False(Popups.Unsafe(text));

    [Fact]
    public async Task Escape_is_tried_when_there_is_no_dismiss_word_and_checked_with_the_fingerprint()
    {
        var rig = new Rig { Lines = [W("OUR NEXT BIG UPDATE", 900, 300)] };
        var gone = false;
        rig.OnEscape = () =>
        {
            gone = true;
            return "game";
        };
        rig.Covered = () => !gone;
        var r = await Popups.Close(rig.Deps());
        Assert.True(r.Closed);
        Assert.Equal(["escape"], rig.Did);
    }

    [Fact]
    public async Task The_vision_model_finds_the_x_when_escape_does_nothing()
    {
        var rig = new Rig { Lines = [W("OUR NEXT BIG UPDATE", 900, 300), W("Sign Up", 900, 700)], Found = new Spot(true, 1400, 250) };
        var gone = false;
        rig.OnClick = _ =>
        {
            gone = true;
            return "game";
        };
        rig.Covered = () => !gone;
        var r = await Popups.Close(rig.Deps());
        Assert.True(r.Closed);
        Assert.Equal(["escape", "locate", "click 1400,250"], rig.Did);
    }

    [Fact]
    public async Task A_vision_spot_next_to_sign_up_is_refused()
    {
        var rig = new Rig { Lines = [W("Sign", 900, 700), W("Up", 930, 700)], Found = new Spot(true, 910, 705) };
        var r = await Popups.Close(rig.Deps());
        Assert.False(r.Closed);
        Assert.DoesNotContain("click 910,705", rig.Did);
    }

    [Fact]
    public async Task Clicking_outside_the_card_is_the_last_resort()
    {
        var rig = new Rig { Lines = [W("OUR NEXT BIG UPDATE", 900, 300)] };
        var gone = false;
        rig.OnClick = _ =>
        {
            gone = true;
            return "game";
        };
        rig.Covered = () => !gone;
        var r = await Popups.Close(rig.Deps());
        Assert.True(r.Closed);
        Assert.Equal(["escape", "locate", "click 76,540"], rig.Did);
    }

    [Fact]
    public async Task It_gives_up_after_six_attempts_when_nothing_changes()
    {
        var rig = new Rig { Lines = [W("Close", 100, 100), W("Skip", 200, 100), W("Later", 300, 100), W("Dismiss", 400, 100), W("Cancel", 500, 100), W("Done", 600, 100), W("Back", 700, 100), W("Exit", 800, 100)] };
        var r = await Popups.Close(rig.Deps());
        Assert.False(r.Closed);
        Assert.Equal(Popups.MaxAttempts, r.Attempts);
        Assert.Equal(Popups.MaxAttempts, rig.Did.Count);
    }

    [Fact]
    public async Task A_screen_that_changes_but_still_has_a_popup_keeps_going()
    {
        var rig = new Rig { Lines = [W("Close", 100, 100)] };
        var n = 0;
        rig.OnClick = _ => "screen" + ++n;
        rig.Covered = () => n < 2;
        var r = await Popups.Close(rig.Deps());
        Assert.True(r.Closed);
        Assert.True(r.Attempts >= 2);
    }

    [Fact]
    public async Task Nothing_is_pressed_when_the_vision_check_says_no_popup()
    {
        var rig = new Rig { Lines = [W("Close", 100, 100)], Covered = () => false };
        var r = await Popups.Close(rig.Deps());
        Assert.False(r.Closed);
        Assert.Equal(0, r.Attempts);
        Assert.Empty(rig.Did);
    }

    [Fact]
    public async Task Without_vision_only_a_strong_dismiss_word_is_clicked_and_no_escape_is_sent()
    {
        var rig = new Rig { Vision = false, Lines = [W("Back", 100, 100), W("Done", 200, 200)] };
        var r = await Popups.Close(rig.Deps());
        Assert.False(r.Closed);
        Assert.Empty(rig.Did.Where(d => d.StartsWith("click")));
        var rig2 = new Rig { Vision = false, Lines = [W("Not now", 100, 100)], OnClick = _ => "game" };
        Assert.True((await Popups.Close(rig2.Deps())).Closed);
    }

    [Fact]
    public void Ok_and_continue_are_skipped_on_a_purchase_screen()
    {
        Assert.Empty(Popups.Candidates([W("Buy 500 Robux", 100, 100), W("OK", 300, 300)]));
        Assert.Single(Popups.Candidates([W("Rate us", 100, 100), W("OK", 300, 300)]));
    }

    [Fact]
    public void The_scene_hint_and_the_vision_answer_parse()
    {
        Assert.True(Popups.SceneSaysPopup("a white news popup covers the dress up screen"));
        Assert.False(Popups.SceneSaysPopup("a girl walks on a runway"));
        Assert.True(Desktop.ParseCovered("{\"popup\": true}"));
        Assert.False(Desktop.ParseCovered("{\"popup\":false}"));
        Assert.True(Desktop.ParseCovered("Yes."));
        Assert.Null(Desktop.ParseCovered("hmm"));
    }

    [Fact]
    public async Task The_play_loop_closes_popups_at_the_start_and_when_stuck_and_when_the_scene_says_so()
    {
        var calls = new List<string>();
        var scenes = new Queue<string>(["a girl", "a girl", "a girl", "a girl", "a girl", "a news popup covers it", "a girl", "a girl", "a girl", "a girl"]);
        var thought = new List<string>();
        var t = 0.0;
        var deps = new GameDeps
        {
            Look = () => Task.FromResult(scenes.Count > 0 ? scenes.Dequeue() : "a girl"),
            Think = (g, s) =>
            {
                thought.Add(s);
                return Task.FromResult("{}");
            },
            Act = _ => Task.CompletedTask,
            Reason = () => Task.FromResult<string?>(null),
            Now = () => t,
            Sleep = s =>
            {
                t += s;
                return Task.CompletedTask;
            },
            Print = () => "aa",
            Popup = () =>
            {
                calls.Add("pop");
                return Task.FromResult(new PopupResult(true, "clicked Close", 1));
            },
        };
        var s = new GameSession("x") { StuckAfter = 3, MaxSteps = 10 };
        await s.Run(5, deps);
        Assert.Equal("pop", calls[0]);
        Assert.Contains(thought, x => x.Contains("popup closer: clicked Close"));
        Assert.True(calls.Count >= 3);
    }

    [Fact]
    public async Task A_failing_popup_closer_never_stops_the_session()
    {
        var t = 0.0;
        var deps = new GameDeps
        {
            Look = () => Task.FromResult("a girl"),
            Think = (g, s) => Task.FromResult("{}"),
            Act = _ => Task.CompletedTask,
            Reason = () => Task.FromResult<string?>(null),
            Now = () => t,
            Sleep = s =>
            {
                t += s;
                return Task.CompletedTask;
            },
            Popup = () => throw new DesktopError("no screen"),
        };
        var r = await new GameSession("x") { MaxSteps = 3 }.Run(5, deps);
        Assert.Equal("I used up my step budget", r.Reason);
    }

    [Fact]
    public async Task Roblox_join_closes_a_popup_first_and_again_when_nothing_else_is_left()
    {
        var calls = 0;
        var log = await RobloxJoin.Drive(() => Task.FromResult(new List<Row>()), _ => Task.CompletedTask, _ => Task.CompletedTask, () => false, 10, () =>
        {
            calls++;
            return Task.FromResult(new PopupResult(calls == 2, "clicked Close", 1));
        });
        Assert.True(calls >= 3);
        Assert.Contains(log, l => l.Contains("popup closer"));
    }

    [Fact]
    public void The_notes_always_carry_the_popup_line_and_the_dress_to_impress_tip()
    {
        foreach (var (slug, kind) in new[] { ("dress_to_impress", "roblox"), ("rivals", "roblox"), ("some_obby", "roblox"), ("a_tycoon", "roblox"), ("minecraft", "minecraft"), ("portal", "steam"), ("x", "") })
            Assert.Contains(GameSeeds.For(slug, kind), l => l.Contains("never click Sign Up"));
        Assert.Contains(GameSeeds.For("dress_to_impress", "roblox"), l => l.Contains("top-right"));
        Assert.Contains(GameSeeds.For("dress_to_impress", "roblox"), l => l.Contains("timer on top"));
        Assert.Contains(GameSeeds.For("rivals", "roblox"), l => l.StartsWith("Rivals"));
    }

    [Fact]
    public void The_tool_is_registered_and_offered()
    {
        Assert.Contains("desktop_close_popup", Steam.ToolNames);
        Assert.Contains("desktop_close_popup", Launchers.ToolNames);
        Assert.Contains("desktop_close_popup", Steam.SpecList().Select(s => (string)s!["function"]!["name"]!));
    }

    static byte[] Scene(bool card)
    {
        using var bmp = new SkiaSharp.SKBitmap(1920, 1080);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        canvas.Clear(new SkiaSharp.SKColor(200, 90, 160));
        if (card)
        {
            using var paint = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(250, 250, 250) };
            canvas.DrawRect(580, 256, 760, 620, paint);
        }
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        return img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90).ToArray();
    }

    [Fact]
    public void Card_is_found_and_its_corner_is_near_the_top_right()
    {
        var card = Popups.FindCard(Scene(true));
        Assert.NotNull(card);
        Assert.InRange(card!.Left, 560, 600);
        Assert.InRange(card.Top, 236, 276);
        var (x, y) = Popups.CornerSpot(card, 0);
        Assert.InRange(x, 1290, 1340);
        Assert.InRange(y, 256, 300);
    }

    [Fact]
    public void No_card_on_a_plain_scene() => Assert.Null(Popups.FindCard(Scene(false)));
}
