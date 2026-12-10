using System.Text.Json.Nodes;
using Cinder.Core;
using Xunit;

namespace Cinder.Tests;

public class RecipeTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-recipe-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        Directory.Delete(tmp, true);
    }

    static readonly (string Text, bool Voice)[] Triggers =
    [
        ("hey cinder", false), ("cinder come join vc", false), ("draw me a frog", false), ("take a screenshot", false), ("remember my birthday", false),
        ("why is the sky blue", false), ("google the weather", false), ("change your status to chilling", false), ("open the browser on your pc", false),
        ("run uptime in the terminal", false), ("tell mia dinner is ready", false), ("what's going on in #memes", false), ("send a pic of a cat to joe", false),
        ("look at my screen", false), ("change your background to goth", false), ("wear the hoodie", false), ("go live for us", false),
        ("install hollow knight on steam", false), ("launch minecraft singleplayer", false), ("wyd cinder", false), ("set your pronouns to she/her", false),
        ("read this https://example.com/a", false), ("use this as your banner https://x.example/a.png", false), ("draw me a frog", true),
        ("leave the call", true), ("change your status to chilling", true), ("asdfghjkl", false), ("", false), ("hop in voice and draw yourself", false),
        ("which minecraft servers can you join", false), ("is steam running", false), ("calculate 12 times 13", false),
    ];

    static string DataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "tests", "data", "gen_toolcalls.py"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "tests", "data");
    }

    static JsonObject LiveFormat()
    {
        var cases = new JsonArray();
        foreach (var (text, voice) in Triggers)
            cases.Add(new JsonObject { ["text"] = text, ["voice"] = voice, ["names"] = new JsonArray(Tools.Offered(text, voice).Select(t => (JsonNode)(string)t!["function"]!["name"]!).ToArray()) });
        var persona = "You are Cinder.\n\nShe has gray hair.\n";
        var notes = new JsonObject { ["people"] = new JsonArray(new JsonArray("mia", "likes tea"), new JsonArray("joe", "plays guitar")), ["self"] = new JsonArray("owes kai a rematch") };
        var c = new JsonObject { ["notes"] = notes };
        const double now = 1764870000.0;
        return new JsonObject
        {
            ["rules"] = Agent.Rules,
            ["offer"] = Tools.OfferRules(),
            ["tools"] = Tools.Schemas(),
            ["cases"] = cases,
            ["suite"] = new JsonArray(((JsonArray)ToolCheck.LoadSuite()["cases"]!).OfType<JsonObject>().Select(c => (JsonNode)(string)((JsonArray)((JsonArray)c["history"]!)[^1]!)[1]!).ToArray()),
            ["system"] = new JsonObject { ["persona"] = persona, ["notes"] = notes.DeepClone(), ["now"] = now, ["clock"] = CinderCore.ClockNote(now), ["expected"] = ToolCheck.BuildSystem(persona, c, now) },
        };
    }

    [Fact]
    public void Live_format_fixture_matches_the_bot()
    {
        var path = Path.Combine(DataDir(), "live_format.json");
        var now = PyJson.Dumps(LiveFormat(), JsonStyle.Default with { EnsureAscii = false, Indent = 1 }) + "\n";
        if (Environment.GetEnvironmentVariable("CINDER_WRITE_FIXTURES") == "1") File.WriteAllText(path, now);
        Assert.Equal(now, File.ReadAllText(path));
    }

    [Fact]
    public void Offer_rules_cover_every_extra_and_keep_python_flags()
    {
        var rules = Tools.OfferRules();
        Assert.Equal(Tools.Always.Count, ((JsonArray)rules["always"]!).Count);
        var extras = (JsonArray)rules["extras"]!;
        Assert.Equal(Tools.Extras.Count, extras.Count);
        Assert.All(extras, e => Assert.Contains("i", (string)e!["flags"]!));
        Assert.Contains(extras, e => ((string)e!["re"]!).Contains("steam"));
    }

    [Fact]
    public void Payload_carries_persona_offer_tools_and_rules()
    {
        var p = TrainGate.Payload([new JsonObject { ["messages"] = new JsonArray() }], "persona text");
        Assert.Equal("persona text", (string)p["persona"]!);
        Assert.Equal(Agent.Rules, (string)p["rules"]!);
        Assert.Equal(Tools.Schemas().Count, ((JsonArray)p["tools"]!).Count);
        Assert.NotNull(p["offer"]!["extras"]);
        Assert.Single((JsonArray)p["examples"]!);
    }

    [Fact]
    public void Dry_run_trains_nothing_keeps_nothing_and_leaves_state_alone()
    {
        memory.LogMessage(1, 7, "mia", "what should we do tonight", ts: 10);
        memory.LogMessage(1, 99, "Cinder", "movie night obviously", ts: 11, isBot: true);
        memory.SetOptin(7, true);
        var keep = Path.Combine(tmp, "kept");
        File.WriteAllText(Path.Combine(tmp, "REUSE"), "/nowhere");
        var state = new TrainState(tmp);
        var trained = new List<string>();
        var ollama = new List<string[]>();
        var said = new List<string>();
        Task Train(List<JsonObject> ex, string folder, string basePath)
        {
            trained.Add(folder);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "adapter_model.safetensors"), "x");
            return Task.CompletedTask;
        }
        var code = TrainGate.Run(memory, state, tmp, "base", "you are cinder", Train, (m, p) => Task.FromResult("hi"), force: true, threshold: 300,
            runOllama: a => { ollama.Add(a); return Task.CompletedTask; }, clock: () => 1764870000.0, say: said.Add, keepRoot: keep, realTools: true, dry: true).GetAwaiter().GetResult();
        Assert.Equal(TrainGate.Nothing, code);
        Assert.Single(trained);
        Assert.False(Directory.Exists(trained[0]));
        Assert.False(Directory.Exists(keep));
        Assert.Empty(ollama);
        Assert.True(File.Exists(Path.Combine(tmp, "REUSE")));
        Assert.Equal(0.0, Py.Float(PyJson.ToPlain(new TrainState(tmp).Data["last_ts"])));
        Assert.Contains(said, s => s.StartsWith("dry run on"));
    }

    static ToolScore Score(string model, params (string Id, string Cat, bool Pass)[] runs) =>
        ToolCheck.Summarize(model, runs.Select(r => new ToolCaseRun(r.Id, r.Cat, r.Pass, 0, false, r.Pass ? "" : "did not call react", r.Pass ? ["react"] : [])).ToList());

    [Fact]
    public void Table_shows_categories_side_by_side_and_the_first_failures()
    {
        var b = Score("base", ("a1", "react", true), ("a2", "multi", true), ("a3", "multi", false));
        var n = Score("new", ("a1", "react", false), ("a2", "multi", true), ("a3", "multi", false), ("a1", "react", false));
        var lines = ToolCheck.Table(b, n);
        Assert.Contains(lines, l => l.StartsWith("react") && l.Contains("1.000") && l.Contains("0.000") && l.EndsWith("worse"));
        Assert.Contains(lines, l => l.StartsWith("multi") && !l.EndsWith("worse"));
        Assert.Contains(lines, l => l.Contains("a1 [react] failed 2/2: did not call react; calls none"));
        Assert.Contains(lines, l => l == "base failed: a3");
        var many = Score("new", Enumerable.Range(0, 15).Select(i => ("c" + i, "reply", false)).ToArray());
        Assert.Equal(10, ToolCheck.Table(b, many).Count(l => l.StartsWith("  c")));
    }
}
