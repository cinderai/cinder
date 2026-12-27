namespace Cinder.Core;

public static partial class Voice
{
    static readonly string[] urgentWords = ["stop", "wait", "hold on", "shut up", "be quiet", "quiet", "listen", "help", "emergency", "urgent"];
    const int spokenTags = 2;

    public static readonly PyRegex Emoji = Py.Re("[\U0001F000-\U0001FAFF\u2600-\u27BF\u2B00-\u2BFF\U0001F1E6-\U0001F1FF\uFE0F\u200D\u20E3]");
    public static readonly PyRegex Name = Py.Re(@"\b(cinder|sinder|synder|snyder|cinda|sinda|sindar|cindr)\b", PyReFlags.I);
    public static readonly PyRegex Tag = Py.Re(@"\[(laugh|giggle|sigh|gasp|hmm|aww)(?:s|ing)?\]", PyReFlags.I);
    public static readonly IReadOnlyList<(PyRegex Re, string Tag)> Acts =
    [
        (Py.Re(@"\*\s*(?:laughs?|laughing|cackles?)\s*\*", PyReFlags.I), "[laugh]"),
        (Py.Re(@"\*\s*(?:giggles?|giggling|snickers?)\s*\*", PyReFlags.I), "[giggle]"),
        (Py.Re(@"\*\s*sighs?\s*\*", PyReFlags.I), "[sigh]"),
        (Py.Re(@"\*\s*gasps?\s*\*", PyReFlags.I), "[gasp]"),
        (Py.Re(@"\*\s*(?:hmm+|thinks?)\s*\*", PyReFlags.I), "[hmm]"),
        (Py.Re(@"\*\s*aw+\s*\*", PyReFlags.I), "[aww]"),
        (Py.Re(@"\b(?:a?(?:ha){2,}h?|lol+|lmf?ao+|rofl)\b", PyReFlags.I), "[laugh]"),
        (Py.Re(@"\b(?:he){2,}h?\b", PyReFlags.I), "[giggle]"),
    ];

    static readonly PyRegex spaceBeforePunct = Py.Re(@"[ \t]+([!?.,;:])");
    static readonly PyRegex manyBlanks = Py.Re(@"[ \t]{2,}");
    static readonly PyRegex sameTags = Py.Re(@"(\[\w+\])(\s*\1)+");
    static readonly PyRegex userMention = Py.Re(@"<@!?(\d+)>");
    static readonly PyRegex otherMention = Py.Re(@"<a?:\w+:\d+>|<[#@]&?\d+>");
    static readonly PyRegex link = Py.Re(@"https?://\S+|www\.\S+");
    static readonly PyRegex marks = Py.Re(@"[*_`~|]+");
    static readonly PyRegex quoteHead = Py.Re(@"^\s*[#>]+\s*", PyReFlags.M);
    static readonly PyRegex punctRun = Py.Re(@"([!?.,;:-])[!?.,;:-]{2,}");
    static readonly PyRegex spacePunct = Py.Re(@"\s+([!?.,;:])");
    static readonly PyRegex spaces = Py.Re(@"\s+");
    static readonly PyRegex wordChar = Py.Re(@"\w");
    static readonly PyRegex sentenceEnd = Py.Re(@"(?<=[.!?])\s+");
    static readonly PyRegex[] urgentRes = urgentWords.Select(w => Py.Re(Py.F(@"\b%s\b", w))).ToArray();

    public static string Plain(string text)
    {
        text = Tag.Sub(" ", text);
        text = spaceBeforePunct.Sub(@"\1", text);
        return Py.Strip(manyBlanks.Sub(" ", text));
    }

    public static string Tagged(string text)
    {
        foreach (var (re, tag) in Acts) text = re.Sub(_ => Py.F(" %s ", tag), text);
        text = Tag.Sub(m => Py.F(" [%s] ", Py.Lower(m.Group(1)!)), text);
        text = sameTags.Sub(@"\1", text);
        var seen = 0;
        return Tag.Sub(m => ++seen <= spokenTags ? m.Value : " ", text);
    }

    public static string Speakable(string text, Func<long, string?>? namer = null)
    {
        text = userMention.Sub(m =>
        {
            string? name = null;
            if (namer != null)
            {
                try { name = namer(Py.ParseInt(m.Group(1)!)); }
                catch (OverflowError) { }
            }
            return !string.IsNullOrEmpty(name) ? Py.F(" %s ", name) : " ";
        }, text);
        text = otherMention.Sub(" ", text);
        text = link.Sub(" link ", text);
        text = Emoji.Sub(" ", text);
        text = Tagged(text);
        text = marks.Sub(" ", text);
        text = quoteHead.Sub("", text);
        text = punctRun.Sub(@"\1", text);
        text = spacePunct.Sub(@"\1", text);
        text = Py.Strip(spaces.Sub(" ", text));
        return wordChar.Search(text) != null ? text : "";
    }

