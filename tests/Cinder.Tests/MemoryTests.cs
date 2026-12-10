using Cinder.Core;
using Microsoft.Data.Sqlite;

namespace Cinder.Tests;

public partial class MemoryTests : IDisposable
{
    const string Old = """
CREATE TABLE facts (id INTEGER PRIMARY KEY, text TEXT NOT NULL, ts REAL NOT NULL);
CREATE VIRTUAL TABLE facts_fts USING fts5(text, content='facts', content_rowid='id');
CREATE TRIGGER facts_ai AFTER INSERT ON facts BEGIN INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text); END;
CREATE TRIGGER facts_ad AFTER DELETE ON facts BEGIN INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text); END;
CREATE TRIGGER facts_au AFTER UPDATE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text);
    INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text);
END;
INSERT INTO facts(text, ts) VALUES ('mia likes pizza', 100.0);
INSERT INTO facts(text, ts) VALUES ('my pronouns are she/her', 200.0);
""";

    readonly string tmp = Directory.CreateTempSubdirectory("cinder-test-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(tmp, true);
    }

    static long Talk(Memory m, long uid, string name, string text, long channel = 10) => m.LogMessage(channel, uid, name, text);

    static void Chat(Memory m, int n = 16, long channel = 10)
    {
        for (var i = 0; i < n; i++) Talk(m, i % 2 == 1 ? 7 : 8, i % 2 == 1 ? "mia" : "joe", Py.F("message %d about games", i), channel);
    }

    [Fact]
    public void Old_facts_table_migrates_in_place()
    {
        var path = Path.Join(tmp, "old.db");
        using (var con = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = Old;
            cmd.ExecuteNonQuery();
        }
        using var m = new Memory(path);
        var rows = m.ListFacts().ToDictionary(f => f.Str("text"));
        Assert.Equal(new HashSet<string> { "mia likes pizza", "my pronouns are she/her" }, rows.Keys.ToHashSet());
        Assert.True(rows["mia likes pizza"].Str("about") == "server" && rows["mia likes pizza"].Dbl("created") == 100.0);
        Assert.True(rows["mia likes pizza"].Str("kind") == "fact" && rows["mia likes pizza"].Long("weight") == 3);
        m.MarkUsed([rows["mia likes pizza"].Long("id")]);
        Assert.Equal(["mia likes pizza"], m.SearchFacts("pizza").Select(f => f.Str("text")));
        m.UpdateFact(rows["mia likes pizza"].Long("id"), "mia likes sushi");
        Assert.True(m.SearchFacts("pizza").Count == 0 && m.SearchFacts("sushi")[0].Str("text") == "mia likes sushi");
        using var again = new Memory(path);
        Assert.Equal(2, again.Count("facts"));
    }

    [Fact]
    public void Near_duplicates_merge_but_different_facts_stay()
    {
        var first = memory.AddFact("mia likes cats", about: "7");
        Assert.Equal(first, memory.AddFact("mia likes cats a lot", about: "7", weight: 5));
        var fact = memory.GetFact(first)!;
        Assert.True(fact.Str("text") == "mia likes cats a lot" && fact.Long("weight") == 5);
        memory.AddFact("mia likes dogs", about: "7");
        memory.AddFact("a");
        memory.AddFact("b");
        memory.AddFact("x likes y");
        memory.AddFact("z likes q");
        Assert.Equal(6, memory.Count("facts"));
        Assert.NotEqual(memory.AddFact("likes pizza", about: "7"), memory.AddFact("likes pizza", about: "9"));
    }

    [Fact]
    public void Each_person_is_capped_lowest_first()
    {
        var old = Db.PerAbout;
        Db.PerAbout = 5;
        try
        {
            var keep = memory.AddFact("bo plays drums every weekend", about: "8", weight: 5);
            for (var i = 0; i < 8; i++) memory.AddFact(Py.F("bo fact number %d word%d thing%d", i, i, i), about: "8", weight: 1);
            var left = memory.FactsAbout(8, 50);
            Assert.True(left.Count == 5 && left.Any(f => f.Long("id") == keep));
            Assert.Contains("bo fact number 7 word7 thing7", left.Select(f => f.Str("text")));
        }
        finally
        {
            Db.PerAbout = old;
        }
    }

    [Fact]
    public void Forget_and_optout_drop_facts_and_summaries()
    {
        Chat(memory);
        Chat(memory, 4, channel: 11);
        Talk(memory, 9, "rin", "hey", channel: 12);
        memory.AddFact("likes racing", about: "7");
        memory.AddFact("mia and joe are roommates", about: "server");
        memory.AddFact("rin likes tea", about: "9");
        memory.SetSummary(10, "games chat", 5);
        memory.SetSummary(12, "mia came up here", 5);
        memory.SetSummary(13, "quiet channel", 5);
        memory.LogMemory("add", "likes horror movies", "tool", about: 7);
        memory.LogMemory("add", "mia got a dog", "reflection", about: "server");
        memory.LogMemory("add", "rin likes tea", "tool", about: 9);
        memory.ForgetUser(7);
        Assert.Equal(["rin likes tea"], memory.MemoryLog().Where(r => r.Str("op") == "add").Select(r => r.Str("text")));
        Assert.Equal(["rin likes tea"], memory.ListFacts().Select(f => f.Str("text")));
        Assert.Equal([13L], memory.Summaries().Select(s => s.Long("channel_id")));
        Assert.False(memory.IsOptedIn(7));
        memory.ForgetUser(9);
        Assert.Equal(0, memory.Count("facts"));
    }

    [Fact]
    public void Wipe_clears_facts_summaries_and_log()
    {
        memory.AddFact("x likes y");
        memory.SetSummary(10, "stuff", 1);
        memory.LogMemory("add", "x likes y", "tool");
        memory.SetState("reflect_cursor", 50);
        memory.WipeFacts();
        Assert.True(memory.Count("facts") == 0 && memory.Count("summaries") == 0 && memory.Count("memory_log") == 0);
        Assert.Null(memory.GetState("reflect_cursor"));
    }
}
