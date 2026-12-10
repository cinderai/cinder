using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class TrainTools
{
    static JsonObject Turn(string role, string content) => new() { ["role"] = role, ["content"] = content };

    public static List<JsonObject> Real(Memory memory, string persona, int window = 8)
    {
        var opted = memory.OptedInIds();
        var names = memory.Authors().Where(a => !opted.Contains(a.Id) && Py.Len(a.Name) >= 3).Select(a => a.Name).Distinct(StringComparer.Ordinal);
        var others = Py.Sorted(Py.Sorted(names), n => Py.Len(n), reverse: true);
        var marks = Feedback.Scores(memory);
        var byChannel = new Dictionary<long, List<Row>>();
        foreach (var row in memory.AllMessages())
        {
            var ch = row.Long("channel_id");
            if (!byChannel.TryGetValue(ch, out var list)) byChannel[ch] = list = [];
            list.Add(row);
        }
        var output = new List<JsonObject>();
        foreach (var rows in byChannel.Values)
        {
            for (var i = 1; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!row.Bool("is_bot") || Py.Strip(row.Str("text")).Length == 0 || Mind.Private(row.Str("text"))) continue;
                if (marks.TryGetValue(row.Long("message_id"), out var mark) && mark.Score < 0) continue;
                var trigger = rows[i - 1];
                if (trigger.Bool("is_bot") || !opted.Contains(trigger.Long("author_id")) || trigger.Long("message_id") == 0 || Mind.Private(trigger.Str("text"))) continue;
                var before = rows.Skip(Math.Max(0, i - window)).Take(i - Math.Max(0, i - window)).ToList();
                var system = string.Join("\n\n", Py.Strip(persona), Agent.Rules, CinderCore.ClockNote(Py.Float(row.Get("ts"))));
                var turns = new List<JsonObject> { Turn("system", system) };
                foreach (var r in before)
                {
                    if (Mind.Private(r.Str("text"))) continue;
                    if (r.Bool("is_bot")) turns.Add(Turn("assistant", TrainExport.Hide(r.Str("text"), others)));
                    else if (opted.Contains(r.Long("author_id"))) turns.Add(Turn("user", Py.F("%s: %s", r.Str("author_name"), TrainExport.Hide(r.Str("text"), others))));
                }
                if (turns.Count == 0 || (string)turns[^1]["role"]! != "user") continue;
                turns.Add(Turn("assistant", TrainExport.Hide(row.Str("text"), others)));
                var cleaned = TrainClean.CleanExample(new JsonObject { ["messages"] = new JsonArray(turns.Select(t => (JsonNode)t).ToArray()) });
                if (cleaned == null) continue;
                var msgs = (JsonArray)cleaned["messages"]!;
                var last = (JsonObject)msgs[^1]!;
                var userTurn = (JsonObject)msgs[^2]!;
                if ((string)userTurn["role"]! != "user") continue;
                userTurn["content"] = (string)userTurn["content"]! + Py.F("\n(message id %s)", trigger.Long("message_id"));
                msgs[^1] = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = "",
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = "reply_to", ["arguments"] = new JsonObject { ["message_id"] = trigger.Long("message_id"), ["text"] = (string)last["content"]! } },
                    }),
                };
                cleaned["kind"] = "real_tool";
                cleaned["user"] = trigger.Long("author_id");
                output.Add(cleaned);
            }
        }
        return output;
    }

    public static List<JsonObject> Tagged(IEnumerable<JsonObject> plain, IEnumerable<JsonObject> real)
    {
        var all = new List<JsonObject>();
        foreach (var p in plain)
        {
            var c = (JsonObject)p.DeepClone();
            c["kind"] = "text";
            all.Add(c);
        }
        all.AddRange(real);
        return all;
    }
}
