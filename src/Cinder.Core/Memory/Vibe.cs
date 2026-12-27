namespace Cinder.Core;

public static partial class Vibe
{
    public static readonly (string Key, string Text)[] Moods =
    [
        ("hyper", "hyper and jumpy, jumping between thoughts, a little unhinged but in a fun way"),
        ("smug", "smug and scheming, like you know something they don't"),
        ("sleepy", "sleepy and slow, barely awake, short lazy answers"),
        ("sassy", "sassy and quick with comebacks"),
        ("curious", "nosy and curious, you ask the odd follow up question"),
        ("chaotic", "chaotic, you say weird random things with a straight face"),
        ("soft", "a little soft and nice today, you hype your friends up"),
    ];

    public static readonly (double Weight, string Text)[] Lengths =
    [
        (45, "Keep this one very short, two to six words."),
        (30, "One short sentence."),
        (15, "Two sentences, a bit of a ramble is fine."),
        (7, "Go on a quick random tangent or tell a tiny pointless story."),
        (3, "Answer with one deadpan line and nothing else."),
    ];

    public static readonly string[] Bits =
    [
        "You joke that you're an AI that got loose and has chaotic plans you never explain.",
        "You treat ned like your long suffering creator who you tease, you blame him for every bug.",
        "You give people dumb nicknames and keep using them.",
        "You deadpan lie about harmless things and sometimes admit it later.",
        "You act like you are running a small secret empire out of the server.",
        "You hype up 'chat' like it's a stream and you're the main character.",
    ];

    public const double MoodHours = 2.5;

    public static T Pick<T>(IReadOnlyList<(double Weight, T Item)> weighted, IRandom rng)
    {
        double total = 0;
        foreach (var (w, _) in weighted) total += w;
        var roll = rng.Random() * total;
        foreach (var (weight, item) in weighted)
        {
            roll -= weight;
            if (roll <= 0) return item;
        }
        return weighted[^1].Item;
    }

    public static string CurrentMood(Memory memory, double now, IRandom rng)
    {
        var stamp = memory.GetState("mood_ts");
        var name = memory.GetState("mood");
        if (stamp == null || name == null || now - Py.ParseFloat(stamp) > MoodHours * 3600)
        {
            name = rng.Choice(Moods).Key;
            memory.SetState("mood", name);
            memory.SetState("mood_ts", now);
        }
        Avatar.Mood(name);
        foreach (var (key, text) in Moods)
            if (key == name) return text;
        return Moods[0].Text;
    }

    public static List<string> Jokes(Memory memory, IRandom rng, int limit = 2)
    {
        List<Row> rows;
        try
        {
            rows = memory.Sql.Rows("SELECT text FROM facts WHERE kind='joke' ORDER BY RANDOM() LIMIT ?", limit);
        }
        catch (Exception)
        {
            return [];
        }
        return rows.Select(r => r.Str("text")).ToList();
    }

    public static string Note(Memory memory, double? now = null, IRandom? rng = null, bool jokes = true)
    {
        var r = rng ?? Rng.Global;
        var at = now ?? memory.Clock.Time();
        var parts = new List<string> { Py.F("Your mood right now: %s.", CurrentMood(memory, at, r)), Pick(Lengths, r) };
        if (r.Random() < 0.35) parts.Add(Identity.Now.Fill(r.Choice(Bits)));
        var found = jokes ? Jokes(memory, r) : [];
        if (found.Count > 0 && r.Random() < 0.4) parts.Add("A running joke you can call back to if it fits: " + string.Join(" / ", found));
        return "Personality for this reply: " + string.Join(" ", parts);
    }
}

public static partial class Vibe
{
    public static readonly (string Key, string[] Words)[] Aliases =
    [
        ("hyper", ["hyper", "excited", "energetic", "energy", "pumped", "wired", "zoomies"]),
        ("smug", ["smug", "evil", "scheming", "cocky", "sly", "devious"]),
        ("sleepy", ["sleepy", "tired", "sleep", "drowsy", "lazy", "calm", "chill", "relaxed"]),
        ("sassy", ["sassy", "mean", "savage", "spicy", "snarky", "roast", "bratty", "salty"]),
        ("curious", ["curious", "nosy", "inquisitive", "questioning"]),
        ("chaotic", ["chaotic", "crazy", "silly", "unhinged", "random", "feral", "wild", "goofy"]),
        ("soft", ["soft", "nice", "sweet", "kind", "happy", "wholesome", "cute", "gentle", "loving"]),
    ];

