using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public partial class TrainTests
{
    static JsonObject Ex(params (string Role, string Content)[] pairs)
    {
        var msgs = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = "p" });
        foreach (var (r, c) in pairs) msgs.Add(new JsonObject { ["role"] = r, ["content"] = c });
        return new JsonObject { ["messages"] = msgs };
    }

    [Fact]
    public void Clean_strips_ids_names_links()
    {
        var output = TrainClean.CleanExample(Ex(
            ("user", "mia: hey <@123456789012345678> look"),
            ("user", "joe: check https://x.com/a"),
            ("user", "joe: ok"),
            ("assistant", "mia you wild")))!;
        var texts = ((JsonArray)output["messages"]!).Skip(1).Select(m => (string)m!["content"]!).ToList();
        Assert.Equal(["user1: hey @someone look", "user1 you wild"], texts);
        Assert.DoesNotContain("123456", output.ToJsonString());
    }

    [Fact]
    public void Clean_drops_bad_replies()
    {
        Assert.Null(TrainClean.CleanExample(Ex(("user", "mia: hello there"), ("assistant", "see https://x.io"))));
        Assert.Null(TrainClean.CleanExample(Ex(("user", "mia: hello there"), ("assistant", "k"))));
        Assert.Null(TrainClean.CleanExample(Ex(("user", "mia: ok"), ("assistant", "fine then"))));
        Assert.Single(TrainClean.CleanExamples([Ex(("user", "mia: hello there"), ("assistant", "sup nerd"))]));
    }
}
