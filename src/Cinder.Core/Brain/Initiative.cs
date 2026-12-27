using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class Initiative
{
    static double Env(string name, double fallback)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(raw)) return fallback;
        try
        {
            return Py.ParseFloat(raw);
        }
        catch (ValueError)
        {
            return fallback;
        }
    }

    public static double Tick { get; set; } = Env("INITIATIVE_TICK", 10);

    public static Row Defaults { get; set; } = new()
    {
        ["base"] = Env("INITIATIVE_BASE", 0.004),
        ["max_p"] = Env("INITIATIVE_MAX_P", 0.12),
        ["gap"] = Env("INITIATIVE_GAP", 40),
        ["per_hour"] = Env("INITIATIVE_PER_HOUR", 3),
        ["backoff"] = Env("INITIATIVE_BACKOFF", 600),
        ["replies"] = Env("TALK_REPLIES", 4),
        ["react"] = Env("TALK_REACT", 0.3),
        ["quiet_secs"] = Env("TALK_QUIET_SECS", 7200),
        ["join_p"] = Env("INITIATIVE_JOIN_P", 0.02),
        ["join_hours"] = Env("INITIATIVE_JOIN_HOURS", 3),
        ["crowd_secs"] = Env("INITIATIVE_CROWD_SECS", 180),
        ["hello_p"] = Env("INITIATIVE_HELLO_P", 0.3),
        ["greet_p"] = Env("INITIATIVE_GREET_P", 0.2),
        ["voice_p"] = Env("INITIATIVE_VOICE_P", 0.01),
        ["voice_gap"] = Env("INITIATIVE_VOICE_GAP", 300),
        ["voice_per_hour"] = Env("INITIATIVE_VOICE_PER_HOUR", 6),
        ["chime_x"] = Env("INITIATIVE_CHIME_X", 8),
        ["chime_max_p"] = Env("INITIATIVE_CHIME_MAX_P", 0.30),
        ["chime_gap"] = Env("INITIATIVE_CHIME_GAP", 420),
        ["chime_per_hour"] = Env("INITIATIVE_CHIME_PER_HOUR", 4),
    };

    public static readonly OrderedDictionary<string, Row> Presets = new()
    {
        ["quiet"] = new Row { ["base_x"] = 0.3, ["gap"] = 90L },
        ["normal"] = new Row(),
        ["chatty"] = new Row { ["base_x"] = 2.5, ["gap"] = 15L, ["per_hour"] = 8L },
    };

    public static readonly OrderedDictionary<string, (object Low, object High)> Bounds = new()
    {
        ["per_hour"] = (0L, 12L),
        ["gap"] = (5L, 240L),
        ["replies"] = (0L, 10L),
        ["react"] = (0.0, 1.0),
    };

    public static readonly Dictionary<string, double> MoodXSet = new() { ["hyper"] = 1.8, ["chaotic"] = 1.8, ["smug"] = 1.3, ["sassy"] = 1.3, ["sleepy"] = 0.3, ["soft"] = 1.0, ["curious"] = 1.0 };
    public static readonly IReadOnlyList<string> Kinds = ["start", "chime", "reply", "join", "hello", "greet", "voice", "leave", "quiet"];

    public const string Table = """

CREATE TABLE IF NOT EXISTS initiative_log (
    id INTEGER PRIMARY KEY,
    ts REAL NOT NULL,
    kind TEXT NOT NULL,
    channel_id INTEGER NOT NULL,
    ok INTEGER NOT NULL,
    reason TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS initiative_log_ts ON initiative_log(ts);

""";

    public static string MaintenanceFile { get; set; } = Environment.GetEnvironmentVariable("MAINTENANCE_FILE") is { Length: > 0 } file ? file : "/srv/cinder/maintenance";
    public static readonly PyRegex SkipNames = Py.Re(@"start|verify|welcome|rules|announce|log|nsfw|mod|admin|staff|bot|feedback|suggest|ticket", PyReFlags.I);
    public static HashSet<long> SkipIds { get; set; } = Py.Re(@"\d+").FindAllStrings(Environment.GetEnvironmentVariable("INITIATIVE_SKIP") ?? "").Select(x => Py.ParseInt(x)).ToHashSet();

    public static readonly PyRegex Question = Py.Re(@"\?\s*$|^\W*(?:anyone|anybody|does\s+any|who\s+(?:wants|else|here)|what\s+(?:do|should)\s+(?:we|yall|you\s+guys)|should\s+i|guys)\b", PyReFlags.I);
    public static readonly PyRegex Laugh = Py.Re(@"\b(?:lo+l+|lmf?a+o+|ha(?:ha)+h?|rofl|xd+|dead|crying)\b|[\U0001F602\U0001F923\U0001F480]", PyReFlags.I);
    public static readonly PyRegex Emoji = Py.Re("[\U0001F000-\U0001FAFF☀-➿]");
    public static readonly PyRegex Hot = Py.Re(@"\b(?:hot\s+take|unpopular\s+opinion|breaking|news|just\s+(?:announced|dropped|came\s+out|leaked)|did\s+(?:you|u|yall|anyone)\s+(?:see|hear)|apparently|guess\s+what|wait\s+what)\b", PyReFlags.I);
    public static readonly PyRegex Vent = Py.Re(@"\b(sad|depressed|depressing|vent\w*|crying\s+(?:rn|so)|lonely|anxious|anxiety|panic\w*|hate\s+my\s+life|my\s+life\s+sucks|breakup|broke\s+up|funeral|died|passed\s+away|grief|kms|kill\s*my\s*self|suicid\w*|self\s*harm|wanna\s+die|want\s+to\s+die|end\s+it\s+all|unalive\w*|hurt\s+my\s*self)\b", PyReFlags.I);
    public static readonly PyRegex At = Py.Re(@"@\w");
    public static readonly PyRegex Take = Py.Re(@"\b(?:fav\w*|favou?rite\w*|best|worst|goat|rank\w*|tier\s*list|overrated|underrated|mid|prefer\w*|would\s+(?:you|u)\s+rather|vs\.?|versus|better\s+than|hot\s+take|unpopular\s+opinion|debate|controversial|" +
        @"food|pizza|sushi|ramen|burgers?|tacos?|pasta|snacks?|candy|chocolate|fries|tuna|games?|gaming|anime|manga|cats?|kittens?|music|songs?|albums?|bands?|movies?|shows?)\b|\bor\b.{1,30}\?", PyReFlags.I);
    public static readonly PyRegex Word = Py.Re(@"[a-z']{5,}");
    public static readonly HashSet<string> Dull = new(StringComparer.Ordinal) { "about", "their", "there", "would", "could", "should", "really", "always", "never", "people", "thing", "things", "cinder", "running", "being", "after", "where", "which", "while", "joke", "jokes" };

    public const string ChimeAsk = "People here are talking about something you have a real opinion on. Jump in with YOUR OWN specific take: " +
        "pick a side, name your actual favorite, give a reason or a joke. Never just agree or say both are good. " +
        "One short line, like a friend butting in. Nothing sexual or mean, never @everyone or roles. " +
        "If you truly have nothing to add, answer with just SKIP.";
    public const string Starter = "Nobody pinged you. You decided on your own to say something in this channel. Look at what was just said. " +
        "Either comment on it, ask someone a question, or share a random thought or one of your running jokes. " +
        "One short line like a friend typing on their phone, no emoji spam, never @everyone or roles, nothing sexual or mean, " +
        "don't bring up private things about anyone, don't repeat something you already said. " +
        "If there is nothing worth saying, answer with just SKIP.";
    public const string VoiceStarter = "You're sitting in a voice call with friends and there's a little pause. Nobody asked you anything. " +
        "If there's a natural thing to say, a reaction, a question to the room or a quick joke about what was just said, say it in one short spoken sentence, no emoji or links. " +
        "Otherwise answer with just SKIP.";
    public static readonly IReadOnlyList<string> Hellos = ["hey, mind if i hang out", "hi chat, just lurking", "sup, what are we doing", "hey hey, i'm here", "yo, don't mind me"];
    public static readonly IReadOnlyList<string> Greets = ["hey {name}", "oh hi {name}", "{name}! hey", "sup {name}", "welcome back {name}"];


    public static double Clamp(double value, double low, double high)
    {
        var m = high < value ? high : value;
        return low > m ? low : m;
    }

    public static double K(Row knobs, string key) => Py.Float(knobs[key]);

    static readonly string[] mapKinds = ["start", "back", "join", "left", "greet", "chime"];
    static readonly string[] listKinds = ["hour", "voice", "reply", "chimes"];

    public sealed class MarkBook
    {
        public OrderedDictionary<string, OrderedDictionary<long, double>> Maps { get; } = new();
        public OrderedDictionary<string, List<(long Channel, double T)>> Lists { get; } = new();

        public OrderedDictionary<long, double> this[string kind] => Maps[kind];

        public List<(long Channel, double T)> List(string kind) => Lists[kind];
    }

    public sealed class Seen
    {
        public double T { get; set; }
        public long Who { get; set; }
        public int N { get; set; }
        public bool Mine { get; set; }
        public bool Voice { get; set; }
        public bool Q { get; set; }
        public bool Laugh { get; set; }
        public bool Hot { get; set; }
        public bool Vent { get; set; }
        public bool At { get; set; }
        public bool Topic { get; set; }
        public bool Take { get; set; }
        public bool New { get; set; }
    }

    public sealed record Snapshot(bool On, bool Maint, bool Quiet, Row Knobs, double Mood);

    public Initiative(Memory memory, Func<double>? clock = null, IRandom? rng = null, string? maint = null)
    {
        Memory = memory;
        Clock = clock ?? memory.Clock.Time;
        Rng = rng ?? new PyRandom();
        Maint = maint ?? MaintenanceFile;
        memory.Sql.Script(Table);
        Marks = Load();
    }

    public Memory Memory { get; }
    public Func<double> Clock { get; set; }
    public IRandom Rng { get; set; }
    public string Maint { get; set; }
    public OrderedDictionary<long, List<Seen>> Chans { get; } = new();
    public HashSet<string> Topics { get; set; } = new();
    public double? TopicsAt { get; set; }
    public bool StartsOn { get; init; } = true;
    public string StartsAs { get; init; } = "normal";
    public Snapshot? Frozen { get; set; }
    public MarkBook Marks { get; set; }

    public MarkBook Load()
    {
        JsonObject data;
        try
        {
            data = Py.JsonLoads(Memory.GetState("talk_marks") is { Length: > 0 } raw ? raw : "{}") as JsonObject ?? new JsonObject();
        }
        catch (ValueError)
        {
            data = new JsonObject();
        }
        var output = new MarkBook();
        foreach (var k in mapKinds) output.Maps[k] = new();
        foreach (var k in listKinds) output.Lists[k] = new();
        foreach (var k in mapKinds)
            if (data[k] is JsonObject v)
                foreach (var (c, t) in v) output.Maps[k][Py.ParseInt(c)] = Py.Float(PyJson.ToPlain(t));
        foreach (var k in listKinds)
            if (data[k] is JsonArray v)
                foreach (var x in v)
                    if (x is JsonArray pair && pair.Count == 2) output.Lists[k].Add((Py.Int(PyJson.ToPlain(pair[0])), Py.Float(PyJson.ToPlain(pair[1]))));
        return output;
    }

    public void Save()
    {
        var now = Clock();
        var m = Marks;
        m.Lists["hour"] = m.Lists["hour"].Where(x => now - x.T < 3600).ToList();
        m.Lists["voice"] = m.Lists["voice"].Where(x => now - x.T < 3600).ToList();
        m.Lists["reply"] = m.Lists["reply"].Where(x => now - x.T < 600).ToList();
        m.Lists["chimes"] = m.Lists["chimes"].Where(x => now - x.T < 3600).ToList();
        var json = new JsonObject();
        foreach (var k in mapKinds)
        {
            var o = new JsonObject();
            foreach (var (c, t) in m.Maps[k]) o[Py.Str(c)] = t;
            json[k] = o;
        }
        foreach (var k in listKinds)
            json[k] = new JsonArray(m.Lists[k].Select(x => (JsonNode)new JsonArray(JsonValue.Create(x.Channel), JsonValue.Create(x.T))).ToArray());
        Memory.SetState("talk_marks", Py.JsonDumps(json));
    }

    public void Freeze()
    {
        Frozen = null;
        Frozen = new Snapshot(On(), Maintenance(), Quiet(), Knobs(), MoodX());
    }

    public void Thaw() => Frozen = null;

    public bool On()
    {
        if (Frozen != null) return Frozen.On;
        return Memory.GetState("talk") is { } talk ? talk != "off" : StartsOn;
    }

    public void SetOn(bool value) => Memory.SetState("talk", value ? "on" : "off");

    public string Preset()
    {
        var name = Memory.GetState("talk_preset") is { Length: > 0 } p ? p : StartsAs;
        return Presets.ContainsKey(name) ? name : "normal";
    }

    public void SetPreset(string name)
    {
        if (!Presets.ContainsKey(name)) throw new ValueError("preset is quiet, normal or chatty");
        Memory.SetState("talk_preset", name);
        Memory.DropState("talk_caps");
    }

    public Row Caps()
    {
        object? data;
        try
        {
            data = PyJson.ToPlain(Py.JsonLoads(Memory.GetState("talk_caps") is { Length: > 0 } raw ? raw : "{}"));
        }
        catch (ValueError)
        {
            return new Row();
        }
        return data as Row ?? new Row();
    }

    public Row SetCaps(IEnumerable<KeyValuePair<string, object?>> changes)
    {
        var held = Caps();
        foreach (var (key, raw) in changes)
        {
            if (!Bounds.TryGetValue(key, out var bound)) throw new ValueError(Py.F("can't change %s", key));
            double value;
            try
            {
                value = Py.Float(raw);
            }
            catch (Exception err) when (err is TypeError or ValueError)
            {
                throw new ValueError(Py.F("%s must be a number", key));
            }
            if (double.IsNaN(value) || !(Py.Float(bound.Low) <= value && value <= Py.Float(bound.High)))
                throw new ValueError(Py.F("%s must be between %s and %s", key, bound.Low, bound.High));
            held[key] = value;
        }
        Memory.SetState("talk_caps", Py.JsonDumps(held));
        return Knobs();
    }

    public Row Knobs()
    {
        if (Frozen != null) return Frozen.Knobs;
        var output = new Row(Defaults);
        var pre = Presets[Preset()];
        output["base"] = Py.Float(output["base"]) * (pre.TryGetValue("base_x", out var bx) ? Py.Float(bx) : 1.0);
        foreach (var key in new[] { "gap", "per_hour" })
            if (pre.TryGetValue(key, out var v)) output[key] = v;
        foreach (var (key, value) in Caps())
            if (Bounds.ContainsKey(key)) output[key] = value;
        return output;
    }

    public bool Quiet(double? now = null)
    {
        if (Frozen != null) return Frozen.Quiet;
        var until = Memory.GetState("quiet_until");
        return until != null && Py.ParseFloat(until) > (now ?? Clock());
    }

    public double? QuietUntil()
    {
        var until = Memory.GetState("quiet_until");
        return until != null && Quiet() ? Py.ParseFloat(until) : null;
    }

    public void Hush(double? now = null)
    {
        var at = now ?? Clock();
        Memory.SetState("quiet_until", at + K(Knobs(), "quiet_secs"));
        Log("quiet", 0, true, "told to be quiet", at);
    }

    public void Unquiet(double? now = null, string why = "ended")
    {
        var at = now ?? Clock();
        if (Memory.GetState("quiet_until") != null)
        {
            Memory.DropState("quiet_until");
            Log("quiet", 0, true, why, at);
        }
    }

    public bool Maintenance()
    {
        if (Frozen != null) return Frozen.Maint;
        return Path.Exists(Maint);
    }

    static double Get(OrderedDictionary<long, double> map, long key, double fallback) => map.TryGetValue(key, out var v) ? v : fallback;

    public (bool Ok, string Why) Allowed(string kind, long? channel, double? now = null)
    {
        var at = now ?? Clock();
        if (!On()) return (false, "off");
        if (Maintenance()) return (false, "maintenance");
        if (Quiet(at)) return (false, "quiet");
        var k = Knobs();
        var m = Marks;
        var c = channel ?? 0;
        switch (kind)
        {
            case "start":
                if (Get(m["back"], c, 0) > at) return (false, "backoff");
                if (at - Get(m["start"], c, -1e18) < K(k, "gap") * 60) return (false, "gap");
                if (m.List("hour").Count(x => at - x.T < 3600) >= K(k, "per_hour")) return (false, "hourly cap");
                break;
            case "chime":
                if (Get(m["back"], c, 0) > at) return (false, "backoff");
                if (at - Get(m["chime"], c, -1e18) < K(k, "chime_gap")) return (false, "chime gap");
                if (m.List("chimes").Count(x => at - x.T < 3600) >= K(k, "chime_per_hour")) return (false, "chime cap");
                break;
            case "reply":
                if (m.List("reply").Count(x => x.Channel == c && at - x.T < 600) >= K(k, "replies")) return (false, "reply cap");
                break;
            case "join":
            {
                var last = Get(m["join"], c, -1e18);
                var wait = K(k, "join_hours") * 3600 * (Get(m["left"], c, -1e18) > last ? 2 : 1);
                if (at - last < wait || at - Get(m["left"], c, -1e18) < wait) return (false, "join cooldown");
                break;
            }
            case "voice":
                if (Get(m["back"], c, 0) > at) return (false, "backoff");
                if (m.List("voice").Any(x => at - x.T < K(k, "voice_gap"))) return (false, "voice gap");
                if (m.List("voice").Count(x => at - x.T < 3600) >= K(k, "voice_per_hour")) return (false, "voice cap");
                break;
            case "greet":
                if (at - Get(m["greet"], c, -1e18) < 120) return (false, "greet gap");
                break;
        }
        return (true, "");
    }

    public void Mark(string kind, long? channel, double? now = null, string reason = "sent")
    {
        var at = now ?? Clock();
        var c = channel ?? 0;
        var m = Marks;
        switch (kind)
        {
            case "start":
                if (reason == "sent") m["start"][c] = at;
                else m["back"][c] = at + K(Knobs(), "backoff");
                if (reason != "skip") m.List("hour").Add((c, at));
                break;
            case "chime":
                if (reason == "sent") m["chime"][c] = at;
                else m["back"][c] = at + K(Knobs(), "chime_gap");
                if (reason != "skip") m.List("chimes").Add((c, at));
                break;
            case "reply":
                m.List("reply").Add((c, at));
                break;
            case "join":
                m["join"][c] = at;
                break;
            case "voice":
                if (reason == "skip") m["back"][c] = at + K(Knobs(), "backoff");
                else m.List("voice").Add((c, at));
                break;
            case "greet":
                m["greet"][c] = at;
                break;
        }
        Save();
        Log(kind, c, true, reason, at);
    }

    public void Left(long channel, double? now = null)
    {
        var at = now ?? Clock();
        Marks["left"][channel] = at;
        Save();
        Log("leave", channel, true, "asked to leave", at);
    }

    public void Log(string kind, long? channel, bool ok, string reason, double? now = null)
    {
        var at = now ?? Clock();
        Memory.Sql.Exec("INSERT INTO initiative_log(ts, kind, channel_id, ok, reason) VALUES (?,?,?,?,?)", at, kind, channel ?? 0, ok ? 1L : 0L, Py.Head(reason, 80));
        Memory.Sql.Exec("DELETE FROM initiative_log WHERE id <= (SELECT MAX(id) FROM initiative_log) - 2000");
    }

    public void Skip(string kind, long? channel, string reason, double? now = null) => Log(kind, channel, false, reason, now);

    public List<Row> Rows(int limit = 20) => Memory.Sql.Rows("SELECT ts, kind, channel_id, ok, reason FROM initiative_log ORDER BY id DESC LIMIT ?", (long)limit);

    public Row Today(double? now = null)
    {
        var at = now ?? Clock();
        var rest = at % 86400;
        if (rest < 0) rest += 86400;
        var start = at - rest;
        var output = new Row();
        foreach (var r in Memory.Sql.Rows("SELECT kind, COUNT(*) AS n FROM initiative_log WHERE ts >= ? AND ok=1 GROUP BY kind", start))
            output[r.Str("kind")] = r.Get("n");
        return output;
    }

    public double? NextStart(double? now = null)
    {
        var at = now ?? Clock();
        var k = Knobs();
        var hour = Py.Sorted(Marks.List("hour").Where(x => at - x.T < 3600).Select(x => x.T), x => x);
        var soon = at;
        if (K(k, "per_hour") < 1) return null;
        if (hour.Count >= K(k, "per_hour")) soon = hour[hour.Count - (int)Py.Int(k["per_hour"])] + 3600;
        if (Quiet(at)) soon = Math.Max(soon, QuietUntil() is { } q && q != 0 ? q : at);
        return soon;
    }

    public double MoodX()
    {
        if (Frozen != null) return Frozen.Mood;
        return MoodXSet.TryGetValue(Memory.GetState("mood") ?? "", out var x) ? x : 1.0;
    }

    public HashSet<string> TopicWords(double now)
    {
        if (TopicsAt == null || now - TopicsAt > 600)
        {
            TopicsAt = now;
            List<Row> found;
            try
            {
                found = Memory.Sql.Rows("SELECT text FROM facts WHERE kind='joke' OR about='self' ORDER BY weight DESC LIMIT 40");
            }
            catch (Exception)
            {
                found = [];
            }
            Topics = found.SelectMany(r => Word.FindAllStrings(Py.Lower(r.Str("text")))).ToHashSet();
            Topics.ExceptWith(Dull);
        }
        return Topics;
    }

    public void Saw(Incoming msg, double? now = null)
    {
        if (msg.Dm) return;
        var at = now ?? Clock();
        var text = msg.Text;
        var low = Py.Lower(text);
        if (!Chans.TryGetValue(msg.ChannelId, out var rows))
        {
            if (Chans.Count > 300) Chans.RemoveAt(0);
            Chans[msg.ChannelId] = rows = new List<Seen>();
        }
        var seen = new Seen
        {
            T = at,
            Who = msg.AuthorId,
            N = Py.Len(text),
            Mine = false,
            Voice = msg.ViaVoice,
            Q = Question.Search(text) != null,
            Laugh = Laugh.Search(low) != null || Emoji.FindAllStrings(text).Count >= 3,
            Hot = Hot.Search(low) != null,
            Vent = Vent.Search(low) != null,
            At = At.Search(text) != null || msg.RepliedOther,
            Topic = Word.FindAllStrings(low).ToHashSet().Overlaps(TopicWords(at)),
            Take = Take.Search(low) != null,
            New = rows.All(r => r.Who != msg.AuthorId),
        };
        Push(rows, seen);
    }

    static void Push(List<Seen> rows, Seen seen)
    {
        rows.Add(seen);
        if (rows.Count > 30) rows.RemoveAt(0);
    }

    public void SawOwn(long channelId, double? now = null, bool voice = false)
    {
        var at = now ?? Clock();
        if (!Chans.TryGetValue(channelId, out var rows)) Chans[channelId] = rows = new List<Seen>();
        Push(rows, new Seen { T = at, Who = 0, N = 0, Mine = true, Voice = voice });
    }

    public double Moment(long channelId, double? now = null, bool voice = false)
    {
        var at = now ?? Clock();
        var rows = Chans.TryGetValue(channelId, out var found) ? found.ToList() : new List<Seen>();
        if (rows.Count == 0) return 0.0;
        var last = rows[^1];
        var age = at - last.T;
        if (last.Mine || age > 3 * 3600) return 0.0;
        if (rows.Skip(Math.Max(0, rows.Count - 6)).Any(r => r.Vent && at - r.T < 600)) return 0.0;
        var close = rows.Where(r => at - r.T <= 30 && !r.Mine).ToList();
        if (!Chiming(channelId, at) && close.Select(r => r.Who).Distinct().Count() == 2 && close.Count >= 3 && close.Any(r => r.At))
        {
            if (close.Zip(close.Skip(1)).All(p => p.First.Who != p.Second.Who)) return 0.0;
        }
        var f = 1.0;
        if (10 <= age && age <= 45)
        {
            if (last.Q && !last.At) f *= 4.0;
            if (last.Laugh) f *= 3.0;
            if (last.Hot) f *= 3.0;
            if (last.Topic) f *= 2.5;
            if (last.New && rows.Count > 1) f *= 2.0;
        }
        var burst = rows.Where(r => last.T - 60 <= r.T && r.T <= last.T && !r.Mine).ToList();
        if (burst.Count >= 3 && 20 <= age && age <= 60) f *= 3.0;
        var wall = last.N > 400 || rows.Skip(Math.Max(0, rows.Count - 3)).Where(r => r.Who == last.Who && at - r.T < 90).Sum(r => r.N) > 600;
        if (wall) f *= voice ? 2.0 : 0.1;
        if (age < 10 && !voice) f *= 0.2;
        if (!voice && rows.Count(r => at - r.T <= 60) >= 8) f *= 0.3;
        return f;
    }

    public bool Chiming(long channelId, double? now = null)
    {
        var at = now ?? Clock();
        var rows = (Chans.TryGetValue(channelId, out var found) ? found : new List<Seen>()).Where(r => at - r.T <= 180).ToList();
        if (rows.Count == 0 || rows[^1].Mine) return false;
        return rows.Where(r => r.Take && !r.Mine).Select(r => r.Who).Distinct().Count() >= 2;
    }

    public double Chance(long channelId, double? now = null, bool voice = false, bool chime = false)
    {
        var k = Knobs();
        var b = voice ? K(k, "voice_p") : K(k, "base");
        var top = K(k, "max_p");
        if (chime)
        {
            b *= K(k, "chime_x");
            top = K(k, "chime_max_p");
        }
        return Clamp(b * Moment(channelId, now, voice) * MoodX() * (voice ? Sharing.Boost() : 1.0), 0.0, top);
    }

    public JsonObject Board(double? now = null)
    {
        var at = now ?? Clock();
        var k = Knobs();
        var editable = new JsonObject();
        foreach (var (key, (low, high)) in Bounds) editable[key] = new JsonArray(PyJson.FromPlain(low), PyJson.FromPlain(high));
        var rows = new JsonArray(Rows(20).Select(r => PyJson.FromPlain(r)).ToArray());
        return new JsonObject
        {
            ["on"] = On(),
            ["preset"] = Preset(),
            ["presets"] = new JsonArray(Presets.Keys.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()),
            ["quiet"] = Quiet(at),
            ["quiet_until"] = QuietUntil(),
            ["today"] = PyJson.FromPlain(Today(at)),
            ["knobs"] = PyJson.FromPlain(k),
            ["editable"] = editable,
            ["hour_used"] = (long)Marks.List("hour").Count(x => at - x.T < 3600),
            ["next_start"] = NextStart(at),
            ["tick"] = Tick,
            ["log"] = rows,
        };
    }

    public static string TalkCommand(Initiative init, bool owner, string mode, double? now = null)
    {
        var at = now ?? init.Clock();
        if (mode != "status")
        {
            if (!owner) return "owner only sorry";
            if (mode is "on" or "off") init.SetOn(mode == "on");
            else if (Presets.ContainsKey(mode)) init.SetPreset(mode);
            else return "use on, off, status, quiet, normal or chatty";
        }
        var k = init.Knobs();
        var soon = init.NextStart(at);
        double? wait = soon == null ? null : soon - at;
        var counts = init.Today(at);
        var today = string.Join(", ", Py.Sorted(counts.ToList(), kv => kv.Key).Select(kv => Py.F("%s %d", kv.Key, kv.Value)));
        return Py.F("talking on her own is %s, preset %s, quiet mode %s.\ncaps: %d starts an hour (used %d), %d min gap per channel, %d unprompted replies per channel per 10 min, voice line every %d s max %d an hour.\ntoday: %s\nnext possible start: %s",
            init.On() ? "on" : "off", init.Preset(), init.Quiet(at) ? "on" : "off",
            k["per_hour"], (long)init.Marks.List("hour").Count(x => at - x.T < 3600), k["gap"], k["replies"], k["voice_gap"], k["voice_per_hour"],
            today.Length > 0 ? today : "nothing yet",
            wait == null ? "not while the cap is 0" : wait <= 0 ? "now" : Py.F("in %d min", Math.Max(1, Math.Floor(wait.Value / 60))));
    }

    static readonly PyRegex nameJunk = Py.Re(@"[^\w .'-]+");

    public static string FineName(object? name)
    {
        var n = Py.Strip(nameJunk.Sub("", Py.Str(Py.Truthy(name) ? name : "")));
        if (n.Length == 0 || Py.Len(n) > 24 || Tools.HasSlur(n) || Tools.Spicy.Search(n) != null || Tools.Lewd.Search(n) != null) return "";
        return n;
    }

    static readonly PyRegex think = Py.Re(@"<think>.*?</think>", PyReFlags.S);
    static readonly PyRegex label = Py.Re(@"^(?:cinder\s*\(you\)|you|cinder)\s*:\s*", PyReFlags.I);

    public static string FirstLine(object? text)
    {
        var t = Py.Strip(think.Sub("", Py.Str(Py.Truthy(text) ? text : "")));
        foreach (var raw in Py.SplitLines(t))
        {
            var line = Py.Strip(label.Sub("", Py.Strip(Py.Strip(Py.Strip(raw), "\""))));
            if (line.Length > 0) return Py.Head(line, 300);
        }
        return "";
    }
}
