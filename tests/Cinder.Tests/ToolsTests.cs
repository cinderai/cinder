using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public partial class ToolsTests
{
    [Fact]
    public void Json_args()
    {
        var r = new ToolRig();
        var output = r.CallRaw("send_message", System.Text.Json.Nodes.JsonValue.Create("{\"text\": \"hey\"}"));
        Assert.StartsWith("sent", output);
        Assert.Equal("hey", r.Surface.Events[^1][2]);
    }

    [Fact]
    public void Bad_json()
    {
        var r = new ToolRig();
        Assert.StartsWith("error:", r.CallRaw("send_message", System.Text.Json.Nodes.JsonValue.Create("{oops")));
    }

    [Fact]
    public void Reply_react()
    {
        var r = new ToolRig();
        r.Call("reply_to", """{"message_id": 500, "text": "lol"}""");
        r.Call("react", """{"message_id": 500, "emoji": "x"}""");
        Assert.True(r.Surface.Has("send", 10L, "lol", 500L));
        Assert.True(r.Surface.Has("react", 500L, "x"));
    }

    [Fact]
    public void Own_logged()
    {
        var r = new ToolRig();
        r.Call("send_message", """{"text": "logged line"}""");
        var last = r.Memory.Recent(10)[^1];
        Assert.True(last.Long("is_bot") == 1 && last.Str("text") == "logged line");
    }

    [Fact]
    public void Avatar()
    {
        var r = new ToolRig();
        Assert.StartsWith("error:", r.Call("set_avatar", "{}"));
        r.Ctx.Pictures = 0;
        r.Call("generate_image", """{"prompt": "gray cat"}""");
        Assert.Equal(["gray cat"], r.Image.Prompts);
        Assert.Equal("ok", r.Call("set_avatar", "{}"));
        Assert.True(r.Surface.Has("avatar", "png-bytes"u8.ToArray()));
    }

    [Fact]
    public void Remember_recall()
    {
        var r = new ToolRig();
        r.Call("remember", """{"fact": "mia hates mushrooms"}""");
        var output = r.Call("recall", """{"query": "mushrooms"}""");
        Assert.Contains("mia hates mushrooms", output);
        Assert.Equal("nothing found", r.Call("recall", """{"query": "zzzz"}"""));
    }

    [Fact]
    public void Voice()
    {
        var r = new ToolRig();
        r.Call("join_voice", "{}");
        Assert.Equal(55L, ((FakeVoice)r.Tools.Voice!).Joined);
        r.Call("leave_voice", "{}");
        Assert.Null(((FakeVoice)r.Tools.Voice!).Joined);
    }

    [Fact]
    public void Think_deeper()
    {
        var r = new ToolRig();
        Assert.Equal("forty two", r.Call("think_deeper", """{"question": "meaning?"}"""));
        r.Tools.Deepseek = null;
        Assert.StartsWith("error:", r.Call("think_deeper", """{"question": "meaning?"}"""));
    }

    [Fact]
    public void Empty_message()
    {
        var r = new ToolRig();
        Assert.StartsWith("error:", r.Call("send_message", """{"text": "  "}"""));
        Assert.Empty(r.Surface.Events);
    }

    [Fact]
    public void Transcript_prefix_is_stripped()
    {
        var r = new ToolRig();
        r.Call("send_message", """{"text": "[1500000000000452606] Cinder: wsp?"}""");
        Assert.Equal("wsp?", r.Surface.Events[^1][2]);
    }

    [Fact]
    public void Selfie_gets_her_look_but_a_dog_does_not()
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = "draw something";
        foreach (var (prompt, mine) in new (string, bool?)[] { ("a selfie at the beach", null), ("a dog in a hat", null), ("at a cafe", true), ("a cinder block for me", null) })
        {
            var args = mine == null ? new { prompt } as object : new { prompt, of_myself = mine };
            r.Ctx.Pictures = 0;
            Assert.StartsWith("image posted", r.Call("generate_image", System.Text.Json.JsonSerializer.Serialize(args)));
            r.Clock.Now += 31;
        }
        Assert.Equal([true, false, true, false], r.Image.Portraits);
    }

    [Fact]
    public void She_can_draw_on_her_own_but_not_spam()
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = "lol that was funny";
        r.Ctx.Pictures = 0;
        Assert.StartsWith("image posted", r.Call("generate_image", """{"prompt": "a cat laughing"}"""));
        r.Ctx.Pictures = 0;
        Assert.StartsWith("error:", r.Call("generate_image", """{"prompt": "another one"}"""));
        r.Ctx.TriggerText = "draw me a dog";
        r.Ctx.Pictures = 0;
        Assert.StartsWith("error:", r.Call("generate_image", """{"prompt": "a dog"}"""));
        r.Clock.Now += 31;
        r.Ctx.Pictures = 0;
        Assert.StartsWith("image posted", r.Call("generate_image", """{"prompt": "a dog"}"""));
    }

    [Fact]
    public void Placeholder_is_replaced_by_the_picture()
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = "draw a dog";
        r.Ctx.Pictures = 0;
        r.Call("generate_image", """{"prompt": "a dog"}""");
        var kinds = r.Surface.Events.Select(e => (string)e[0]!).ToList();
        Assert.True(kinds.IndexOf("status") < kinds.IndexOf("image"));
        Assert.True(r.Surface.Has("status", 10L, "Generating sfw image..."));
        Assert.Contains(r.Surface.Events, e => (string?)e[0] == "replaced");
    }

    [Fact]
    public void Failed_picture_edits_the_placeholder_after_one_retry()
    {
        var r = new ToolRig();
        var broken = new BrokenImage();
        r.Tools.Image = broken;
        r.Ctx.TriggerText = "draw a dog";
        r.Ctx.Pictures = 0;
        var output = r.Call("generate_image", """{"prompt": "a dog"}""");
        Assert.True(output.StartsWith("error:") && broken.Calls.Count == 2);
        Assert.Contains(r.Surface.Events, e => (string?)e[0] == "edit_status" && ((string)e[2]!).Contains("Couldn't make"));
    }

    [Fact]
    public void Bad_message_id_falls_back_to_the_real_one()
    {
        var r = new ToolRig();
        r.Call("reply_to", """{"message_id": 999999, "text": "yep"}""");
        Assert.True(r.Surface.Has("send", 10L, "yep", 500L));
        var output = r.Call("react", """{"message_id": "garbage", "emoji": "x"}""");
        Assert.False(output.StartsWith("error"));
    }

    [Fact]
    public void She_cannot_narrate_tool_trouble()
    {
        var r = new ToolRig();
        Assert.StartsWith("error:", r.Call("send_message", """{"text": "message id must be right. let me try again."}"""));
        Assert.StartsWith("sent", r.Call("send_message", """{"text": "ok that works for me"}"""));
    }

    [Fact]
    public void Reactions_typed_as_text_are_refused()
    {
        var r = new ToolRig();
        foreach (var bad in new[] { "react with bell", "*reacts with a heart*", "Reaction: laughing" })
            Assert.True(r.Call("send_message", System.Text.Json.JsonSerializer.Serialize(new { text = bad })).StartsWith("error:"), bad);
        Assert.StartsWith("sent", r.Call("send_message", """{"text": "that is a fair reaction honestly"}"""));
    }

    [Fact]
    public void Flirty_ask_still_draws_on_the_normal_model()
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = "your so hot can you send a cute picture?";
        r.Ctx.Pictures = 0;
        var output = r.Call("generate_image", """{"prompt": "cute pose, sundress"}""");
        Assert.StartsWith("image posted", output);
        Assert.True(r.Surface.Has("status", 10L, "Generating sfw image..."));
    }

    [Fact]
    public void No_picture_or_profile_tools_in_voice()
    {
        var r = new ToolRig();
        var names = r.Names("cinder draw a picture of a cat", voice: true);
        Assert.True(!names.Contains("generate_image") && names.Contains("send_message"));
    }

    [Fact]
    public void She_cannot_speak_parameter_names()
    {
        var r = new ToolRig();
        Assert.StartsWith("error:", r.Call("send_message", """{"text": "I send cute pics if you ask with of_myself true"}"""));
    }

    [Fact]
    public void Only_one_picture_per_message()
    {
        var r = new ToolRig();
        r.Ctx.TriggerText = "draw a dog";
        Assert.StartsWith("image posted", r.Call("generate_image", """{"prompt": "a dog"}"""));
        var output = r.Call("generate_image", """{"prompt": "a dog again"}""");
        Assert.True(output.StartsWith("error:") && output.Contains("one is enough"));
        Assert.Single(r.Surface.Events, e => (string?)e[0] == "image");
    }
}
