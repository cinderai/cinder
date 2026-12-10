using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public partial class ToolsTests
{
    static (ToolRig, AvatarBus) Face()
    {
        var face = new AvatarBus();
        Cinder.Core.Avatar.Bus = face;
        return (new ToolRig(), face);
    }

    [Fact]
    public void She_picks_her_own_face_and_it_reverts()
    {
        var (r, face) = Face();
        var output = r.Call("set_expression", """{"emotion": "Angry", "seconds": 5}""");
        Assert.True(output.StartsWith("done") && output.Contains("don't mention"));
        Assert.Equal("annoyed", face.Pinned());
        var until = face.Pin!.Value.Until;
        face.Clock = () => until + 1;
        Assert.Null(face.Pinned());
    }

    [Fact]
    public void Chosen_face_holds_while_speaking_but_a_tag_wins()
    {
        var (r, face) = Face();
        var sub = face.Subscribe();
        face.Loop = null;
        r.Call("set_expression", """{"emotion": "smug"}""");
        Assert.Equal("smug", (string?)Cinder.Core.Avatar.Speaking("x"u8.ToArray(), "hello there", to: face)!["emotion"]);
        Assert.Equal("laugh", (string?)Cinder.Core.Avatar.Speaking("x"u8.ToArray(), "[laugh] hello", to: face)!["emotion"]);
        var kinds = new List<string>();
        while (!sub.Empty) kinds.Add((string)sub.Take()!["type"]!);
        Assert.Equal("emotion", kinds[0]);
    }

    [Fact]
    public void Owner_face_override_clears_her_pick()
    {
        var (r, face) = Face();
        r.Call("set_expression", """{"emotion": "sad"}""");
        face.Publish(new JsonObject { ["type"] = "emotion", ["emotion"] = "happy", ["ms"] = 3000 });
        Assert.Null(face.Pinned());
    }

    [Fact]
    public void Bad_face_and_bad_mood_are_errors()
    {
        var (r, face) = Face();
        Assert.StartsWith("error:", r.Call("set_expression", """{"emotion": "banana"}"""));
        Assert.StartsWith("error:", r.Call("set_mood", """{"mood": "banana"}"""));
    }

    [Fact]
    public void She_sets_her_mood_for_a_while_then_it_rerolls()
    {
        var (r, face) = Face();
        var now = 5000.0;
        r.Tools.Clock = () => now;
        var output = r.Call("set_mood", """{"mood": "sleepy", "minutes": 30}""");
        Assert.True(output.StartsWith("done") && face.Mood == "sleepy");
        Assert.StartsWith("sleepy", Vibe.CurrentMood(r.Memory, now + 29 * 60, new PyRandom(1)));
        var seen = Enumerable.Range(0, 12).Select(n => Vibe.CurrentMood(r.Memory, now + 31 * 60 + n * 7200, new PyRandom(n))).ToHashSet();
        Assert.True(seen.Count > 1);
    }

    [Fact]
    public void Expression_tools_are_offered_in_voice_and_never_spoken()
    {
        var (r, face) = Face();
        var names = r.Tools.SchemasFor("lol nice", voice: true).Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        Assert.True(names.IsSupersetOf(["set_expression", "set_mood"]));
        Assert.NotNull(Tools.ToolTalk.Search("i used set_expression to look smug"));
        Assert.NotNull(Tools.ToolTalk.Search("switching with set_mood now"));
    }
}
