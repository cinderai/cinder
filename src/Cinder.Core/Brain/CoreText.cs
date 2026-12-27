namespace Cinder.Core;

public sealed partial class CinderCore
{
    const string lead = @"(?:^|[.!?,;]\s*)(?:(?:hey|yo|ok|okay|oi)\s+)?(?:(?:can|could|will|would)\s+(?:you|u)\s+)?(?:(?:pls|plz|please)\s+)?";
    static readonly HashSet<string> vcWords = new(StringComparer.Ordinal) { "vc", "voice", "call", "voicechat", "channel", "vcc" };
    static readonly string[] joinVerbs = ["join", "hop", "come", "get", "enter", "jump"];
    static readonly string[] leaveVerbs = ["leave", "disconnect", "dip", "exit", "go"];
    static readonly PyRegex triples = Py.Re(@"(.)\1{2,}");
    static readonly PyRegex letters = Py.Re(@"[a-z']+");
    static readonly PyRegex notAlnum = Py.Re(@"[^a-z0-9]+");
    static readonly PyRegex iAm = Py.Re(@"\bi\s+am\b|\bi'?m\b", PyReFlags.I);
    static readonly PyRegex myMine = Py.Re(@"\bmy\b|\bmine\b", PyReFlags.I);
    static readonly PyRegex meI = Py.Re(@"\bmyself\b|\bme\b|\bi\b", PyReFlags.I);
    static readonly PyRegex tail = Py.Re(@"[\s,.!]*(?:\b(?:pls|plz|please|cinder|ok)\b[\s,.!]*)*$");

    static readonly TimeZoneInfo chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    public static TimeZoneInfo Zone => Identity.Now.Zone ?? chicago;
    static readonly System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;

    static DateTimeOffset At(double t, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.UnixEpoch.AddTicks((long)Math.Floor(t * 1e6) * 10), zone);

    public static string ClockNote(double now)
    {
        var local = At(now, Zone);
        var utc = At(now, TimeZoneInfo.Utc);
        return Py.F("Right now it is %s, %s (%s's time, %s). In UTC it is %s. The year is %d. Use this for any time, date, age or how-long-ago question, never guess and never say it is an older year.",
            local.ToString("dddd, MMMM dd, yyyy", inv), Py.LStrip(local.ToString("hh:mm tt", inv), "0"), Identity.Now.Owner, Identity.Now.Zone?.Id ?? "US Central", utc.ToString("HH:mm", inv), local.Year);
    }

    public static string Ago(object? ts, double now)
    {
        var t = Py.Float(ts);
        var gap = now - t;
        if (gap < 1800) return "";
        if (gap < 7200) return Py.F(" (%d min ago)", Math.Floor(gap / 60));
        if (gap < 172800) return Py.F(" (%d h ago)", Math.Floor(gap / 3600));
        return Py.F(" (%d days ago, %s)", Math.Floor(gap / 86400), At(t, Zone).ToString("MMM dd yyyy", inv));
    }

    public static string FormatLine(Row row, double now)
    {
        var mid = row.Get("message_id");
        var tag = Py.Truthy(mid) ? Py.F("[%s] ", mid) : "";
        var when = Py.Truthy(row.Get("ts")) ? Ago(row.Get("ts"), now) : "";
        return Py.F("%s%s%s: %s", tag, row.Get("author_name"), when, row.Get("text"));
    }

