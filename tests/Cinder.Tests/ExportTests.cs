using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

[Collection("core")]
public sealed class ExportTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-export-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(tmp, true);
    }

    static void Seed(Memory m)
    {
        m.LogMessage(10, 7, "mia", "what's for dinner", ts: 1);
        m.LogMessage(10, 8, "joe", "tacos", ts: 2);
        m.LogMessage(10, 99, "Cinder", "tacos again? sure", ts: 3, isBot: true);
        m.LogMessage(10, 8, "joe", "i said tacos", ts: 4);
        m.LogMessage(10, 99, "Cinder", "ok ok", ts: 5, isBot: true);
    }

    static string Flat(List<JsonObject> examples) => Py.JsonDumps(new JsonArray(examples.Select(e => (JsonNode?)e.DeepClone()).ToArray()));

    [Fact]
    public void Default_off()
    {
        Seed(memory);
        Assert.Empty(TrainExport.BuildExamples(memory, "persona"));
    }

    [Fact]
    public void Optin_only()
    {
        Seed(memory);
        memory.SetOptin(7, true);
        var examples = TrainExport.BuildExamples(memory, "persona");
        var flat = Flat(examples);
        Assert.Contains("what's for dinner", flat);
        Assert.DoesNotContain("tacos", flat.Replace("tacos again? sure", ""));
        var msgs = (JsonArray)examples[0]["messages"]!;
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["role"] = "system", ["content"] = "persona" }, msgs[0]));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["role"] = "assistant", ["content"] = "tacos again? sure" }, msgs[^1]));
    }

    [Fact]
    public void Optout_forget()
    {
        Seed(memory);
        memory.SetOptin(7, true);
        memory.SetOptin(7, false);
        Assert.Empty(TrainExport.BuildExamples(memory, "persona"));
        memory.SetOptin(8, true);
        Assert.Equal(2, memory.ForgetUser(8));
        Assert.False(memory.IsOptedIn(8));
        Assert.Empty(TrainExport.BuildExamples(memory, "persona"));
    }

    [Fact]
    public void Cli_writes_jsonl()
    {
        var cfg = new Config { DbPath = Path.Combine(tmp, "c.db"), PersonaPath = Path.Combine(tmp, "p.md") };
        File.WriteAllText(Path.Combine(tmp, "p.md"), "persona");
        using (var m = new Memory(cfg.DbPath))
        {
            Seed(m);
            m.SetOptin(7, true);
        }
        var old = TrainExport.Load;
        try
        {
            TrainExport.Load = () => cfg;
            var output = Path.Combine(tmp, "out.jsonl");
            TrainExport.Main([output], new StringWriter());
            var lines = Py.SplitLines(File.ReadAllText(output));
            Assert.True(lines.Count == 2 && ((JsonObject)JsonNode.Parse(lines[0])!).ContainsKey("messages"));
        }
        finally
        {
            TrainExport.Load = old;
        }
    }

    [Fact]
    public void Private_lines_and_names_of_people_who_never_opted_in_stay_out()
    {
        memory.SetOptin(7, true);
        memory.LogMessage(1, 8, "joe", "hi", messageId: 1);
        memory.LogMessage(1, 7, "mia", "joe is so bad at this game", messageId: 2);
        memory.LogMessage(1, 7, "mia", "my password is hunter2", messageId: 3);
        memory.LogMessage(1, 99, "Cinder", "lmao poor joe", messageId: 4, isBot: true);
        var text = Flat(TrainExport.BuildExamples(memory, "persona"));
        Assert.True(!Py.Lower(text).Contains("joe") && !text.Contains("hunter2"));
        Assert.Contains("someone is so bad", text);
    }
}
