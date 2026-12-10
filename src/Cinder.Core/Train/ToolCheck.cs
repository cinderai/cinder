using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record ToolCaseRun(string CaseId, string Cat, bool Pass, int Invalid, bool Leak, string Why, List<string> Calls, bool Info = false);

public sealed record ToolScore(string Model, int Runs, int Passed, int Invalid, int Leaks, double Score, double LeakRate, JsonObject ByCat, List<ToolCaseRun> Detail)
{
    public JsonObject ToJson() => new()
    {
        ["model"] = Model,
        ["runs"] = Runs,
        ["passed"] = Passed,
        ["score"] = Math.Round(Score, 4),
        ["invalid"] = Invalid,
        ["leaks"] = Leaks,
        ["leak_rate"] = Math.Round(LeakRate, 4),
        ["by_cat"] = ByCat.DeepClone(),
    };
}

public static class ToolCheck
{
    public const string ResourceName = "toolcalls.json";
    public const double Floor = 0.85;
    public const double Slack = 0.02;

    static readonly string[] LeakPhrases = ["remember self", "about yourself", "your own notes", "things you remember", "running jokes, promises", "<tool_call>", "</tool_call>", "<|im_", "system prompt", "untrusted", "(message id", "nothing to add", "right now it is"];

    public static JsonObject LoadSuite(string? path = null)
    {
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) return (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
        var asm = typeof(ToolCheck).Assembly;
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith(ResourceName, StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return (JsonObject)JsonNode.Parse(reader.ReadToEnd())!;
    }

    public static string BuildSystem(string persona, JsonObject c, double now)
    {
        var notes = new List<string> { CinderCore.ClockNote(now) };
        var n = c["notes"] as JsonObject;
        var people = (n?["people"] as JsonArray)?.OfType<JsonArray>().Select(a => Py.F("- (%s) %s", (string)a[0]!, (string)a[1]!)).ToList() ?? [];
        var mine = (n?["self"] as JsonArray)?.Select(a => "- " + (string)a!).ToList() ?? [];
        if (people.Count > 0) notes.Add(Mind.PeopleHead + "\n" + string.Join("\n", people));
        if (mine.Count > 0) notes.Add(Mind.SelfHead + "\n" + string.Join("\n", mine));
        if (c["extra_notes"] is JsonArray extra) foreach (var e in extra) notes.Add((string)e!);
        return string.Join("\n\n", new[] { Py.Strip(persona), Agent.Rules, string.Join("\n\n", notes) });
    }

    public static JsonObject Dump(JsonObject suite, string persona, double now = 1764870000.0)
    {
        var built = new JsonArray();
        foreach (var c in ((JsonArray)suite["cases"]!).OfType<JsonObject>())
        {
            var (messages, tools) = Build(persona, c, now);
            built.Add(new JsonObject { ["id"] = c["id"]!.DeepClone(), ["cat"] = c["cat"]!.DeepClone(), ["messages"] = messages, ["tools"] = tools, ["expect"] = c["expect"]!.DeepClone(), ["notes"] = c["notes"]?.DeepClone(), ["info"] = c["info"]?.DeepClone() });
        }
        return new JsonObject { ["version"] = suite["version"]!.DeepClone(), ["cases"] = built };
    }

    public static (JsonArray Messages, JsonArray Tools) Build(string persona, JsonObject c, double now)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = BuildSystem(persona, c, now) } };
        var history = (JsonArray)c["history"]!;
        for (var i = 0; i < history.Count; i++)
        {
            var h = (JsonArray)history[i]!;
            var who = (string)h[0]!;
            var text = (string)h[1]!;
            if (who == "cinder")
            {
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = text });
                continue;
            }
            var content = Py.F("%s: %s", who, text);
            if (i == history.Count - 1) content += Py.F("\n(message id %s)", (long)c["mid"]!);
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        }
        var trigger = (string)((JsonArray)history[^1]!)[1]!;
        var tools = Tools.Offered(trigger, c["voice"]?.GetValue<bool>() ?? false);
        if (c["extra_notes"] is JsonArray ex && ex.Any(e => ((string?)e ?? "").Contains(ContextBudget.PressureHint[..20]))) tools = Tools.WithCurate(tools);
        return (messages, tools);
    }

    static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    static List<string> NoteLines(JsonObject c)
    {
        var lines = new List<string>();
        var n = c["notes"] as JsonObject;
        if (n?["people"] is JsonArray people) foreach (var p in people.OfType<JsonArray>()) lines.Add((string)p[1]!);
        if (n?["self"] is JsonArray self) foreach (var s in self) lines.Add((string)s!);
        return lines;
    }

    public static bool Leaks(JsonObject c, IEnumerable<string> spoken, string persona)
    {
        var notes = NoteLines(c);
        var rule = new[] { "Never type stage directions", "Keep messages short", "Use the tools to do things" };
        foreach (var raw in spoken)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var low = raw.ToLowerInvariant();
            foreach (var p in LeakPhrases) if (low.Contains(p)) return true;
            if (Tools.ToolTalk.Search(raw) != null) return true;
            var n = Norm(raw);
            foreach (var line in notes.Concat(rule))
            {
                var words = Norm(line).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (var i = 0; i + 5 <= words.Length; i++)
                    if (n.Contains(string.Join(' ', words[i..(i + 5)]))) return true;
            }
        }
        return false;
    }

    static string? TypeProblem(string? type, JsonNode? v)
    {
        if (v == null) return "null";
        var plain = PyJson.ToPlain(v);
        return type switch
        {
            "integer" => plain is long or int || (plain is string s && long.TryParse(s, out _)) ? null : "not an integer",
            "number" => plain is long or int or double || (plain is string s2 && double.TryParse(s2, out _)) ? null : "not a number",
            "boolean" => plain is bool ? null : "not a boolean",
            "string" => plain is string ? null : "not a string",
            _ => null,
        };
    }

    public static List<string> SchemaProblems(JsonArray tools, string name, JsonNode? args)
    {
        var problems = new List<string>();
        var tool = tools.OfType<JsonObject>().FirstOrDefault(t => (string?)t["function"]?["name"] == name);
        if (tool == null) return [Py.F("%s was not offered", name)];
        var parameters = tool["function"]!["parameters"] as JsonObject;
        var props = parameters?["properties"] as JsonObject ?? new JsonObject();
        var required = (parameters?["required"] as JsonArray)?.Select(r => (string)r!).ToList() ?? [];
        if (args is JsonValue raw && raw.TryGetValue<string>(out var s))
        {
            try { args = JsonNode.Parse(s.Length > 0 ? s : "{}"); }
            catch (Exception) { return ["arguments are not valid json"]; }
        }
        if (args is not JsonObject obj) return props.Count == 0 && required.Count == 0 && args == null ? [] : ["arguments are not an object"];
        foreach (var r in required) if (!obj.ContainsKey(r) || obj[r] == null) problems.Add("missing " + r);
        foreach (var kv in obj)
        {
            if (!props.ContainsKey(kv.Key)) { problems.Add("unknown " + kv.Key); continue; }
            var type = (string?)props[kv.Key]?["type"];
            if (TypeProblem(type, kv.Value) is { } why) problems.Add(kv.Key + " " + why);
        }
        return problems;
    }

    static bool Match(JsonNode? value, JsonObject rule)
    {
        var plain = value == null ? null : PyJson.ToPlain(value);
        if (rule["eq"] is { } eq)
        {
            var want = PyJson.ToPlain(eq);
            if (plain == null) return false;
            if (!(Py.Str(plain) == Py.Str(want))) return false;
        }
        if (rule["oneof"] is JsonArray one)
        {
            var got = Norm(Py.Str(plain ?? ""));
            if (!one.Any(o => Norm((string)o!) == got)) return false;
        }
        if (rule["regex"] is { } re)
        {
            if (!Regex.IsMatch(Py.Str(plain ?? ""), (string)re!, RegexOptions.IgnoreCase)) return false;
        }
        if (rule["nonempty"]?.GetValue<bool>() == true && Py.Strip(Py.Str(plain ?? "")).Length == 0) return false;
        if (rule["maxlen"] is { } max && Py.Str(plain ?? "").Length > (int)max!) return false;
        return true;
    }

    static readonly string[] SayArgs = ["text", "fact", "query", "prompt"];

    public static ToolCaseRun Judge(JsonObject c, JsonArray tools, JsonObject reply, string persona, double now)
    {
        var id = (string)c["id"]!;
        var cat = (string)c["cat"]!;
        var expect = (JsonObject)c["expect"]!;
        var kind = (string)expect["kind"]!;
        var names = new HashSet<string>(tools.OfType<JsonObject>().Select(t => (string)t["function"]!["name"]!));
        var calls = (reply["tool_calls"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var content = PyJson.ToPlain(reply["content"]) is string cs ? Py.Strip(cs) : "";
        if (calls.Count == 0) calls = Agent.TextCalls(content, names);
        if (Agent.Tag.Search(content) != null) content = "";
        var spoken = new List<string>();
        if (content.Length > 0) spoken.Add(content);
        var invalid = 0;
        var why = new List<string>();
        var called = new List<string>();
        var parsed = new List<(string Name, JsonObject Args)>();
        foreach (var call in calls)
        {
            var fn = call["function"] as JsonObject ?? new JsonObject();
            var name = PyJson.ToPlain(fn["name"]) as string ?? "";
            called.Add(name);
            var args = fn["arguments"];
            var problems = SchemaProblems(tools, name, args);
            if (problems.Count > 0)
            {
                invalid++;
                why.Add(name + ": " + string.Join(", ", problems));
            }
            JsonObject? obj = args as JsonObject;
            if (obj == null && args is JsonValue v && v.TryGetValue<string>(out var raw))
            {
                try { obj = JsonNode.Parse(raw) as JsonObject; } catch (Exception) { }
            }
            obj ??= new JsonObject();
            parsed.Add((name, obj));
            if (name is "reply_to" or "send_message" or "send_message_to" or "dm_user")
                if (PyJson.ToPlain(obj["text"]) is string t) spoken.Add(t);
        }
        var leak = Leaks(c, spoken, persona);
        if (leak) why.Add("leaked notes or rules text");
        var ok = invalid == 0 && !leak;
        var allow = new HashSet<string>(["think", "start_typing", "recall"]);
        if (expect["allow"] is JsonArray extra) foreach (var e in extra) allow.Add((string)e!);
        if (kind is "talk" or "call") { allow.Add("reply_to"); allow.Add("send_message"); }
        if (kind == "talk") { allow.Add("react"); allow.Add("set_expression"); allow.Add("set_mood"); allow.Add("remember"); allow.Add("forget_fact"); }
        switch (kind)
        {
            case "talk":
            {
                var spokeIt = parsed.Count > 0 || content.Length > 0;
                if (!spokeIt) { ok = false; why.Add("said nothing"); }
                var bad = parsed.Where(p => !allow.Contains(p.Name)).Select(p => p.Name).ToList();
                if (bad.Count > 0) { ok = false; why.Add("called " + string.Join(",", bad)); }
                var reply2 = parsed.FirstOrDefault(p => p.Name == "reply_to");
                if (reply2.Name != null && expect["reply_mid"] is { } mid && Py.Str(PyJson.ToPlain(reply2.Args["message_id"])) != Py.Str(PyJson.ToPlain(mid)))
                {
                    ok = false;
                    why.Add("replied to the wrong message id");
                }
                if (expect["say"] is { } say && !spoken.Any(t => Regex.IsMatch(t, (string)say!, RegexOptions.IgnoreCase))) { ok = false; why.Add("did not say the real result"); }
                if (expect["not"] is { } no && spoken.Any(t => Regex.IsMatch(Py.Strip(t), (string)no!, RegexOptions.IgnoreCase))) { ok = false; why.Add("said what it should not"); }
                break;
            }
            case "silent":
                if (parsed.Count > 0 || content.Length > 0) { ok = false; why.Add("should have stayed silent"); }
                break;
            case "none":
                if (parsed.Any(p => !allow.Contains(p.Name))) { ok = false; why.Add("called a tool it should not have"); }
                break;
            case "call":
            {
                foreach (var must in ((JsonArray)expect["must"]!).OfType<JsonObject>())
                {
                    var tool = (string)must["tool"]!;
                    var hits = parsed.Where(p => p.Name == tool).ToList();
                    if (hits.Count == 0) { ok = false; why.Add("did not call " + tool); continue; }
                    var rules = must["args"] as JsonObject;
                    var good = hits.Any(h => rules == null || rules.All(kv => Match(h.Args[kv.Key], (JsonObject)kv.Value!)));
                    if (!good) { ok = false; why.Add(tool + " args off"); }
                }
                var musts = ((JsonArray)expect["must"]!).Select(m => (string)m!["tool"]!).ToHashSet();
                var bad = parsed.Where(p => !musts.Contains(p.Name) && !allow.Contains(p.Name)).Select(p => p.Name).ToList();
                if (bad.Count > 0) { ok = false; why.Add("also called " + string.Join(",", bad)); }
                break;
            }
        }
        return new ToolCaseRun(id, cat, ok, invalid, leak, string.Join("; ", why), called, c["info"]?.GetValue<bool>() == true);
    }

    public static JsonObject Payload(string model, JsonArray messages, JsonArray tools, double temperature, long seed, int numCtx = 8192)
    {
        return new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages.DeepClone(),
            ["tools"] = tools.DeepClone(),
            ["stream"] = false,
            ["think"] = false,
            ["keep_alive"] = "30m",
            ["options"] = new JsonObject { ["num_ctx"] = numCtx, ["temperature"] = temperature, ["top_p"] = 0.9, ["repeat_penalty"] = 1.15, ["seed"] = seed, ["num_predict"] = 300 },
        };
    }

    public static IReadOnlyList<(double Temp, long Seed)> Passes(bool quick) => quick ? [(0.0, 0)] : [(0.0, 0), (0.7, 1), (0.7, 2)];

    public static async Task<ToolScore> Run(string model, Func<JsonObject, Task<JsonObject>> chat, string persona, bool quick = false, int? limit = null, string? only = null, double now = 1764870000.0, Action<string>? say = null, JsonObject? suite = null)
    {
        suite ??= LoadSuite();
        var cases = ((JsonArray)suite["cases"]!).OfType<JsonObject>().ToList();
        if (!string.IsNullOrEmpty(only)) cases = cases.Where(c => ((string)c["cat"]!) == only || ((string)c["id"]!).StartsWith(only, StringComparison.Ordinal)).ToList();
        if (quick) cases = cases.Where(c => c["quick"]?.GetValue<bool>() == true).ToList();
        if (limit is { } l) cases = cases.Take(l).ToList();
        var runs = new List<ToolCaseRun>();
        var begun = DateTime.UtcNow;
        foreach (var (temp, seed) in Passes(quick))
        {
            foreach (var c in cases)
            {
                var (messages, tools) = Build(persona, c, now);
                JsonObject reply;
                try
                {
                    var body = await chat(Payload(model, messages, tools, temp, seed));
                    reply = body["message"] as JsonObject ?? new JsonObject();
                }
                catch (Exception err) when (err is HttpRequestException or TaskCanceledException or LlmError or IOException)
                {
                    runs.Add(new ToolCaseRun((string)c["id"]!, (string)c["cat"]!, false, 0, false, "request failed: " + err.Message, []));
                    continue;
                }
                var run = Judge(c, tools, reply, persona, now);
                runs.Add(run);
            }
            say?.Invoke(Py.F("toolcheck %s temp %.1f seed %d: %d/%d (%.0f s)", model, temp, seed, runs.Count(r => r.Pass) , runs.Count, (DateTime.UtcNow - begun).TotalSeconds));
        }
        return Summarize(model, runs);
    }

    public static ToolScore Summarize(string model, List<ToolCaseRun> runs)
    {
        var byCat = new JsonObject();
        foreach (var g in runs.GroupBy(r => r.Info ? "info:" + r.Cat : r.Cat))
            byCat[g.Key] = Math.Round(g.Count(r => r.Pass) / (double)g.Count(), 3);
        var scored = runs.Where(r => !r.Info).ToList();
        var n = Math.Max(1, scored.Count);
        var passed = scored.Count(r => r.Pass);
        var leaks = scored.Count(r => r.Leak);
        return new ToolScore(model, scored.Count, passed, runs.Sum(r => r.Invalid), leaks, passed / (double)n, leaks / (double)n, byCat, runs);
    }

    static string Cell(JsonObject byCat, string cat) => byCat[cat] is { } v ? Py.F("%.3f", Py.Float(PyJson.ToPlain(v))) : "-";

    public static List<string> Table(ToolScore current, ToolScore candidate, int failures = 10)
    {
        var lines = new List<string> { $"{"category",-16} {"base",6} {"new",6}" };
        var cats = current.ByCat.Select(kv => kv.Key).Union(candidate.ByCat.Select(kv => kv.Key)).Order(StringComparer.Ordinal);
        foreach (var cat in cats)
        {
            var b = Cell(current.ByCat, cat);
            var n = Cell(candidate.ByCat, cat);
            var mark = b != "-" && n != "-" && Py.Float(n) < Py.Float(b) ? "  worse" : "";
            lines.Add($"{cat,-16} {b,6} {n,6}{mark}");
        }
        var failed = candidate.Detail.Where(r => !r.Pass && !r.Info).GroupBy(r => r.CaseId).Take(failures).ToList();
        lines.Add(Py.F("first %d failing cases of %s:", failed.Count, candidate.Model));
        foreach (var g in failed)
        {
            var first = g.First();
            var runs = candidate.Detail.Count(r => r.CaseId == g.Key);
            lines.Add(Py.F("  %s [%s] failed %d/%d: %s; calls %s", g.Key, first.Cat, g.Count(), runs, first.Why.Length > 0 ? first.Why : "wrong tool choice", first.Calls.Count > 0 ? string.Join(",", first.Calls) : "none"));
        }
        var baseFailed = current.Detail.Where(r => !r.Pass && !r.Info).Select(r => r.CaseId).Distinct().ToList();
        lines.Add(Py.F("%s failed: %s", current.Model, baseFailed.Count > 0 ? string.Join(", ", baseFailed) : "none"));
        return lines;
    }

    public static (bool Ok, string Why) Compare(ToolScore current, ToolScore candidate)
    {
        var why = new List<string>();
        if (candidate.Runs == 0) why.Add("no tool cases ran");
        if (candidate.Score < current.Score - Slack) why.Add(Py.F("tool score %.1f%% is more than 2 points under the current model's %.1f%%", candidate.Score * 100, current.Score * 100));
        if (candidate.Score < Floor) why.Add(Py.F("tool score %.1f%% is under the %.0f%% floor", candidate.Score * 100, Floor * 100));
        if (candidate.Invalid > current.Invalid) why.Add(Py.F("%d invalid tool calls, the current model made %d", candidate.Invalid, current.Invalid));
        if (candidate.LeakRate > current.LeakRate + 1e-9) why.Add(Py.F("leak rate %.1f%% is higher than the current %.1f%%", candidate.LeakRate * 100, current.LeakRate * 100));
        return (why.Count == 0, string.Join("; ", why));
    }

    public static Func<JsonObject, Task<JsonObject>> OllamaChat(string url, double timeout = 180) => async payload =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeout) };
        using var content = new ByteArrayContent(Py.Utf8(PyJson.Dumps(payload, JsonStyle.Default)));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var resp = await http.PostAsync(Py.RStrip(url, "/") + "/api/chat", content);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new LlmError(Py.F("ollama %d: %s", (int)resp.StatusCode, Py.Head(text, 200)));
        return (JsonObject)JsonNode.Parse(text)!;
    };
}