    public static readonly PyRegex Address = Py.Re(@"^\W*(?:(?:hey|hi|yo|ok|okay|oi)\W+)?@?cinder\b[\s,:;!.\-]*", PyReFlags.I);
    public static readonly PyRegex JoinAsk = Py.Re(lead + @"(?:join|hop\s+in(?:to)?|hop\s+on|come\s+(?:in(?:to)?|to|on)|get\s+in(?:to)?|get\s+on)\s+(?:the\s+|our\s+|my\s+)?(?:vc|voice|call)\b|" + lead + @"(?:vc|voice)\s+(?:now|rn|pls|plz|please)\b|" + lead + @"join\s+us\s*(?:[.!?]|$)", PyReFlags.I);
    public static readonly PyRegex LeaveAsk = Py.Re(lead + @"(?:leave|get\s+out\s+of|disconnect\s+from|dip\s+from|hop\s+off|get\s+off)\s+(?:the\s+)?(?:vc|voice|call)\b", PyReFlags.I);
    public static readonly PyRegex ClipAsk = Py.Re(lead + @"(?:share\s+(?:your|ur)\s+screen|screen\s*share|go\s+live|record\s+(?:your|ur)\s+screen|stream\s+(?:your|ur)\s+screen)\b", PyReFlags.I);
    public static readonly PyRegex ShotOf = Py.Re(lead + @"(?:show|send|take|grab|post|get|screenshot)\s+(?:me\s+|us\s+)?(?:a\s+|the\s+)?(?:screenshot|screen\s*shot|pic|picture|shot)\s+(?:of|from)\s+(?:your\s+|ur\s+|the\s+)?([a-z0-9 .'-]{2,40}?)\W*$", PyReFlags.I);
    public static readonly PyRegex ShotAsk = Py.Re(lead + @"(?:show\s+(?:me\s+|us\s+)?(?:your|ur)\s+(?:screen|desktop)|(?:take|send|grab|post|get)\s+(?:me\s+|us\s+)?(?:a\s+)?screenshot|screenshot\s+(?:of\s+)?(?:your|ur)\s+(?:screen|desktop)|screenshot\s*(?:pls|plz|please)?\s*$)|\bwhat(?:'?s|\s+is)\s+on\s+(?:your|ur)\s+screen\b", PyReFlags.I);
    public static readonly PyRegex RememberAsk = Py.Re(lead + @"remember\s+(?:that\s+(?!(?:time|day|night|one|guy|girl|game|video|meme|song)\b)(.+)|(my\s+.+))", PyReFlags.I | PyReFlags.S);
    public static readonly PyRegex ForgetAsk = Py.Re(lead + @"forget\s+(?:that|about)\s+(.+)", PyReFlags.I | PyReFlags.S);
    public static readonly PyRegex NameOnly = Py.Re(@"^\W*(?:(?:hey|hi|yo|oi|ay|hello|hiya|sup|ok|okay|um|uh)\W+)*(?:cinder|sinder|synder|snyder|cinda)\W*$", PyReFlags.I);
    public static readonly PyRegex Horny = Py.Re(@"\b(feet|foot|toes|sniff\w*|lick\w*|kiss\w*|nudes?|naked|sexy|horny|sex|smash|hot|thicc|cuddle|girlfriend|gf|wife|marry|date\s+me|go\s+out\s+with|be\s+mine|you'?re\s+mine|mine\s+and\s+only|love\s+(?:you|u)|single)\b", PyReFlags.I);

    public static string Squeeze(string text) => triples.Sub(@"\1", Py.Lower(text));

    public static string? VoiceWish(string text)
    {
        var words = letters.FindAllStrings(Squeeze(text));
        for (var i = 0; i < words.Count; i++)
        {
            if (!vcWords.Contains(words[i])) continue;
            var lo = Math.Max(0, i - 6);
            var near = words.GetRange(lo, Math.Min(words.Count, i + 4) - lo);
            if (near.Any(w => Difflib.GetCloseMatches(w, leaveVerbs, 1, 0.8).Count > 0)) return "leave_voice";
            if (near.Any(w => Difflib.GetCloseMatches(w, joinVerbs, 1, 0.75).Count > 0)) return "join_voice";
        }
        return null;
    }

    public static readonly PyRegex Aimed = Py.Re(@"\b(kys|kill\s*(?:yo)?u?r?\s*self|kill\s+you\s*self|neck\s*(?:yo)?u?r?\s*self|hang\s*(?:yo)?u?r?\s*self|unalive\s*(?:yo)?u?r?\s*self|go\s+die)\b", PyReFlags.I);
    public static readonly PyRegex Heavy = Py.Re(@"\b(kms|kill\s*my\s*self|kill\s+me|suicid\w*|self\s*harm|wanna\s+die|want\s+to\s+die|end\s+it\s+all|end\s+my\s+life|unalive\w*|hurt\s+my\s*self)\b", PyReFlags.I);

    public static string SquashText(object? text) => notAlnum.Sub("", Py.Lower(Py.Str(text)));

    public static string Asked(object? text) => Py.Strip(Address.Sub("", Identity.Now.Unaddress(Py.Strip(Py.Str(text))), 1));

    public static string AsTheirs(string text, string? name)
    {
        var who = string.IsNullOrEmpty(name) ? "they" : name;
        (PyRegex Re, string Swap)[] swaps = [(iAm, who + " is"), (myMine, who + "'s"), (meI, who)];
        foreach (var (re, swap) in swaps) text = re.Sub(_ => swap, text);
        return Py.Strip(tail.Sub("", Py.Strip(text)));
    }
}
