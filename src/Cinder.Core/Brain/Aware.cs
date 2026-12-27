namespace Cinder.Core;

public static class Aware
{
    public const int Speakers = 5;
    public const int TopicRows = 6;
    public const int QuestionRows = 10;
    public const double QuestionSecs = 300;
    public const double HoldSecs = 60;
    public const int LineCap = 280;
    public const int RunCap = 600;

    static readonly PyRegex word = Py.Re(@"[a-z][a-z']+");
    static readonly PyRegex asking = Py.Re(@"\?");
    static readonly PyRegex youWord = Py.Re(@"\b(?:you|u|ur|your|yours|ya)\b", PyReFlags.I);

    static readonly HashSet<string> greet = new(StringComparer.Ordinal) { "hey", "hi", "hello", "yo", "oi", "sup", "hiya", "heya", "ayo", "gm", "gn", "morning", "goodnight", "wassup", "wsg" };

    static readonly HashSet<string> stop = new(StringComparer.Ordinal)
    {
        "that", "this", "with", "have", "just", "like", "what", "when", "where", "which", "there", "their", "they", "them", "then", "than", "from", "your", "yours",
        "about", "would", "could", "should", "been", "were", "will", "into", "over", "some", "really", "also", "very", "much", "more", "most", "only", "even", "still",
        "cinder", "dont", "doesnt", "didnt", "cant", "wont", "isnt", "thats", "whats", "youre", "theyre", "gonna", "wanna", "yeah", "okay", "lmao", "lmfao", "haha",
        "know", "think", "want", "need", "going", "right", "good", "well", "back", "here", "come", "make", "made", "does", "done", "said", "says", "stuff", "thing",
        "things", "because", "anyone", "everyone", "someone", "something", "nothing", "everything", "people", "guys", "time", "today", "tonight", "yall", "same",
        "ready", "next", "being", "doing", "getting", "https", "http", "www", "com", "its", "it's", "i'm", "i'll", "i've", "you're", "that's", "don't", "can't", "what's",
    };

    public static string Secs(double gap)
    {
        var g = Math.Max(0, gap);
        if (g < 60) return Py.F("%ds", Math.Floor(g));
        if (g < 3600) return Py.F("%dm", Math.Floor(g / 60));
        return Py.F("%dh", Math.Floor(g / 3600));
    }

    static bool Mine(Row r) => r.Bool("is_bot");

    static string Who(Row r) => r.Str("author_name");

    static string Words(string text) => string.Join(" ", word.FindAllStrings(Py.Lower(text).Replace("’", "'")));

