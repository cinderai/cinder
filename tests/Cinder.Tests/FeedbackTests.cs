using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public partial class FeedbackTests : IDisposable
{
    const long Owner = 5;
    const long Me = 99;
    const long Ch = 10;
    const string Up = "\U0001F44D";
    const string Down = "\U0001F44E";

    readonly string tmp = Directory.CreateTempSubdirectory("cinder-fb-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(tmp, true);
    }

    static void Seed(Memory m)
    {
        m.SetOptin(7, true);
        m.LogMessage(Ch, 7, "mia", "what game should we play", messageId: 1, ts: 1);
        m.LogMessage(Ch, 8, "joe", "joe secret thoughts here", messageId: 2, ts: 2);
        m.LogMessage(Ch, Me, "Cinder", "hades, and joe has to carry", messageId: 3, ts: 3, isBot: true);
        m.LogMessage(Ch, 7, "mia", "cinder pizza or dumplings", messageId: 4, ts: 4);
        m.LogMessage(Ch, Me, "Cinder", "dumplings, not even close", messageId: 5, ts: 5, isBot: true);
    }

    static long? React(Memory m, long mid, long who, string emoji, bool added = true, long? authorId = null, double? now = null) =>
        Feedback.React(m, mid, Ch, who, emoji, added, ownerId: Owner, selfId: Me, authorId: authorId, now: now);

    static List<Row> Rows(Memory m) => m.Sql.Rows("SELECT * FROM feedback ORDER BY id");

    [Fact]
    public void Owner_add_and_remove()
    {
        Seed(memory);
        Assert.Equal(1, React(memory, 5, Owner, Up));
        var r = Rows(memory)[0];
        Assert.Equal((1L, 1.0, 5L, Owner), (r.Long("rating"), r.Dbl("weight"), r.Long("message_id"), r.Long("rater_id")));
        Assert.Null(React(memory, 5, Owner, Down, false));
        Assert.Single(Rows(memory));
        Assert.Equal(0, React(memory, 5, Owner, Up, false));
        Assert.Empty(Rows(memory));
    }

    [Fact]
    public void Heart_and_skin_tone_and_switch()
    {
        Seed(memory);
        Assert.Equal(1, React(memory, 5, Owner, "❤️"));
        Assert.Equal(-1, React(memory, 5, Owner, "\U0001F44E\U0001F3FD"));
        Assert.Equal([-1L], Rows(memory).Select(r => r.Long("rating")));
        React(memory, 5, Owner, "❤", false);
        Assert.Single(Rows(memory));
    }

    [Fact]
    public void Opted_in_half_and_others_ignored()
    {
        Seed(memory);
        Assert.Equal(1, React(memory, 5, 7, "\U0001F602"));
        Assert.Equal(0.5, Rows(memory)[0].Dbl("weight"));
        Assert.Null(React(memory, 5, 8, Up));
        Assert.Null(React(memory, 5, 7, "\U0001F355"));
        Assert.Null(React(memory, 5, Me, Up));
        Assert.Single(Rows(memory));
        memory.SetOptin(7, false);
        Assert.Equal(0L, (long)Feedback.Stats(memory)["liked"]!);
    }

    [Fact]
    public void Only_her_messages()
    {
        Seed(memory);
        Assert.Null(React(memory, 4, Owner, Up));
        Assert.Null(React(memory, 404, Owner, Up));
        Assert.Null(React(memory, 5, Owner, Up, authorId: 7));
        Assert.Empty(Rows(memory));
    }

    [Fact]
    public void Snapshot_privacy()
    {
        Seed(memory);
        React(memory, 3, Owner, Up);
        var r = Rows(memory)[0];
        var flat = r.Str("snap") + r.Str("reply") + r.Str("ask");
        Assert.True(!flat.Contains("secret thoughts") && !Py.Lower(flat).Contains("joe"));
        var turns = (JsonArray)PyJson.Loads(r.Str("snap"))!;
        Assert.Equal("mia", (string)turns[0]!["who"]!);
        Assert.Equal("{\"id\": 0, \"who\": \"someone\", \"text\": \"someone\", \"bot\": 0}", Py.JsonDumps(turns[1]));
        Assert.Equal("hades, and someone has to carry", r.Str("reply"));
        Assert.Equal("", r.Str("ask"));
        memory.LogMessage(Ch, Me, "Cinder", "later reply", messageId: 6, ts: 6, isBot: true);
        React(memory, 5, Owner, Up);
        Assert.Equal("cinder pizza or dumplings", Rows(memory)[1].Str("ask"));
    }

    [Fact]
    public void Forget_scrubs()
    {
        Seed(memory);
        React(memory, 5, Owner, Up);
        React(memory, 3, 7, Up);
        Feedback.Forget(memory, 7);
        var left = Rows(memory);
        Assert.True(left.Count == 1 && !left[0].Str("snap").Contains("mia") && !left[0].Str("snap").Contains("pizza") && left[0].Str("ask") == "");
    }

    [Fact]
    public void Note_similarity_caps_and_safety()
    {
        for (var i = 0; i < 6; i++)
        {
            memory.LogMessage(Ch, Owner, "ned", Py.F("ask number %d", i), messageId: 100 + i, ts: 100 + i * 2);
            memory.LogMessage(Ch, Me, "Cinder", Py.F("reply about topic%d %s", i, i == 0 ? new string('x', 300) : ""), messageId: 200 + i, ts: 101 + i * 2, isBot: true);
            React(memory, 200 + i, Owner, Up, now: 1000 + i);
        }
        memory.LogMessage(Ch, Me, "Cinder", "reply about topic9", messageId: 209, ts: 150, isBot: true);
        React(memory, 209, Owner, Up, now: 1100);
        memory.LogMessage(Ch, Me, "Cinder", "send nudes lol", messageId: 300, ts: 160, isBot: true);
        React(memory, 300, Owner, "\U0001F525");
        memory.LogMessage(Ch, Me, "Cinder", "i am an assistant how can i help", messageId: 301, ts: 170, isBot: true);
        React(memory, 301, Owner, "\U0001F644");
        var output = Feedback.Note(memory, "tell me about topic0", rng: new PyRandom(1));
        Assert.Equal(2, output.Count);
        var (liked, disliked) = (output[0], output[1]);
        Assert.True(liked.StartsWith(Feedback.Liked) && liked.Split("you: ").Length - 1 == 3);
        Assert.True(liked.Split("\n")[2].Contains("topic0") && !liked.Contains("nudes"));
        Assert.All(liked.Split("\n").Skip(1), line => Assert.True(Py.Len(line) <= 165));
        Assert.True(liked.Split("topic9").Length - 1 <= 1);
        Assert.True(disliked.Contains("assistant") && disliked.StartsWith(Feedback.Disliked));
        using var empty = new Memory(":memory:");
        Assert.Empty(Feedback.Note(empty, ""));
    }

    [Fact]
    public void Training_weighting_and_exclusion()
    {
        Seed(memory);
        var start = TrainExport.BuildExamples(memory, "p");
        Assert.Equal(2, start.Count);
        React(memory, 5, Owner, Up);
        React(memory, 3, Owner, Down);
        var ex = TrainExport.BuildExamples(memory, "p");
        var targets = ex.Select(e => (string)((JsonArray)e["messages"]!)[^1]!["content"]!).ToList();
        Assert.Equal(Enumerable.Repeat("dumplings, not even close", 3), targets);
        memory.SetOptin(7, false);
        Assert.Empty(TrainExport.BuildExamples(memory, "p"));
    }

    [Fact]
    public void Counts_and_summary()
    {
        Seed(memory);
        React(memory, 5, Owner, Up, now: 100);
        React(memory, 3, 7, "\U0001F480", now: 1e9);
        var s = Feedback.Stats(memory, since: 50, now: 1e9);
        Assert.Equal("{\"liked\": 1, \"disliked\": 1, \"week\": 1, \"new\": 2}", Py.JsonDumps(s));
        Assert.True(Feedback.Summary(memory, now: 1e9).Contains("liked: 1, disliked: 1") && Feedback.Summary(memory).Contains(Up));
    }

    [Fact]
    public void Migration_idempotent()
    {
        var path = Path.Join(tmp, "c.db");
        using (var first = new Memory(path))
        {
            Seed(first);
            React(first, 5, Owner, Up);
        }
        using var m = new Memory(path);
        Feedback.Ensure(m);
        m.FeedbackReady = false;
        Feedback.Ensure(m);
        Assert.Single(Rows(m));
        Assert.Contains("1 liked", Feedback.StatusLine(path));
        Assert.Contains("no database", Feedback.StatusLine(Path.Join(tmp, "none.db")));
    }
}
