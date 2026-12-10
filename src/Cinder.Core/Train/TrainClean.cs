using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class TrainClean
{
    public static readonly PyRegex Link = Py.Re(@"https?://\S+|www\.\S+", PyReFlags.I);
    public static readonly PyRegex Mention = Py.Re(@"<@[!&]?\d+>|<#\d+>|@everyone|@here");
    public static readonly PyRegex BigId = Py.Re(@"\b\d{15,20}\b");
    public static readonly PyRegex Prefix = Py.Re(@"^([^:\n]{1,32}): (.*)$", PyReFlags.S);

    public static string Scrub(string text, IReadOnlyDictionary<string, string> names)
    {
        text = Mention.Sub("@someone", text);
        text = BigId.Sub("", text);
        foreach (var (real, fake) in names) text = Py.Re(Py.ReEscape(real), PyReFlags.I).Sub(fake, text);
        return Py.Strip(text);
    }

    public static JsonObject? CleanExample(JsonObject example, int minChars = 4)
    {
        var names = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        var turns = (JsonArray)example["messages"]!;
        foreach (var turn in turns)
        {
            if ((string)turn!["role"]! != "user") continue;
            var m = Prefix.Match((string)turn["content"]!);
            if (m != null && !names.ContainsKey(m.Group(1)!)) names[m.Group(1)!] = Py.F("user%d", names.Count + 1);
        }
        var output = new JsonArray();
        foreach (var turn in turns)
        {
            var role = (string)turn!["role"]!;
            if (role == "system")
            {
                output.Add(turn.DeepClone());
                continue;
            }
            var text = (string)turn["content"]!;
            if (Link.Search(text) != null)
            {
                if (role == "assistant") return null;
                continue;
            }
            if (role == "user")
            {
                var m = Prefix.Match(text);
                var body = m != null ? m.Group(2)! : text;
                if (Py.Len(Scrub(body, names)) < minChars) continue;
            }
            else if (Py.Len(Py.Strip(text)) < minChars) return null;
            output.Add(new JsonObject { ["role"] = role, ["content"] = Scrub(text, names) });
        }
        if (!output.Any(t => (string)t!["role"]! == "user") || (string)output[^1]!["role"]! != "assistant") return null;
        return new JsonObject { ["messages"] = output };
    }

    public static List<JsonObject> CleanExamples(IEnumerable<JsonObject> examples, int minChars = 4) =>
        examples.Select(e => CleanExample(e, minChars)).Where(e => e != null && e.Count > 0).Select(e => e!).ToList();
}
