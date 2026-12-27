using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class TrainExport
{
    const string special = "()[]{}?*+-|^$\\.&~# \t\n\r\v\f";

    static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (special.Contains(c)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Hide(string text, IEnumerable<string> others)
    {
        foreach (var other in others)
            text = Py.Re(Py.F(@"(?<!\w)@?%s(?!\w)", Escape(other)), PyReFlags.I).Sub("someone", text);
        return text;
    }

    static JsonObject Turn(string role, string content) => new() { ["role"] = role, ["content"] = content };

    static JsonObject Example(IEnumerable<JsonObject> turns) => new() { ["messages"] = new JsonArray(turns.Select(t => (JsonNode)t.DeepClone()).ToArray()) };

    public static List<JsonObject> BuildExamples(Memory memory, string persona, int window = 8, string name = "Cinder")
    {
        var opted = memory.OptedInIds();
        var names = memory.Authors().Where(a => !opted.Contains(a.Id) && Py.Len(a.Name) >= 3).Select(a => a.Name).Distinct(StringComparer.Ordinal);
        var others = Py.Sorted(Py.Sorted(names), n => Py.Len(n), reverse: true);
        var marks = Feedback.Scores(memory);
        var byChannel = new Dictionary<long, List<Row>>();
        var order = new List<long>();
        foreach (var row in memory.AllMessages())
        {
            var ch = row.Long("channel_id");
            if (!byChannel.TryGetValue(ch, out var list))
            {
                byChannel[ch] = list = [];
                order.Add(ch);
            }
            list.Add(row);
        }
        var examples = new List<JsonObject>();
        foreach (var ch in order)
        {
            var rows = byChannel[ch];
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!row.Bool("is_bot") || Py.Strip(row.Str("text")).Length == 0 || Mind.Private(row.Str("text"))) continue;
                var hasMark = marks.TryGetValue(row.Long("message_id"), out var mark);
                if (hasMark && mark.Score < 0) continue;
                var before = rows.Skip(Math.Max(0, i - window)).Take(i - Math.Max(0, i - window)).ToList();
                if (!before.Any(r => !r.Bool("is_bot") && opted.Contains(r.Long("author_id")))) continue;
                var turns = new List<JsonObject> { Turn("system", Py.Strip(persona)) };
                foreach (var r in before)
                {
                    if (Mind.Private(r.Str("text"))) continue;
                    if (r.Bool("is_bot"))
                        turns.Add(Turn("assistant", Hide(r.Str("text"), others)));
                    else if (opted.Contains(r.Long("author_id")))
                        turns.Add(Turn("user", Py.F("%s: %s", r.Str("author_name"), Hide(r.Str("text"), others))));
                }
                turns.Add(Turn("assistant", Hide(row.Str("text"), others)));
                examples.Add(Example(turns));
                if (hasMark && mark.Score > 0 && mark.Clean)
                    for (var k = 0; k < 2; k++) examples.Add(Example(turns));
            }
        }
        return examples;
    }

    public static Func<Config> Load { get; set; } = () => Config.Load();

    public static int Main(IReadOnlyList<string> argv, TextWriter? err = null)
    {
        err ??= Console.Error;
        string? output = null;
        var window = 8;
        for (var i = 0; i < argv.Count; i++)
        {
            if (argv[i] == "--window" && i + 1 < argv.Count) window = (int)Py.ParseInt(argv[++i]);
            else if (argv[i].StartsWith("--window=", StringComparison.Ordinal)) window = (int)Py.ParseInt(argv[i]["--window=".Length..]);
            else if (output == null && !argv[i].StartsWith("-", StringComparison.Ordinal)) output = argv[i];
            else
            {
                err.WriteLine("usage: train_export [-h] [--window WINDOW] out");
                return 2;
            }
        }
        if (output == null)
        {
            err.WriteLine("usage: train_export [-h] [--window WINDOW] out");
            return 2;
        }
        var config = Load();
        var persona = Agent.Personality(config, File.ReadAllText(config.PersonaPath));
        using var memory = new Memory(config.DbPath);
        var examples = BuildExamples(memory, persona, window, config.BotName);
        var sb = new StringBuilder();
        foreach (var ex in examples) sb.Append(PyJson.Dumps(ex, JsonStyle.Default with { EnsureAscii = false })).Append('\n');
        File.WriteAllText(output, sb.ToString());
        err.WriteLine(Py.F("wrote %d examples from %d opted-in users", examples.Count, memory.OptedInIds().Count));
        return 0;
    }
}
