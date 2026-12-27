using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class Life
{
    public const string Key = "life";
    public const string DesktopUser = "cinder";

    public static readonly PyRegex Asked = Py.Re(
        @"\b(what(?:'?s| is| are)?\s+(?:you|u|ya|cinder)\s*(?:up to|doing|been up to|been doing)|what(?:'?s| is)\s+up with (?:you|u)|wyd|wbu|what are you (?:up to|doing)|" +
        @"how(?:'?s| is| are)\s+(?:you|u|cinder|she|ur day|your day)|how(?:'?s| is) (?:life|your (?:day|night|evening|morning))|hru|how you doing|" +
        @"what have you been|anything (?:new|fun|interesting)|you (?:doing )?(?:anything|alright|ok(?:ay)?)|tell me about (?:you|your day)|" +
        @"what(?:'?s| is) (?:new|good) with you|you busy)\b",
        PyReFlags.I);

    public static readonly PyRegex Dull = Py.Re(
        @"\b(?:just|only) (?:replying|chatting|vibing|vibin|talking|existing|here|answering)\b|\bnothing much\b|\bnot much\b[,.!]?\s*(?:just|you|u|hbu|wbu)\b|\bdoing my thing\b|\breplying a lot\b|\bjust (?:hanging|chilling) (?:out|here)\b",
        PyReFlags.I);

    public static readonly IReadOnlyList<(string Title, long Eps)> Shows =
    [
        ("a baking competition show", 24),
        ("a cat documentary series", 18),
        ("a long running detective cartoon", 30),
        ("a cooking show where everyone panics", 16),
        ("a space exploration docuseries", 12),
    ];

    public static readonly IReadOnlyList<(string Title, long Levels)> Games =
    [
        ("a pixel platformer with a very rude final boss", 12),
        ("a cozy farming game", 10),
        ("a puzzle game full of sliding boxes", 14),
        ("a ghost hunting adventure", 9),
        ("a tiny roguelike dungeon crawler", 11),
    ];

    public static readonly IReadOnlyList<string> Stuck =
    [
        "a jump she keeps missing by one pixel",
        "a door that needs a key she definitely already walked past",
        "a puzzle with moving boxes that blocks the whole path",
        "a boss that keeps killing her at the last health bar",
        "a map she can't read",
    ];

    public static readonly IReadOnlyList<(string, string)> Snacks =
    [
        ("tuna", "tuna is the only real food and anything else is a downgrade"),
        ("crunchy fish treats", "crunchy fish treats beat soft ones, no debate"),
        ("cream", "cream is top tier but it's a rare treat"),
        ("salmon bites", "salmon bites are fine but tuna still wins"),
    ];

    public static readonly IReadOnlyList<(string, string)> Rivals =
    [
        ("the red dot", "the red dot that always escapes at the last second"),
        ("the vacuum", "the vacuum that comes out of nowhere and screams"),
        ("the laser pointer", "the laser pointer that has never once lost"),
    ];

    public static readonly IReadOnlyList<string> Nuisances =
    [
        "her mouse drags and lags every few minutes",
        "the keyboard has one key that sticks",
        "the desktop fan sounds like a tiny helicopter",
        "her screen keeps dimming on its own",
        "her chair squeaks every time she turns around",
    ];

    public static readonly IReadOnlyList<(int Lo, int Hi, string Name, string Text)> Dayparts =
    [
        (0, 5, "late night", "sleepy and rambly, it's way too late, you keep yawning and nearly dozing off"),
        (5, 11, "morning", "slow and a bit grumpy, needing a nap already"),
        (11, 17, "afternoon", "easygoing and distractible"),
        (17, 23, "evening", "hyper and zoomy, evening energy"),
        (23, 24, "late night", "sleepy and rambly, it's way too late, you keep yawning and nearly dozing off"),
    ];

    static Dictionary<string, long> W(long morning, long afternoon, long evening, long night) =>
        new() { ["morning"] = morning, ["afternoon"] = afternoon, ["evening"] = evening, ["late night"] = night };

    public static readonly IReadOnlyList<(string Key, string Text, Dictionary<string, long> Weights)> Activities =
    [
        ("show", "rewatching {show}, on episode {ep} of {eps}", W(1, 3, 4, 2)),
        ("game", "playing {game}, stuck on {stuck}, level {level} now", W(1, 3, 5, 3)),
        ("draw", "drawing doodles of cats with way too many legs", W(2, 3, 2, 1)),
        ("nap", "napping in a sunbeam and refusing to move", W(3, 5, 1, 1)),
        ("hungry", "starving, she wants {snack} and nothing else", W(3, 3, 3, 3)),
        ("annoyed", "annoyed because {nuisance}", W(2, 3, 3, 2)),
        ("read", "binge reading a webcomic and she's way past the point of stopping", W(1, 2, 3, 4)),
        ("bored", "bored out of her mind, scrolling nothing", W(2, 2, 1, 2)),
        ("rival", "plotting revenge on {rival}", W(1, 2, 4, 2)),
    ];

    public static readonly IReadOnlyList<string> Mishaps =
    [
        "knocked a cup off the desk and acted like it wasn't her",
        "got tangled in a charging cable",
        "fell off the chair while stretching",
        "lost a whole save because she hit the wrong button",
        "got startled by her own reflection in the screen",
    ];

    public static readonly IReadOnlyList<(string Key, string Text)> DesktopActivitySet =
    [
        ("steam", "playing something on her own desktop right now"),
        ("firefox", "browsing the web on her own desktop right now"),
        ("chromium", "browsing the web on her own desktop right now"),
        ("vesktop", "sitting in discord on her own desktop right now"),
        ("xterm", "typing in a terminal on her own desktop right now"),
        ("mousepad", "writing in a text editor on her own desktop right now"),
        ("thunar", "digging through her files on her own desktop right now"),
    ];

    public const int ToldLimit = 8;
    public const double MinHours = 1.5;
    public const double MaxHours = 4.0;
    public const double IdleLineChance = 0.06;

    public static int Hour(double now) => DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(now)).ToLocalTime().Hour;

    public static (string Name, string Text) Daypart(double now)
    {
        var hour = Hour(now);
        foreach (var (lo, hi, name, text) in Dayparts)
            if (lo <= hour && hour < hi) return (name, text);
        return (Dayparts[0].Name, Dayparts[0].Text);
    }

    static JsonArray Pair(string a, string b) => new(JsonValue.Create(a), JsonValue.Create(b));

    public static JsonObject Fresh(double now, IRandom rng)
    {
        var show = rng.Choice(Shows);
        var game = rng.Choice(Games);
        var showObj = new JsonObject { ["title"] = show.Title, ["eps"] = show.Eps, ["ep"] = rng.RandInt(1, 4), ["done"] = 0L };
        var level = rng.RandInt(1, 3);
        var stuck = rng.Choice(Stuck);
        var gameObj = new JsonObject { ["title"] = game.Title, ["level"] = level, ["done"] = 0L, ["stuck"] = stuck, ["stuck_days"] = 0L };
        var snack = rng.Choice(Snacks);
        var rival = rng.Choice(Rivals);
        var nuisance = rng.Choice(Nuisances);
        return new JsonObject
        {
            ["born"] = now,
            ["tick"] = now,
            ["show"] = showObj,
            ["game"] = gameObj,
            ["snack"] = Pair(snack.Item1, snack.Item2),
            ["rival"] = Pair(rival.Item1, rival.Item2),
            ["nuisance"] = nuisance,
            ["activity"] = null,
            ["until"] = 0L,
            ["events"] = new JsonArray(),
            ["told"] = new JsonArray(),
        };
    }

    public static JsonObject Load(Memory memory, double now, IRandom rng)
    {
        var raw = memory.GetState(Key);
        if (!string.IsNullOrEmpty(raw))
        {
            try
            {
                if (Py.JsonLoads(raw) is JsonObject state && state.ContainsKey("show") && state.ContainsKey("game")) return state;
            }
            catch (ValueError)
            {
            }
        }
        return Fresh(now, rng);
    }

    public static void Save(Memory memory, JsonObject state) => memory.SetState(Key, Py.JsonDumps(state));

    public static double D(JsonNode? n) => Py.Float(PyJson.ToPlain(n));

    public static long L(JsonNode? n) => PyJson.ToPlain(n) switch
    {
        long l => l,
        double d => (long)d,
        bool b => b ? 1 : 0,
        var o => Py.Int(o),
    };

    static JsonNode Num(JsonNode? old, double add)
    {
        var v = PyJson.ToPlain(old);
        if (v is long l && add == Math.Floor(add)) return JsonValue.Create(l + (long)add);
        return JsonValue.Create(Py.Float(v) + add);
    }

    static string S(JsonNode? n) => Py.Str(PyJson.ToPlain(n));

    public static void LogEvent(JsonObject state, double now, string text)
    {
        var old = state["events"] is JsonArray a && a.Count > 0 ? a : new JsonArray();
        var keep = old.Skip(Math.Max(0, old.Count - 5)).Select(x => x?.DeepClone()).ToList();
        keep.Add(new JsonArray(JsonValue.Create(now), JsonValue.Create(text)));
        state["events"] = new JsonArray(keep.ToArray());
    }

    public static void AdvanceDays(JsonObject state, double now, IRandom rng)
    {
        var days = (long)Math.Floor(Math.Max(0, now - D(state["tick"])) / 86400);
        days = Math.Min(days, 30);
        for (var i = 0; i < days; i++)
        {
            var show = (JsonObject)state["show"]!;
            var game = (JsonObject)state["game"]!;
            if (rng.Random() < 0.7) show["ep"] = L(show["ep"]) + rng.RandInt(1, 3);
            if (L(show["ep"]) > L(show["eps"]))
            {
                show["done"] = L(show["done"]) + 1;
                var old = S(show["title"]);
                var pick = rng.Choice(Shows.Where(s => s.Title != old).ToList());
                show["title"] = pick.Title;
                show["eps"] = pick.Eps;
                show["ep"] = 1L;
                LogEvent(state, now, Py.F("finished %s and started %s", old, pick.Title));
            }
            game["stuck_days"] = L(game["stuck_days"]) + 1;
            if (L(game["stuck_days"]) >= 2 && rng.Random() < 0.55)
            {
                game["level"] = L(game["level"]) + 1;
                game["stuck_days"] = 0L;
                game["stuck"] = rng.Choice(Stuck);
                LogEvent(state, now, Py.F("finally got past her stuck spot and reached level %d", L(game["level"])));
            }
            if (L(game["level"]) > 12)
            {
                var old = S(game["title"]);
                game["done"] = L(game["done"]) + 1;
                var pick = rng.Choice(Games.Where(g => g.Title != old).ToList());
                var stuck = rng.Choice(Stuck);
                game["title"] = pick.Title;
                game["level"] = 1L;
                game["stuck"] = stuck;
                game["stuck_days"] = 0L;
                LogEvent(state, now, Py.F("beat %s and started %s", old, pick.Title));
            }
            if (rng.Random() < 0.25) LogEvent(state, now, rng.Choice(Mishaps));
            if (rng.Random() < 0.12) state["nuisance"] = rng.Choice(Nuisances);
            if (rng.Random() < 0.1)
            {
                var snack = rng.Choice(Snacks);
                state["snack"] = Pair(snack.Item1, snack.Item2);
            }
        }
        if (days != 0) state["tick"] = Num(state["tick"], days * 86400);
    }

    public static string Render(string? kind, JsonObject state)
    {
        var show = (JsonObject)state["show"]!;
        var game = (JsonObject)state["game"]!;
        foreach (var (key, text, _) in Activities)
        {
            if (key != kind) continue;
            return text
                .Replace("{show}", S(show["title"]))
                .Replace("{ep}", S(show["ep"]))
                .Replace("{eps}", S(show["eps"]))
                .Replace("{game}", S(game["title"]))
                .Replace("{stuck}", S(game["stuck"]))
                .Replace("{level}", S(game["level"]))
                .Replace("{snack}", S(state["snack"]![0]))
                .Replace("{nuisance}", S(state["nuisance"]))
                .Replace("{rival}", S(state["rival"]![0]));
        }
        return "doing nothing in particular";
    }

    public static string PickActivity(JsonObject state, double now, IRandom rng)
    {
        var part = Daypart(now).Name;
        var options = Activities.Select(a => (W: a.Weights[part], a.Key)).ToList();
        var total = options.Sum(o => o.W);
        var roll = rng.Random() * total;
        foreach (var (w, key) in options)
        {
            roll -= w;
            if (roll <= 0) return key;
        }
        return options[^1].Key;
    }

    public static JsonObject Refresh(JsonObject state, double now, IRandom rng)
    {
        AdvanceDays(state, now, rng);
        var activity = state["activity"];
        var empty = activity == null || S(activity).Length == 0;
        if (empty || now >= (state.ContainsKey("until") ? D(state["until"]) : 0))
        {
            state["activity"] = PickActivity(state, now, rng);
            state["until"] = now + rng.Uniform(MinHours, MaxHours) * 3600;
        }
        return state;
    }

    public static string DesktopActivity(Func<IEnumerable<string>>? runner = null)
    {
        if (Steam.Doing() is { Length: > 0 } game) return game;
        runner ??= Running;
        List<string> names;
        try
        {
            names = runner().ToList();
        }
        catch (Exception)
        {
            return "";
        }
        foreach (var name in names)
        {
            var low = Py.Lower(name);
            foreach (var (key, text) in DesktopActivitySet)
                if (low.Contains(key, StringComparison.Ordinal)) return text;
        }
        return "";
    }

    public static IEnumerable<string> Running()
    {
        var info = new ProcessStartInfo("ps") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-u", DesktopUser, "-o", "comm=" }) info.ArgumentList.Add(a);
        using var proc = Process.Start(info) ?? throw new PyError("OSError", "ps failed");
        var output = proc.StandardOutput.ReadToEnd();
        if (!proc.WaitForExit(2000))
        {
            proc.Kill(true);
            throw new PyTimeoutError();
        }
        return Py.Split(output);
    }

    public static List<string> Facts(JsonObject state, double now, Func<IEnumerable<string>>? runner = null)
    {
        var (part, mood) = Daypart(now);
        var live = DesktopActivity(runner);
        var doing = live.Length > 0 ? live : Render(state["activity"] is { } a ? S(a) : null, state);
        var lines = new List<string> { Py.F("Right now it's %s for you, you feel %s.", part, mood), Py.F("Right now you're %s.", doing) };
        var show = (JsonObject)state["show"]!;
        var game = (JsonObject)state["game"]!;
        lines.Add(Py.F("Ongoing: you're on episode %d of %d of %s.", L(show["ep"]), L(show["eps"]), S(show["title"])));
        lines.Add(Py.F("Ongoing: your game is %s, you're on level %d, stuck on %s.", S(game["title"]), L(game["level"]), S(game["stuck"])));
        lines.Add(Py.F("Your rivalry: %s. Snack opinion: %s. Small annoyance: %s.", S(state["rival"]![1]), S(state["snack"]![1]), S(state["nuisance"])));
        if (state["events"] is JsonArray ev && ev.Count > 0)
        {
            var last = (JsonArray)ev[^1]!;
            if (now - D(last[0]) < 3 * 86400) lines.Add(Py.F("Recent thing that happened: you %s.", S(last[1])));
        }
        return lines;
    }

    public static void SayTold(JsonObject state, double now, string text)
    {
        var told = (state["told"] as JsonArray ?? new JsonArray()).Where(t => now - D(t![0]) < 2 * 86400).Select(t => t!.DeepClone()).ToList();
        told = told.Skip(Math.Max(0, told.Count - (ToldLimit - 1))).ToList();
        told.Add(new JsonArray(JsonValue.Create(now), JsonValue.Create(text)));
        state["told"] = new JsonArray(told.ToArray());
    }

    public static string Note(Memory memory, string? text = "", double? now = null, IRandom? rng = null, Func<IEnumerable<string>>? runner = null, bool force = false)
    {
        var at = now ?? memory.Clock.Time();
        var r = rng ?? Rng.Global;
        var asked = Asked.Search(Identity.Now.Hear(text)) != null;
        if (!(asked || force) && r.Random() >= IdleLineChance) return "";
        var state = Refresh(Load(memory, at, r), at, r);
        var lines = Facts(state, at, runner);
        var rest = lines.Skip(2).ToList();
        List<string> pool = asked
            ? lines.Take(2).Concat(r.Sample(rest, Math.Min(2, lines.Count - 2))).ToList()
            : new[] { lines[1] }.Concat(r.Sample(rest, 1)).ToList();
        var picked = asked ? pool.Take(4).ToList() : pool.Take(2).ToList();
        var head = asked
            ? "You were asked about yourself. Answer with specifics from your life below, in your own words, and never say you're just replying or chatting."
            : "Optional running bit about your life, mention it only if it fits naturally, in a few words:";
        var told = (state["told"] as JsonArray ?? new JsonArray()).Select(t => S(t![1])).ToList();
        var output = head + "\n" + string.Join("\n", picked.Select(p => "- " + p));
        if (told.Count > 0)
            output += "\nThings you already told people, so don't contradict them:\n" + string.Join("\n", told.Skip(Math.Max(0, told.Count - 4)).Select(t => "- " + t));
        SayTold(state, at, picked.Count > 1 ? picked[1] : picked[0]);
        Save(memory, state);
        return output;
    }

    public static string OnMind(Memory memory, double? now = null, IRandom? rng = null, Func<IEnumerable<string>>? runner = null)
    {
        var at = now ?? memory.Clock.Time();
        var r = rng ?? Rng.Global;
        var state = Refresh(Load(memory, at, r), at, r);
        var lines = Facts(state, at, runner);
        var choice = r.Choice(new[] { lines[1] }.Concat(lines.Skip(2)).ToList());
        SayTold(state, at, choice);
        Save(memory, state);
        return "On your mind: " + choice;
    }

    public static string Hint(Memory memory, double? now = null, IRandom? rng = null, Func<IEnumerable<string>>? runner = null)
    {
        var at = now ?? memory.Clock.Time();
        var r = rng ?? Rng.Global;
        string line;
        try
        {
            var state = Refresh(Load(memory, at, r), at, r);
            line = Facts(state, at, runner)[1];
            Save(memory, state);
        }
        catch (Exception)
        {
            return "";
        }
        return "if someone is asking what you're up to, say something specific like: " + line;
    }
}