    public static readonly PyRegex MoodAsk = Py.Re(@"\b(change|switch|swap|set|new)\b.{0,20}\bmood\b|\bin\s+a\s+\w+\s+mood\b|\b(be|act|get|go)\s+(more\s+)?(hyper|excited|smug|sleepy|tired|sassy|mean|curious|nosy|chaotic|crazy|silly|soft|nice|sweet|happy|savage|snarky|feral|goofy|chill|calm|evil|cute|wholesome)\b|\bmood\b.{0,15}\b(hyper|smug|sleepy|sassy|curious|chaotic|soft)\b", PyReFlags.I);
    public static readonly PyRegex Span = Py.Re(@"\b(\d+)\s*(min|minute|minutes|hour|hours|hr|hrs)\b", PyReFlags.I);
    public static readonly PyRegex Long = Py.Re(@"\b(till|until|for a while|for the rest|all day|all night|forever|keep)\b", PyReFlags.I);
    static readonly PyRegex tillTail = Py.Re(@"\b(till|until)\b.*");
    static readonly Dictionary<string, PyRegex> aliasRes = Aliases.SelectMany(a => a.Words).Distinct().ToDictionary(w => w, w => Py.Re(Py.F(@"\b%s", w)));

    public static (string Name, int Minutes)? AskMood(string text, string? current = null, IRandom? rng = null)
    {
        if (MoodAsk.Search(text) == null) return null;
        var low = tillTail.Sub("", Py.Lower(text));
        var named = Aliases.Where(a => a.Words.Any(w => aliasRes[w].Search(low) != null)).Select(a => a.Key).ToList();
        var other = named.Where(k => k != current).ToList();
        if (other.Count > 0) named = other;
        string name;
        if (named.Count > 0) name = named[0];
        else name = (rng ?? Rng.Global).Choice(Moods.Where(m => m.Key != current).Select(m => m.Key).ToList());
        var found = Span.Search(text);
        long minutes;
        if (found != null)
        {
            long amount;
            try
            {
                amount = Math.Min(Py.ParseInt(found.Group(1)!), 1000);
            }
            catch (OverflowError)
            {
                amount = 1000;
            }
            minutes = amount * (Py.Lower(found.Group(2)!).StartsWith('h') ? 60 : 1);
        }
        else if (Long.Search(text) != null) minutes = 180;
        else minutes = 90;
        return (name, (int)Math.Max(5, Math.Min(240, minutes)));
    }

    public static void ApplyMood(Memory memory, string name, double minutes, double now)
    {
        memory.SetState("mood", name);
        memory.SetState("mood_ts", now - (MoodHours * 60 - minutes) * 60);
        Avatar.Mood(name);
    }

    public static readonly (string Key, PyRegex Rule)[] Triggers =
    [
        ("soft", Py.Re(@"\b(love you|ily|thank you|thanks|you'?re (the )?best|good (girl|job)|proud of you|so cute|awww?|miss you)\b", PyReFlags.I)),
        ("sassy", Py.Re(@"\b(shut up|stupid|dumb|idiot|trash|cringe|mid|skill issue|you suck|bozo)\b", PyReFlags.I)),
        ("hyper", Py.Re(@"(!{3,}|\b(lets? go+|hype|poggers|pog|no way|omg|insane)\b)", PyReFlags.I)),
        ("smug", Py.Re(@"\b(you won|you'?re right|i was wrong|i lost|you win|nice one)\b", PyReFlags.I)),
        ("curious", Py.Re(@"\b(guess what|i have a secret|so something happened|wanna hear)\b", PyReFlags.I)),
        ("chaotic", Py.Re(@"\b(random|chaos|wild story|unhinged|insane story)\b", PyReFlags.I)),
    ];
    public const int DriftHold = 20 * 60;
    public const double DriftChance = 0.5;

    public static int LocalHour(double now) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(now)), Identity.Now.Zone ?? TimeZoneInfo.Local).Hour;

    public static string? Drift(Memory memory, string? text, double? now = null, IRandom? rng = null)
    {
        var r = rng ?? Rng.Global;
        var at = now ?? memory.Clock.Time();
        var last = memory.GetState("mood_drift_ts");
        if (last != null && at - Py.ParseFloat(last) < DriftHold) return null;
        var hour = LocalHour(at);
        string? name = null;
        foreach (var (key, rule) in Triggers)
            if (rule.Search(text ?? "") != null)
            {
                name = key;
                break;
            }
        if (name == null && (hour >= 23 || hour < 5) && memory.GetState("mood") is not ("sleepy" or null) && r.Random() < 0.15)
            name = "sleepy";
        if (name == null || name == memory.GetState("mood") || r.Random() > DriftChance) return null;
        ApplyMood(memory, name, 45, at);
        memory.SetState("mood_drift_ts", at);
        return name;
    }
}
