using Cinder.Core;

namespace Cinder.Tests;

[Collection("core")]
public class ReciteTests
{
    const string Line = "Use remember when someone tells you something about themselves worth keeping, and recall when you want to dig up something from before.";

    [Fact]
    public void Her_own_instructions_read_back_are_bounced()
    {
        var r = new ToolRig();
        r.Tools.LoadInstructions([Line]);
        Assert.True(r.Tools.Recites("remember when someone tells you something about themselves worth keeping"));
        Assert.StartsWith("error:", r.CallRaw("send_message", System.Text.Json.Nodes.JsonValue.Create("{\"text\": \"you should remember when someone tells you something about themselves worth keeping ok\"}")));
        Assert.False(r.Tools.Recites("i keep forgetting what you told me yesterday about your dog"));
    }

    [Fact]
    public void Nothing_is_bounced_when_no_instructions_were_loaded()
    {
        var r = new ToolRig();
        Assert.False(r.Tools.Recites("remember when someone tells you something about themselves worth keeping"));
    }
}

public class ShotOfTests
{
    [Theory]
    [InlineData("show a screenshot of brave", "brave")]
    [InlineData("send me a screenshot of your browser", "browser")]
    [InlineData("take a pic of pinta", "pinta")]
    public void A_screenshot_of_a_named_window_is_spotted(string text, string noun)
    {
        var hit = CinderCore.ShotOf.Search(text);
        Assert.NotNull(hit);
        Assert.Equal(noun, hit!.Group(1));
        Assert.True(DeskAsk.Who(noun, text).Ok);
    }

    [Theory]
    [InlineData("how do i take a screenshot on my phone")]
    public void Other_asks_are_left_alone(string text)
    {
        var hit = CinderCore.ShotOf.Search(text);
        Assert.True(hit == null || DeskAsk.Who(hit.Group(1)!, text).Window == null);
    }
}

public class LookUpTests
{
    [Fact]
    public void Look_up_on_brave_with_a_screenshot_tail_is_a_search()
    {
        var wish = DeskAsk.Browser("can you look up \"dildos near me\" on brave and send a screenshot");
        Assert.NotNull(wish);
        Assert.Contains("dildos", wish!.Query ?? "");
        Assert.False(wish.Refused);
    }
}

public class DeskKeysTests
{
    [Theory]
    [InlineData("scroll down", "desktop_scroll")]
    [InlineData("scroll up a lot", "desktop_scroll")]
    [InlineData("go back", "desktop_key")]
    [InlineData("refresh the page", "desktop_key")]
    [InlineData("open a new tab", "desktop_key")]
    [InlineData("close the tab", "desktop_key")]
    [InlineData("press enter", "desktop_key")]
    [InlineData("click on \"Sign in\"", "desktop_click_text")]
    [InlineData("click save", "desktop_click_text")]
    public void Plain_desktop_asks_run_directly(string text, string tool)
    {
        var step = DeskKeys.Parse(text);
        Assert.NotNull(step);
        Assert.Equal(tool, step!.Value.Tool);
    }

    [Theory]
    [InlineData("click the first result")]
    [InlineData("click it")]
    [InlineData("don't click anything")]
    [InlineData("did you scroll down")]
    [InlineData("i scrolled down earlier")]
    [InlineData("click save and then close it")]
    public void Vague_or_negated_asks_are_left_to_the_model(string text) => Assert.Null(DeskKeys.Parse(text));

    [Fact]
    public void The_scroll_amount_follows_the_words()
    {
        Assert.Equal(10, DeskKeys.Parse("scroll down a lot")!.Value.Args["amount"]);
        Assert.Equal(5, DeskKeys.Parse("scroll down")!.Value.Args["amount"]);
        Assert.Equal("alt+Left", DeskKeys.Parse("go back")!.Value.Args["combo"]);
    }
}

public class ImageGuardTests
{
    [Theory]
    [InlineData("click images")]
    [InlineData("search images of cats in brave")]
    public void A_screen_or_browser_ask_is_not_a_picture_request(string said)
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = said;
        var output = r.Call("generate_image", """{"prompt": "a cat"}""");
        Assert.StartsWith("error:", output);
        Assert.DoesNotContain("posted", output);
        Assert.Empty(r.Surface.Events.Where(e => (string)e[0] == "image"));
    }
}
