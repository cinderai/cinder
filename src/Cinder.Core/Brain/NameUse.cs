namespace Cinder.Core;

public enum Aim
{
    None,
    Called,
    About,
}

public static class NameUse
{
    public static double AboutChance { get; set; } = 0.08;

    static readonly PyRegex token = Py.Re(@"[a-z0-9]+(?:'[a-z]+)?|[,:?!.;]|@");
    static readonly PyRegex nameWord = Py.Re(@"^(?:cinder|sinder|synder|snyder|cindr|cinda|sinda|sindar|sindr|zinder|cyndr|cindar|cender|cindo|cinde|cimder|cinderr|cindir|cynder|sindir)(?:s)?$");
    static readonly PyRegex senderWord = Py.Re(@"^senders?$");
    static readonly PyRegex possessive = Py.Re(@"^(.+)'s$");

    public static readonly HashSet<string> SecondPerson = Set("you", "your", "u", "ur", "you're", "youre", "yours", "yourself", "ya", "yall", "y'all");

    public static readonly HashSet<string> Greets = Set("hey", "hi", "hello", "yo", "oi", "ok", "okay", "thanks", "thank", "ty", "thx", "sup", "bye", "gn", "goodnight",
        "morning", "night", "please", "pls", "plz", "sorry", "dear", "welcome", "congrats", "ayo", "ayy", "hiya", "heya", "goodmorning");

    public static readonly HashSet<string> Soft = Set("bro", "lol", "lmao", "haha", "omg", "wait", "yes", "yeah", "yea", "nah", "no", "listen", "look", "come", "on",
        "babe", "girl", "dude", "um", "uh", "so", "alright", "aight", "damn", "dang", "man", "well", "oh", "ah", "bruh", "ugh", "now");

    public static readonly HashSet<string> RefBefore = Set("ask", "asked", "asking", "tell", "told", "telling", "about", "with", "for", "like", "likes", "love", "loves",
        "hate", "hates", "than", "to", "at", "from", "of", "see", "saw", "seen", "is", "was", "isn't", "wasn't", "that's", "thats", "it's", "its", "the", "a", "our",
        "my", "and", "or", "but", "ban", "kick", "mute", "unmute", "ignore", "ignoring", "made", "make", "named", "called", "meet", "hear", "heard", "did", "does",
        "if", "when", "cuz", "because", "poor", "where's", "wheres", "hug", "pet", "blame", "trust", "is'nt", "has", "by", "without", "against", "vs", "ping", "pinged",
        "feed", "watch", "this", "same", "even", "guys", "everyone", "unlike", "bots", "bot", "think", "bet");

    public static readonly HashSet<string> RefAfter = Set("is", "was", "isn't", "wasn't", "isnt", "wasnt", "said", "says", "did", "didn't", "didnt", "does", "doesn't",
        "doesnt", "has", "had", "hasn't", "hasnt", "keeps", "kept", "just", "will", "won't", "wont", "would", "wouldn't", "can", "can't", "cant", "could",
        "couldn't", "should", "always", "never", "really", "literally", "actually", "got", "gets", "thinks", "knows", "likes", "loves", "hates", "sucks", "rocks",
        "won", "lost", "broke", "went", "seems", "sounds", "looks", "talks", "talked", "sings", "sang", "told", "tried", "wants", "needs", "gonna", "being", "were",
        "probably", "still", "also", "too", "lowkey", "kinda", "said", "and", "or", "the", "bot", "ai", "thing", "when", "lol", "lmao", "who", "that", "isn't",
        "replied", "answered", "ignored", "ignores", "sent", "drew", "posted", "left", "joined", "here", "there", "over", "might", "must", "may", "used", "be", "are");

    public static readonly HashSet<string> Pronouns = Set("she", "her", "he", "him", "they", "them", "she's", "he's", "shes", "hes", "it");

    public static readonly HashSet<string> CallNext = Set("you", "your", "u", "ur", "what", "whats", "what's", "why", "how", "who", "where", "when", "which", "wanna",
        "want", "say", "tell", "sing", "play", "draw", "join", "leave", "come", "stop", "shut", "go", "give", "show", "make", "send", "look", "help", "please", "pls",
        "hey", "yo", "hi", "hello", "bro", "girl", "dude", "rate", "pick", "choose", "guess", "remember", "forget", "check", "read", "write", "explain", "describe",
        "roast", "thoughts", "opinion", "do", "be", "lets", "let's", "let", "get", "try", "sup", "wake", "listen", "answer", "quick", "i", "im", "i'm", "we", "ok",
        "okay", "thanks", "thank", "gimme", "rap", "ignore", "dont", "don't", "stfu", "quit", "calm", "chill", "take", "find", "search", "open", "turn", "put", "call",
        "dm", "text", "react", "vote", "agree", "are", "is", "have", "will", "would", "could", "can", "did", "does", "should", "pretty", "babe", "imagine", "admit",
        "real", "fr", "honestly", "quickly", "translate", "summarize", "define", "count", "spell", "repeat", "speak", "talk", "stay", "drop", "skip", "pause", "start");

    static HashSet<string> Set(params string[] words) => new(words, StringComparer.Ordinal);

    static bool Punct(string t) => t.Length == 1 && ",:?!.;".Contains(t[0]);

    static bool Words(string t) => !Punct(t) && t != "@";

    static string Base(string word) => possessive.Match(word) is { } m ? m.Group(1)! : word;

    public static bool IsName(string word) => nameWord.Search(Base(word)) != null;