    public static List<string> Sentences(string text, int rest = 220)
    {
        var parts = new List<string>();
        foreach (var bit in sentenceEnd.Split(text))
        {
            if (Py.Strip(bit!).Length == 0) continue;
            if (parts.Count > 0 && ((parts.Count == 1 && Py.Len(parts[0]) < 12) || (parts.Count > 1 && Py.Len(parts[^1]) + Py.Len(bit!) < rest)))
                parts[^1] += " " + bit;
            else
                parts.Add(bit!);
        }
        return parts;
    }

    public static bool Urgent(string text, string name = "cinder")
    {
        var low = Py.Lower(Identity.Now.Hear(text));
        return Name.Search(low) != null || urgentRes.Any(r => r.Search(low) != null);
    }

    public static bool Hurry(string text)
    {
        var low = Py.Lower(text);
        return urgentRes.Any(r => r.Search(low) != null);
    }

    public static bool Addressed(string text, double sinceSpoke, double recent = 12) => Name.Search(Identity.Now.Hear(text)) != null || sinceSpoke < recent;

    static readonly PyRegex aboutHer = Py.Re(@"\b(?:you|your|you're|youre|ur|u|she|her|she's)\b", PyReFlags.I);
    static readonly PyRegex junkTag = Py.Re(@"^\W*[\[(*♪].*[\])*♪]\W*$");
    static readonly PyRegex junkWords = Py.Re(@"[a-z']+");
    static readonly PyRegex notWordish = Py.Re(@"[^\w' -]+");
    static readonly HashSet<string> fillers = new(StringComparer.Ordinal)
    {
        "oh", "ohh", "ah", "ahh", "aah", "uh", "uhh", "um", "umm", "hm", "hmm", "hmmm", "mm", "mmm", "mmmm", "mhm", "mm-hmm", "mmhmm", "uh-huh", "huh",
        "cough", "coughs", "coughing", "sniff", "sigh", "sighs", "laughs", "breathing", "ha", "hah", "haha", "hahaha", "heh", "eh", "ooh", "oo", "wu", "we", "woo", "whoa", "wow", "ow", "ugh", "pfft", "psh", "tsk", "hmph", "hey",
    };
    static readonly HashSet<string> ghosts = new(StringComparer.Ordinal)
    {
        "you", "thank you", "thanks", "thank you very much", "thanks for watching", "thank you for watching", "thanks for watching!", "please subscribe",
        "bye", "bye bye", "goodbye", "the end", "so", "i", "a", "the", "and", "music", "silence", "applause", "laughter",
        "oh christmas tree", "christmas tree", "oh come all ye faithful", "subtitles by the amara.org community", "transcribed by", "i'm sorry", "sorry", "foreign", "blank_audio",
    };


    static readonly PyRegex confused = Py.Re(@"^\W*(?:(?:wait|what|huh|hold on|sorry|what's up|what is that|what's that|what's this|what is this|wait what's up|oh)\b\W*)+(?:(?:with|about)\b.*)?$", PyReFlags.I);

    public static int WordCount(string text) => junkWords.FindAllStrings(Py.Lower(text ?? "").Replace("’", "'")).Count;

    public static bool Confused(string text) => confused.Search(Py.Strip(text ?? "").Replace("’", "'")) != null;

    public static bool AboutHer(string text) => aboutHer.Search(text) != null;

    public static string? Junk(string? text)
    {
        var clean = Py.Strip(text ?? "");
        if (clean.Length == 0) return "nothing heard";
        if (wordChar.Search(clean) == null) return "no words";
        if (junkTag.Search(clean) != null) return "noise tag";
        if (NameUse.Named(clean)) return null;
        var low = Py.Lower(clean).Replace("’", "'");
        var flat = Py.Strip(notWordish.Sub(" ", low));
        flat = Py.Strip(spaces.Sub(" ", flat));
        if (ghosts.Contains(flat)) return "whisper ghost";
        var words = junkWords.FindAllStrings(low);
        if (words.Count == 0) return "no words";
        if (words.All(w => fillers.Contains(w) || fillers.Contains(w.Replace("-", "")))) return "just filler";
        if (words.Any(w => w.Length > 24)) return "just filler";
        if (words.Count >= 6 && words.Distinct().Count() * 3 <= words.Count) return "just filler";
        if (words.Count >= 3 && words.Distinct().Count() == 1 && words[0].Length <= 3) return "just filler";
        return null;
    }
}
