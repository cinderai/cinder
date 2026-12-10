using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record TouchSeen(double At, string Who, string Part, string Kind);

public static class Touches
{
    public static readonly string[] Parts = ["ear_left", "ear_right", "tail", "head", "cheek_left", "cheek_right", "nose"];
    public static readonly string[] Kinds = ["boop", "pet", "grab", "tickle", "pull"];
    public const double Gap = 0.35;
    public const int PerMinute = 40;
    public const int AllPerMinute = 150;
    public const double FaceGap = 4;
    public const double NoteGap = 60;
    public const double Keep = 300;
    public const string OffKey = "touch_off";

    static readonly object gate = new();
    static readonly Dictionary<string, Queue<double>> byUser = new();
    static readonly Queue<double> all = new();
    static readonly List<TouchSeen> seen = new();
    static double faceAt = -1e9;
    static double noteAt = -1e9;

    public static Memory? Memory { get; set; }
    public static Func<double> Clock { get; set; } = () => Avatar.Bus.Clock();

    static readonly PyRegex junk = Py.Re(@"[\x00-\x1f\x7f<>]");

    public static bool On => Memory?.GetState(OffKey) != "1";

    public static void Switch(bool on) => Memory?.SetState(OffKey, on ? "0" : "1");

    static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)v! : null;

    public static string Who(object? raw) => Py.Head(junk.Sub("", Py.Str(raw ?? "")).Trim(), 32);

    public static JsonObject? Clean(JsonObject ev, long t)
    {
        var part = Text(ev["part"]);
        var kind = Text(ev["kind"]);
        if (part == null || kind == null || !Parts.Contains(part) || !Kinds.Contains(kind)) return null;
        var output = new JsonObject { ["t"] = t, ["type"] = "touch", ["part"] = part, ["kind"] = kind, ["who"] = Who(Text(ev["who"])) };
        var raw = ev["a"] == null ? null : PyJson.ToPlain(ev["a"]);
        if (raw is long or double) output["a"] = Py.Round(Math.Max(-1, Math.Min(1, Py.Float(raw))), 2);
        return output;
    }

    public static string Face(string part, string kind) => kind switch
    {
        "boop" => "surprised",
        "pet" => "happy",
        "tickle" => "laugh",
        "grab" or "pull" => part == "tail" ? "surprised" : "annoyed",
        _ => "neutral",
    };

    static bool Room(Queue<double> q, double now, int cap, double gap)
    {
        while (q.Count > 0 && now - q.Peek() > 60) q.Dequeue();
        if (q.Count >= cap) return false;
        if (gap > 0 && q.Count > 0 && now - q.Last() < gap) return false;
        return true;
    }

    public static string? Poke(string user, string? part, string? kind, double a = 0, AvatarBus? bus = null, string? key = null)
    {
        bus ??= Avatar.Bus;
        if (part == null || kind == null || !Parts.Contains(part) || !Kinds.Contains(kind)) return "bad";
        if (!On) return "off";
        var who = Who(user);
        bool face;
        lock (gate)
        {
            var now = Clock();
            var id = key ?? who;
            if (!byUser.TryGetValue(id, out var mine)) byUser[id] = mine = new Queue<double>();
            if (!Room(mine, now, PerMinute, kind == "tickle" ? 0 : Gap) || !Room(all, now, AllPerMinute, 0)) return "slow";
            mine.Enqueue(now);
            all.Enqueue(now);
            seen.Add(new TouchSeen(now, who, part, kind));
            seen.RemoveAll(s => now - s.At > Keep);
            if (byUser.Count > 200) foreach (var k in byUser.Where(p => p.Value.Count == 0 || now - p.Value.Last() > 60).Select(p => p.Key).ToList()) byUser.Remove(k);
            face = now - faceAt >= FaceGap && now >= bus.Until;
            if (face) faceAt = now;
        }
        bus.Publish(new JsonObject { ["type"] = "touch", ["part"] = part, ["kind"] = kind, ["who"] = who, ["a"] = Math.Max(-1, Math.Min(1, a)) });
        if (face) Avatar.Express(Face(part, kind), 2.5, bus);
        return null;
    }

    static string Say(string part, string kind) => (kind, part) switch
    {
        ("boop", "nose") => "booped your nose",
        ("boop", _) when part.StartsWith("cheek") => "poked your cheek",
        ("boop", "head") => "bonked your head",
        ("pet", _) => "pet your head",
        ("tickle", _) => "tickled you",
        ("grab" or "pull", "tail") => "grabbed your tail",
        ("grab" or "pull", _) => "tugged your ear",
        _ => "poked you",
    };

    public static List<string> Note(double? when = null)
    {
        lock (gate)
        {
            var now = when ?? Clock();
            seen.RemoveAll(s => now - s.At > Keep);
            var fresh = seen.Where(s => s.At > noteAt).ToList();
            if (fresh.Count == 0 || now - noteAt < NoteGap) return [];
            noteAt = now;
            var parts = fresh.GroupBy(s => (s.Who, Say(s.Part, s.Kind))).Take(4)
                .Select(g => Py.F("%s %s%s", g.Key.Who.Length > 0 ? g.Key.Who : "someone", g.Key.Item2, g.Count() > 1 ? Py.F(" (%d times)", g.Count()) : ""));
            return [Py.F("On your Activity face cam just now: %s. You felt it on your avatar. React only if it fits the chat, a short cute or annoyed line, never every time.", string.Join(", ", parts))];
        }
    }

    public static void Reset()
    {
        lock (gate)
        {
            byUser.Clear();
            all.Clear();
            seen.Clear();
            faceAt = -1e9;
            noteAt = -1e9;
        }
    }
}