    public static bool Named(string text) => Toks(text).Any(t => IsName(t) || senderWord.Search(Base(t)) != null);

    static List<string> Toks(string text) => token.FindAllStrings(Py.Lower(Identity.Now.Hear(text)).Replace("’", "'").Replace("‘", "'"));

    public static (Aim Aim, string Why) Read(string text, bool owner = false, IReadOnlyCollection<string>? others = null)
    {
        var toks = Toks(text);
        var words = toks.Select((t, i) => (t, i)).Where(p => Words(p.t)).Select(p => p.i).ToList();
        if (words.Count == 0) return (Aim.None, "no words");
        var you = toks.Any(SecondPerson.Contains);
        var asks = toks.Contains("?");
        var elsewhere = Elsewhere(toks, others);
        var found = false;
        var why = "";
        for (var w = 0; w < words.Count; w++)
        {
            var i = words[w];
            var raw = toks[i];
            var sender = senderWord.Search(Base(raw)) != null;
            if (!IsName(raw) && !sender) continue;
            var prev = w > 0 ? toks[words[w - 1]] : null;
            var prevNear = i > 0 ? toks[i - 1] : null;
            var next = i + 1 < toks.Count ? toks[i + 1] : null;
            var nextWord = w + 1 < words.Count ? toks[words[w + 1]] : null;
            var afterNext = w + 2 < words.Count ? toks[words[w + 2]] : null;
            var first = w == 0;
            var last = w == words.Count - 1;
            if (sender && !(first || last || (prev != null && Greets.Contains(prev)) || next is "," or ":" or "?" or "!")) continue;
            found = true;
            var (aim, reason) = One(raw, prev, prevNear, next, nextWord, afterNext, first, last, you, asks, owner);
            if (aim == Aim.Called && !elsewhere) return (Aim.Called, reason);
            if (aim == Aim.Called && elsewhere) reason = "addressed to someone else";
            why = reason;
        }
        if (!found) return (Aim.None, "no name");
        return (Aim.About, why);
    }

    static bool Elsewhere(List<string> toks, IReadOnlyCollection<string>? others)
    {
        if (toks.Count >= 2 && toks[0] == "@" && !IsName(toks[1])) return true;
        if (others == null || toks.Count < 2) return false;
        var lows = others.Select(Py.Lower).Where(n => n.Length >= 3 && !IsName(Identity.Now.Hear(n))).ToHashSet();
        var head = Greets.Contains(toks[0]) && toks.Count >= 3 ? 1 : 0;
        return lows.Contains(toks[head]) && toks[head + 1] is "," or ":" or "?" or "!";
    }

    static (Aim, string) One(string raw, string? prev, string? prevNear, string? next, string? nextWord, string? afterNext, bool first, bool last, bool you, bool asks, bool owner)
    {
        if (raw.EndsWith("'s", StringComparison.Ordinal))
        {
            if (nextWord != null && SecondPerson.Contains(nextWord)) return (Aim.Called, "name then you");
            return (Aim.About, "possessive");
        }
        var verbNext = nextWord != null && next is not "," and not "?" and not "!" && (RefAfter.Contains(nextWord) || Pronouns.Contains(nextWord)) && (afterNext == null || !SecondPerson.Contains(afterNext));
        if (prev != null && Greets.Contains(prev) && prevNear is not ",") return (Aim.Called, "greeting then name");
        if (prev != null && Soft.Contains(prev) && prevNear is not "," && !verbNext) return (Aim.Called, Py.F("'%s' then name", prev));
        if (prev != null && SecondPerson.Contains(prev) && last) return (Aim.Called, "you then name at the end");
        if (prev != null && RefBefore.Contains(prev) && prevNear is not ",") return (Aim.About, Py.F("'%s' before the name", prev));
        if (nextWord != null && Pronouns.Contains(nextWord) && next is not "," and not "?" and not "!") return (Aim.About, Py.F("'%s' after the name", nextWord));
        if (next is "," or ":" or "!" ) return (Aim.Called, "name then a pause");
        if (next is "?") return (Aim.Called, "name then a question mark");
        if (nextWord != null && RefAfter.Contains(nextWord) && next is not ",")
        {
            if (afterNext != null && (SecondPerson.Contains(afterNext) || (nextWord is "just" or "really" or "please" or "pls" && CallNext.Contains(afterNext)))) return (Aim.Called, Py.F("'%s %s' after the name", nextWord, afterNext));
            if (nextWord is "can" or "will" or "would" or "could" or "did" or "does" or "are" or "should" && first && asks && afterNext is "i" or "we") return (Aim.Called, "asking her something");
            return (Aim.About, Py.F("'%s' after the name", nextWord));
        }
        if (last) return (Aim.Called, "name at the end");
        if (first)
        {
            if (nextWord != null && (CallNext.Contains(nextWord) || SecondPerson.Contains(nextWord))) return (Aim.Called, Py.F("name then '%s'", nextWord));
            if (you || asks) return (Aim.Called, "name first in a question to her");
            return owner ? (Aim.Called, "owner, name first") : (Aim.About, "statement about her");
        }
        if (nextWord != null && SecondPerson.Contains(nextWord)) return (Aim.Called, "name then you");
        if (nextWord != null && CallNext.Contains(nextWord) && (you || asks || prevNear is "," or ":")) return (Aim.Called, Py.F("name then '%s' mid line", nextWord));
        if (owner && (you || asks)) return (Aim.Called, "owner, name in a question");
        return (Aim.About, "name in the middle");
    }
}