    public static HashSet<string> Content(string text)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in word.FindAllStrings(Py.Lower(text).Replace("’", "'")))
            if (w.Length >= 4 && !stop.Contains(w)) found.Add(w);
        return found;
    }

    public static List<string> Topic(IReadOnlyList<Row> recent, int top = 3)
    {
        var counts = new Dictionary<string, (int N, int Last)>(StringComparer.Ordinal);
        var rows = recent.Where(r => !Mine(r)).Skip(Math.Max(0, recent.Count(r => !Mine(r)) - TopicRows)).ToList();
        for (var i = 0; i < rows.Count; i++)
            foreach (var w in word.FindAllStrings(Py.Lower(rows[i].Str("text")).Replace("’", "'")))
            {
                if (w.Length < 4 || stop.Contains(w)) continue;
                var key = w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w;
                counts[key] = counts.TryGetValue(key, out var c) ? (c.N + 1, i) : (1, i);
            }
        return counts.OrderByDescending(p => p.Value.N).ThenByDescending(p => p.Value.Last).ThenBy(p => p.Key, StringComparer.Ordinal).Take(top).Select(p => p.Key).ToList();
    }

    static int TriggerAt(IReadOnlyList<Row> rows, Incoming msg)
    {
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!Mine(rows[i]) && rows[i].Long("message_id") == msg.Id) return i;
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!Mine(rows[i])) return i;
        return rows.Count - 1;
    }

    static Row? ById(IReadOnlyList<Row> rows, long id) => id == 0 ? null : rows.FirstOrDefault(r => r.Long("message_id") == id);

    public static List<(string Name, double Ago)> Talking(IReadOnlyList<Row> rows, double now, int max = Speakers)
    {
        var seen = new List<(string, double)>();
        for (var i = rows.Count - 1; i >= 0 && seen.Count < max; i--)
        {
            if (Mine(rows[i])) continue;
            var n = Who(rows[i]);
            if (seen.Any(s => s.Item1 == n)) continue;
            var ago = now - rows[i].Dbl("ts");
            if (ago > 1800) break;
            seen.Add((n, ago));
        }
        return seen;
    }

    public static (string Who, string How) AddressedTo(Incoming msg, IReadOnlyList<Row> rows, Aim aim)
    {
        if (msg.Dm) return ("you", "dm");
        if (msg.RepliedToMe) return ("you", "reply");
        if (msg.ReplyToId != 0)
        {
            var target = ById(rows, msg.ReplyToId);
            if (target != null) return (Mine(target) ? "you" : Who(target), "reply");
            if (msg.Reply != null && msg.Reply.Id == msg.ReplyToId) return (msg.Reply.Mine ? "you" : msg.Reply.AuthorName, "reply");
        }
        if (msg.Mentioned) return ("you", "mention");
        if (aim == Aim.Called) return ("you", "name");
        var hit = NamedSpeaker(msg, rows);
        if (hit != null) return (hit, "name");
        if (msg.RepliedOther) return ("someone", "reply");
        return ("the room", "");
    }

    static string? NamedSpeaker(Incoming msg, IReadOnlyList<Row> rows)
    {
        foreach (var n in rows.Where(r => !Mine(r) && r.Long("author_id") != msg.AuthorId).Select(Who).Distinct())
            if (Py.Len(n) >= 3 && Py.Re(Py.F(@"\b%s\b", Py.ReEscape(n)), PyReFlags.I).Search(msg.Text) != null) return n;
        return null;
    }

    public static (string Who, string Text, double Ago)? OpenQuestion(IReadOnlyList<Row> rows, Incoming msg, double now)
    {
        var t = TriggerAt(rows, msg);
        var from = Math.Max(0, t - QuestionRows);
        for (var i = t - 1; i >= from; i--)
        {
            var r = rows[i];
            if (Mine(r) || asking.Search(r.Str("text")) == null) continue;
            var ago = now - r.Dbl("ts");
            if (ago > QuestionSecs) return null;
            if (r.Long("author_id") == msg.AuthorId && msg.AuthorId != 0) continue;
            var qid = r.Long("message_id");
            var answered = qid != 0 && msg.ReplyToId == qid;
            for (var j = i + 1; j < rows.Count && !answered; j++)
            {
                var a = rows[j];
                if (Mine(a)) answered = true;
                else if (j != t && a.Long("author_id") != r.Long("author_id") && asking.Search(a.Str("text")) == null && Py.Len(Words(a.Str("text"))) >= 5) answered = true;
            }
            if (!answered) return (Who(r), Py.Head(Py.Strip(r.Str("text")), 50), ago);
        }
        return null;
    }

    public static (string To, double Ago)? LastSpoke(IReadOnlyList<Row> rows, double now)
    {
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!Mine(rows[i])) continue;
            var to = "";
            var target = ById(rows, rows[i].Long("reply_to"));
            if (target != null && !Mine(target)) to = Who(target);
            else
                for (var j = i - 1; j >= 0; j--)
                    if (!Mine(rows[j])) { to = Who(rows[j]); break; }
            return (to, now - rows[i].Dbl("ts"));
        }
        return null;
    }

    public static string State(IReadOnlyList<Row> recent, Incoming msg, double now, Aim aim = Aim.None, IReadOnlyCollection<string>? inCall = null)
    {
        var lines = new List<string>();
        var talk = Talking(recent, now);
        var (who, how) = AddressedTo(msg, recent, aim);
        var head = new List<string>();
        if (talk.Count > 1 || (talk.Count == 1 && talk[0].Name != msg.AuthorName))
            head.Add("talking: " + string.Join(", ", talk.Select(s => Py.F("%s (%s)", s.Name, Secs(s.Ago)))));
        head.Add(Py.F("now: %s -> %s%s", msg.AuthorName, who, how.Length > 0 ? Py.F(" (%s)", how) : ""));
        lines.Add(string.Join(" | ", head));
        if (OpenQuestion(recent, msg, now) is { } q)
            lines.Add(Py.F("open question: %s \"%s\" unanswered %s", q.Who, q.Text, Secs(q.Ago)));
        var topic = Topic(recent);
        if (topic.Count > 0) lines.Add("topic: " + string.Join(", ", topic));
        var mine = recent.Where(r => Mine(r) && Tools.Stage.Search(r.Str("text")) == null && Tools.ToolTalk.Search(r.Str("text")) == null).Select(r => Py.Head(Py.Strip(r.Str("text")), 70)).Where(t => t.Length > 0).ToList();
        if (LastSpoke(recent, now) is { } last)
        {
            var line = Py.F("you last spoke %s ago%s", Secs(last.Ago), last.To.Length > 0 ? " to " + last.To : "");
            var lastTwo = mine.Skip(Math.Max(0, mine.Count - 2)).ToList();
            if (lastTwo.Count > 0) line += ". your last: " + string.Join(" / ", lastTwo.Select(t => "\"" + t + "\"")) + " (don't repeat)";
            lines.Add(line);
        }
        else lines.Add("you haven't said anything in this stretch");
        if (inCall is { Count: > 0 }) lines.Add("in call: " + string.Join(", ", inCall.Distinct().Take(8)));
        return "Conversation state (worked out from the chat):\n" + string.Join("\n", lines);
    }

    public static (bool Silent, string Why) Hold(Incoming msg, IReadOnlyList<Row> recent, double now, bool direct, bool follow, bool owner)
    {
        if (direct || follow || owner || msg.Dm || msg.ViaVoice || msg.Called || msg.Mentioned || msg.RepliedToMe) return (false, "");
        if (NameUse.Named(msg.Text)) return (false, "");
        var t = TriggerAt(recent, msg);
        if (t < 0) return (false, "");
        var prior = new List<Row>();
        for (var i = t - 1; i >= 0; i--)
        {
            if (now - recent[i].Dbl("ts") > HoldSecs) break;
            if (Mine(recent[i])) return (false, "");
            prior.Insert(0, recent[i]);
        }
        var others = prior.Where(r => r.Long("author_id") != msg.AuthorId).ToList();
        if (others.Count == 0) return (false, "");
        var elsewhere = msg.RepliedOther || NamedSpeaker(msg, prior) != null || msg.Text.TrimStart().StartsWith('@');
        if (elsewhere) return (true, msg.RepliedOther ? "reply to someone else" : "names someone else");
        var roomAsk = asking.Search(msg.Text) != null && youWord.Search(msg.Text) == null;
        if (roomAsk) return (false, "");
        if (prior.Count < 2) return (false, "");
        var tail = prior.Skip(Math.Max(0, prior.Count - 3)).ToList();
        var pair = tail.Select(r => r.Long("author_id")).Append(msg.AuthorId).Distinct().ToList();
        if (pair.Count == 2 && tail[^1].Long("author_id") != msg.AuthorId && prior.Count(r => r.Long("author_id") == msg.AuthorId) >= 1)
            return (true, "two people talking");
        return (false, "");
    }

    public static readonly PyRegex Fillers = Py.Re(
        @"\bwhat'?s\s+next\b|\bwhat'?s\s+up\b|\bwhats\s+up\b|\bwassup\b|\blet'?s\s+go+\b|\bsame\s+old,?\s+same\s+old\b|\bsame\s+old\s+(?:stuff|here)\b|\bsame\s+old\W*$|\byou\s+ready\b|\bu\s+ready\b|\bwhat'?s\s+the\s+deal\b|\baight,?\s+let'?s\b|\bwanna\s+hear\b|\bwhat'?s\s+good\b|\bwhat\s+now\b|\bwhat\s+else\b|\bhit\s+me\s+with\b",
        PyReFlags.I);

    public static readonly PyRegex Urgent = Py.Re(@"\b(?:988|hotline|lifeline|emergency|911|hurt\s+yourself|safe\s+right\s+now)\b", PyReFlags.I);

    public static bool Filler(string text, IReadOnlyList<Row> recent, string trigger, string seen = "")
    {
        if (trigger.Length == 0 || Fillers.Search(text) == null) return false;
        if (Words(text).Split(' ').Length > 14) return false;
        if (Urgent.Search(text) != null) return false;
        {
            if (CinderCore.NameOnly.Match(Identity.Now.Hear(Py.Strip(trigger))) != null) return false;
            if (CinderCore.Heavy.Search(trigger) != null || CinderCore.Aimed.Search(trigger) != null || Tools.Venting.Search(trigger) != null) return false;
            if (Fillers.Search(trigger) != null) return false;
            if (word.FindAllStrings(Py.Lower(trigger)).Any(greet.Contains)) return false;
        }
        var have = new HashSet<string>(StringComparer.Ordinal);
        var theirs = recent.Where(r => !Mine(r)).ToList();
        foreach (var r in theirs.Skip(Math.Max(0, theirs.Count - TopicRows))) have.UnionWith(Content(r.Str("text")));
        if (trigger.Length > 0) have.UnionWith(Content(trigger));
        if (seen.Length > 0) have.UnionWith(Content(seen));
        var mine = Content(Fillers.Sub(" ", text));
        return !mine.Any(have.Contains);
    }

    public const int BounceCap = 2;
    public const string HonestLine = "not sure what to say to that";
    public const string CutOff = "that's enough tries, stay quiet on this one";

    public static string FillerNudge(IReadOnlyList<Row> recent, bool pic = false)
    {
        var topic = Topic(recent);
        var about = topic.Count > 0 ? Py.F(" (they were on %s)", string.Join(", ", topic)) : "";
        var look = pic ? " If they sent a picture, say what is actually in it." : "";
        return Py.F("that reply is filler, it doesn't answer what they said%s. Pick one concrete thing from their last message and react to it or ask about it.%s If you really have nothing, say so in a few honest words like \"%s\", or stay quiet", about, look, HonestLine);
    }

    public static string TogetherNote(IReadOnlyList<(string Name, string Text)> askers) =>
        Py.F("%s talked to you at almost the same time: %s. Answer all of them in ONE message that names each person, like \"%s: ... %s: ...\", short. Don't send separate messages.",
            askers.Count == 2 ? "Two people" : "Several people",
            string.Join(" and ", askers.Select(a => Py.F("%s (\"%s\")", a.Name, Py.Head(Py.Strip(a.Text), 80)))),
            askers[0].Name, askers[^1].Name);

    public const double AckGap = 300;
    public const double AckQuiet = 25;
    public const double AckPerPerson = 1800;

    public static (bool Ok, string Why) AckOk(double now, double lastAck, double lastPerson, double? heardAgo)
    {
        if (heardAgo is { } h && h < AckQuiet) return (false, "they're mid conversation");
        if (now - lastAck < AckGap) return (false, "said one a moment ago");
        if (now - lastPerson < AckPerPerson) return (false, "already greeted them");
        return (true, "");
    }

    public static readonly IReadOnlyList<string> Farewells = ["later {name}", "bye {name}", "see ya {name}", "take care {name}", "aww bye {name}"];

    static readonly string[] enterTools = ["join_voice", "game_session", "run_command", "stage_screen", "watch_screen"];

    sealed record Claim(string Kind, PyRegex Says, Func<string, bool> Tool, PyRegex? Gate);

    static bool Starts(string name, params string[] heads) => heads.Any(h => name.StartsWith(h, StringComparison.Ordinal));

    static readonly Claim[] claims =
    [
        new("join", Py.Re(@"\b(?:i'?m|im|i\s+am)\s+(?:now\s+)?in\s+(?:the\s+|your\s+|ur\s+)?(?:vc|call|voice|game|lobby|match|server)\b|\bi\s+(?:just\s+)?(?:joined|hopped\s+in|jumped\s+in|hopped\s+on)\b|\bjoined\s+(?:the\s+)?(?:vc|call|game)\b|^\W*(?:i'?m|im)\s+in\W*$|\bi\s+(?:just\s+)?(?:opened|launched|started|loaded|booted|installed)\b|\b(?:opened|launched|started)\s+it\b|\bdone,?\s+i\s+joined\b", PyReFlags.I),
            n => enterTools.Contains(n) || Starts(n, "steam_", "launcher_", "desktop_", "join_"), Py.Re(@"\b(?:vc|voice|call|join|game|play|lobby|open|launch|start|install|steam|roblox)\b", PyReFlags.I)),
        new("open", Py.Re(@"\bi\s+(?:just\s+)?(?:opened|launched|started|loaded|pulled\s+up|fired\s+up)\s+(?:up\s+)?(?:it|brave|the\s+browser|my\s+browser|chrome|firefox|the\s+web|google|youtube|the\s+terminal|my\s+terminal|the\s+files)\b|\b(?:brave|the\s+browser|my\s+browser)\s+is\s+(?:now\s+)?(?:open|up|running)\b", PyReFlags.I),
            n => n == "desktop_open", Py.Re(@"\b(?:open|launch|start|brave|browser|chrome|firefox|terminal|files|web|google|youtube)\b", PyReFlags.I)),
        new("sent", Py.Re(@"\b(?:i\s+)?(?:just\s+)?(?:sent|dm'?d|messaged|pinged)\s+(?:it|them|him|her|that|you|the\s+(?:pic|dm|message))\b|\bsent\s+it\b|\bdone,?\s+sent\b", PyReFlags.I),
            n => n is "dm_user" or "send_message_to" or "send_image_to" or "post_web_image" or "generate_image", null),
        new("forget", Py.Re(@"\bi\s+(?:just\s+|have\s+|'ve\s+)?(?:forgot|forgotten|deleted|removed|wiped|erased)\b|\b(?:forgot|deleted|removed|wiped|erased)\s+(?:it|that|them|all)\b|\b(?:it'?s|its|that'?s|thats)\s+(?:gone|forgotten|deleted)\b", PyReFlags.I),
            n => n == "forget_fact", Py.Re(@"\b(?:forget|delete|remove|erase|wipe)\b", PyReFlags.I)),
        new("remember", Py.Re(@"\bi(?:'ll|\s+will)\s+remember\b|\bi\s+(?:just\s+)?(?:remembered|saved|noted|stored)\s+(?:it|that)\b|\b(?:remembered|saved)\s+(?:it|that)\b", PyReFlags.I),
            n => n == "remember", null),
        new("image", Py.Re(@"\bhere'?s\s+(?:the\s+|your\s+|a\s+)?(?:pic|picture|image|drawing|selfie)\b|\bi\s+(?:just\s+)?(?:drew|generated|made)\s+(?:it|that|you|one|this)\b", PyReFlags.I),
            n => n is "generate_image" or "post_web_image" or "image_search", null),
        new("profile", Py.Re(@"\bi\s+(?:just\s+)?(?:changed|updated|set)\s+my\s+(?:status|bio|avatar|pfp|name|username|pronouns|banner|outfit|background)\b", PyReFlags.I),
            n => Starts(n, "set_"), null),
    ];

    static readonly PyRegex loose = Py.Re(@"^\W*(?:ok\s+|aight\s+)?(?:done|all\s+done|gone|all\s+gone|got\s+it|there\s+you\s+go|sorted|all\s+set|forgot\s+it|its\s+gone|it'?s\s+gone|deleted|removed|finished|did\s+it)\W*$", PyReFlags.I);
    static readonly PyRegex denies = Py.Re(@"\b(?:couldn'?t|could\s+not|can'?t|cannot|didn'?t|did\s+not|wasn'?t|nothing|no\s+luck|failed|not\s+found|unable|doesn'?t|don'?t|never|nope|not|no\s+such|nada)\b", PyReFlags.I);
    static readonly PyRegex bad = Py.Re(@"^error:|nothing matched|nothing deleted|no results|not found|couldn'?t|could not|failed|isn'?t available|nothing to|can'?t|no such", PyReFlags.I);

    public static bool Failed(string output) => bad.Search(output) != null;

    public static string? Unsupported(string text, IReadOnlyList<(string Name, string Output)> outcomes, string trigger = "")
    {
        if (denies.Search(text) != null) return null;
        foreach (var c in claims)
        {
            var strong = c.Says.Search(text) != null;
            var relevant = outcomes.Where(o => c.Tool(o.Name)).ToList();
            var echo = relevant.Count > 0 && loose.Search(text) != null;
            if (!strong && !echo) continue;
            if (relevant.Count == 0)
            {
                if (c.Gate != null && c.Gate.Search(trigger) == null) continue;
                return Py.F("you said you did that, but you didn't actually do it this turn. say honestly where it stands in a few words, or do it for real first. don't claim something you didn't do");
            }
            if (relevant.All(o => Failed(o.Output)))
                return Py.F("it didn't work: the result was \"%s\". tell them what really happened in your own words, like you couldn't find it or it didn't go through. don't say it worked", Py.Head(Py.Strip(relevant[^1].Output), 80));
        }
        return null;
    }

    const string Verbs = @"(?:open|launch|start|fire\s+up|boot|run|go\s+to|go\s+on|visit|pull\s+up|bring\s+up|load|head\s+to|check\s+out|surf|use)";
    const string Target = @"(?:brave|browser|chrome|firefox|terminal|steam|roblox|vesktop|files?(?:\s+manager)?|(?:the\s+)?(?:web|internet|net)|google|youtube|(?:https?://)?(?:www\.)?[a-z0-9-]+\.(?:com|org|net|io|gg|tv|app|dev|wtf|co|me|xyz))";

    public static readonly PyRegex AppAsk = Py.Re(@"\b" + Verbs + @"\b(?:\W+\w+){0,3}?\W+" + Target + @"(?![\w-])|\bbrows(?:e|ing)\b|\bsearch(?:ing)?\s+(?:for|up)\s+\w|\b(?:look|search)\s+(?:it\s+)?up\s+on\s+(?:google|youtube|the\s+web)", PyReFlags.I);
    static readonly PyRegex notAsk = Py.Re(@"\b(?:don'?t|dont|do\s+not|never|stop|not|no\s+need|without|did|have|was|were|had)\b[^.?!]{0,30}\b" + Verbs + @"\b", PyReFlags.I);
    static readonly PyRegex promise = Py.Re(@"\b(?:can'?t|cannot|couldn'?t|won'?t|off|broken|not\s+able|unable)\b", PyReFlags.I);

    static bool Acts(string name) => Starts(name, "desktop_", "steam_", "launcher_") || name is "run_command" or "web_search" or "fetch_page" or "image_search";

    public const string OpenNudge = "they asked you to open something or go online, and you only talked. call desktop_open now (app browser is your Brave browser, or terminal, files, steam), then desktop_key ctrl+l to focus the address bar, desktop_type the url or search with enter true, and desktop_look to check. don't promise it, do it";

    public static string? Undone(string text, IReadOnlyList<(string Name, string Output)> outcomes, string trigger)
    {
        if (trigger.Length == 0 || AppAsk.Search(trigger) == null || notAsk.Search(trigger) != null) return null;
        if (outcomes.Any(o => Acts(o.Name))) return null;
        if (denies.Search(text) != null || promise.Search(text) != null) return null;
        return OpenNudge;
    }
}
