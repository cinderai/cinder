using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;

namespace Cinder.Tests;

public partial class ExtraTests
{
    static readonly Lazy<JsonObject> p6 = new(() => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "p6.json")))!);

    static string Canon(JsonNode? n) => PyJson.Dumps(n, JsonStyle.Canonical);

    [Fact]
    public void Slash_tree_matches_python()
    {
        var tree = Bot.Tree();
        var subs = (JsonArray)tree[0]!["options"]!;
        var added = subs.Single(o => (string)o!["name"]! == "activity")!;
        subs.Remove(added);
        var status = subs.Single(o => (string)o!["name"]! == "status")!;
        var pinned = PyJson.Dumps(status, JsonStyle.Canonical);
        status["description"] = "show how cinder is doing";
        status["options"] = new JsonArray();
        Assert.Equal(Canon(p6.Value["tree"]), Canon(tree));
        Assert.Equal("""{"description":"the Cinder Activity and her screen in it: on, off, screen on, screen off or status","name":"activity","options":[{"choices":[{"name":"status","value":"status"},{"name":"on","value":"on"},{"name":"off","value":"off"},{"name":"screen on","value":"screen on"},{"name":"screen off","value":"screen off"}],"description":"…","name":"mode","required":true,"type":3}],"type":1}""",
            PyJson.Dumps(added, JsonStyle.Canonical));
        Assert.Equal("""{"description":"show how cinder is doing, or set her self-chosen status: auto on, off or status (owner)","name":"status","options":[{"choices":[{"name":"on","value":"on"},{"name":"off","value":"off"},{"name":"status","value":"status"}],"description":"her automatic status line","name":"auto","required":false,"type":3}],"type":1}""", pinned);
    }

    [Fact]
    public void Intents_match_python()
    {
        Assert.Equal(Vectors.L(p6.Value["intents"]), (long)Bot.Intents);
    }

    [Fact]
    public void Chunks_match_python()
    {
        foreach (var c in (JsonArray)p6.Value["chunks"]!)
        {
            var want = ((JsonArray)c!["out"]!).Select(x => (string)x!).ToList();
            Assert.Equal(want, Bot.Chunks((string)c["text"]!, Vectors.I(c["size"])).ToList());
        }
    }

    [Fact]
    public void Clean_content_matches_python()
    {
        var mia = new FakeMember(111111111111111111, "mia");
        var joe = new FakeMember(222222222222222222, "joe");
        var guild = new FakeGuild([new FakeChan(444444444444444444, "general")], []);
        guild.ById.Clear();
        guild.ById[mia.Id] = mia;
        guild.ById[joe.Id] = joe;
        guild.RoleList.Add(new FakeRole(333333333333333333, "crew"));
        var ghost = new FakeMember(999999999999999999, "ghost");
        foreach (var c in (JsonArray)p6.Value["clean"]!)
        {
            var place = (bool)c!["guild"]! ? guild : null;
            Assert.Equal((string)c["out"]!, Bot.CleanContent((string)c["text"]!, place, [ghost], []));
        }
    }

    [Fact]
    public void Perm_state_round_trip()
    {
        var o = Overwrite.Of(("send_messages", true), ("speak", false));
        Assert.Equal("allow", Gate.PermState(o, "send_messages"));
        Assert.Equal("deny", Gate.PermState(o, "speak"));
        Assert.Equal("none", Gate.PermState(o, "add_reactions"));
        Assert.Equal(true, Gate.StateValue("allow"));
        Assert.Null(Gate.StateValue("none"));
        o["send_messages"] = null;
        o["speak"] = null;
        Assert.True(o.IsEmpty());
    }

    [Fact]
    public void Rated_skips_custom_emoji()
    {
        using var memory = new Memory(":memory:");
        Feedback.Ensure(memory);
        memory.LogMessage(10, 99, "Cinder", "yo", messageId: 5, isBot: true);
        var fake = new FakeSide { Config = new Config { AllowedGuildId = 1 }, SelfId = 99, Memory = memory, OwnerCache = 5, Owner = uid => Task.FromResult(uid == 5) };
        ToolKit.Run(CinderClient.Rated(fake, new Reaction(1, 5, 5, 10, "blob", EmojiId: 123), true));
        Assert.Equal(0, memory.Count("feedback"));
    }
}
