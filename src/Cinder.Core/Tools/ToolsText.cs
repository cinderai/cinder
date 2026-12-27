namespace Cinder.Core;

public partial class Tools
{
    static readonly Dictionary<int, string?> leetMap = new() { ['1'] = "i", ['3'] = "e", ['0'] = "o", ['4'] = "a", ['9'] = "g", ['@'] = "a", ['$'] = "s", ['!'] = "i", ['|'] = "i", ['5'] = "s", ['7'] = "t" };
    static readonly PyRegex spacedSeps = Py.Re(@"[\s._*\-~]+");
    static readonly PyRegex notAlnum = Py.Re(@"[^a-z0-9]+");
    static readonly PyRegex wordRun = Py.Re(@"[a-z0-9']+");
    static readonly PyRegex leadName = Py.Re(@"^\s*(\[\d+\]\s*)?(Cinder\s*:\s*)?", PyReFlags.I);
    static readonly PyRegex blankLine = Py.Re(@"\n\s*\n");
    static readonly PyRegex manyBlanks = Py.Re(@"[ \t]{2,}");

    public static readonly PyRegex Slurs = Py.Re(@"n+[i1!]+g+[ae3]+r*s?|n+[i1!]+g+h*a|f+[a4]+g+(?:g+[o0]+t+|s\b|\b)|k+[i1]+k+e+s?\b|ch+[i1]+n+k+s?\b|sp+[i1]+c+k?s?\b|tr+[a4]+n+(?:n+y|ie)s?\b|r+[e3]+t+[a4]+r+d+(?:ed|s)?\b", PyReFlags.I);
    public static readonly PyRegex ZeroWidth = Py.Re("[\u00AD\u034F\u061C\u115F\u1160\u17B4\u17B5\u180E\u200B-\u200F\u202A-\u202E\u2060-\u206F\u3164\uFE00-\uFE0F\uFEFF\uFFA0]");
    public static readonly PyRegex Innocent = Py.Re(@"\b(?:nigeri(?:a|an|ans|en)|niger|nigels?|snigger(?:s|ed|ing)?|niggl(?:e|es|ed|ing|y)|niggard(?:s|ly)?|chinooks?|scunthorpe|spic?k?\s+and\s+span)\b", PyReFlags.I);
    public static readonly PyRegex Spaced = Py.Re(@"(?<![^\W_])(?:[^\W_][\s._*\-~]+){2,}[^\W_](?![^\W_])");

    public static string Normal(object? text)
    {
        var s = Py.Nfkd(Py.Str(text));
        s = Py.DropCombining(s);
        s = Py.Translate(Py.Lower(ZeroWidth.Sub("", s)), leetMap);
        s = Innocent.Sub(" ", s);
        return Spaced.Sub(m => spacedSeps.Sub("", m.Value), s);
    }

    public static bool HasSlur(object? text) => Slurs.Search(Normal(text)) != null;

    public static string Squash(object? text) => notAlnum.Sub("", Py.Lower(Py.Str(text)));

    public static bool Echoes(string text, string original)
    {
        string a = Squash(text), b = Squash(original);
        if (Py.Len(a) < 4 || Py.Len(b) < 4) return false;
        if (a == b) return true;
        var (shorter, longer) = Py.Len(b) < Py.Len(a) ? (b, a) : (a, b);
        return longer.Contains(shorter, StringComparison.Ordinal) && (double)Py.Len(shorter) / Py.Len(longer) > 0.7;
    }

    public static HashSet<string> Words(object? text)
    {
        var found = new HashSet<string>(wordRun.FindAllStrings(Py.Lower(Py.Str(text)).Replace("\u2019", "'")), StringComparer.Ordinal);
        found.Remove("cinder");
        if (Identity.Now.Renamed) found.Remove(Py.Lower(Identity.Now.Name));
        return found;
    }

    public static bool Parrots(string text, string other)
    {
        var mine = Words(text);
        if (mine.Count < 3) return Echoes(text, other);
        var theirs = Words(other);
        return (double)mine.Count(theirs.Contains) / mine.Count > 0.8 || Echoes(text, other);
    }

    public static readonly PyRegex Mass = Py.Re(@"@\s*(everyone|here)\b", PyReFlags.I);
    public static readonly PyRegex RolePing = Py.Re(@"<@&\d+>");
    public static readonly PyRegex Invite = Py.Re(@"(discord(?:app)?\s*\.\s*(?:gg|com\s*/\s*invite|me)|dsc\s*\.\s*gg|invite\s*\.\s*gg|\.gg\s*/)", PyReFlags.I);

    public static bool Repeats(string text, string old)
    {
        string a = Squash(text), b = Squash(old);
        int la = Py.Len(a), lb = Py.Len(b);
        if (la < 15 || lb < 15) return false;
        if (a == b) return true;
        if (la >= 20 && lb >= 20 && (b.Contains(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal))) return true;
        var mine = Words(text);
        return mine.Count >= 6 && (double)mine.Count(Words(old).Contains) / mine.Count > 0.9;
    }

    public static ValueError Bounce(string message)
    {
        var err = new ValueError(message);
        err.Data["bounce"] = true;
        return err;
    }

    public static bool IsBounce(Exception err) => err.Data.Contains("bounce");

    public static void CheckSend(Memory memory, long channelId, string text, string trigger = "", bool strict = false, bool lenient = false, string seen = "")
    {
        if (HasSlur(text)) throw new ValueError("you can't say that word. say it another way or stay quiet");
        if (strict && (Mass.Search(text) != null || RolePing.Search(text) != null)) throw new ValueError("no @everyone, @here or role pings");
        if (AiTells.Search(text) != null) throw new ValueError("that sounds like an AI assistant. say it the way your friends in this server talk, shorter and blunter, or stay quiet");
        if (Life.Dull.Search(text) != null) throw new ValueError(Py.F("that is a dull stock answer. say something specific and real about what you are doing or feeling, %s", Life.Hint(memory)));
        if (trigger.Length > 0 && Parrots(text, trigger)) throw Bounce("that just repeats what they said. say something new in your own words or stay quiet");
        var all = memory.Recent(channelId, 60);
        var bot = all.Where(r => r.Bool("is_bot")).ToList();
        var mine = bot.Skip(Math.Max(0, bot.Count - 3)).ToList();
        if (lenient) return;
        if (Aware.Filler(text, all, trigger, seen)) throw Bounce(Aware.FillerNudge(all, seen.Length > 0));
        foreach (var row in mine)
            if (Repeats(text, row.Str("text")))
                throw Bounce(Py.F("you already said something like \"%s\". say something new or stay quiet", Py.Head(row.Str("text"), 60)));
        var shortText = Squash(text);
        var len = Py.Len(shortText);
        if (len > 0 && len <= 14 && mine.Count > 0 && Squash(mine[^1].Str("text")) == shortText)
            throw Bounce("you used that exact line a moment ago. say something different or stay quiet");
    }

    public static readonly PyRegex AiTells = Py.Re("\\b(i'?m flattered|i'?d be happy to|happy to help|feel free to|let me know if|as an ai|language model|i can'?t assist|i cannot assist|certainly[!,.]|absolutely[!,.]|great question|is there anything else|how can i (?:help|assist)|i hope this helps|delve|tapestry|it'?s important to note|i understand your|i apologi[sz]e)\\b|\u2014", PyReFlags.I);

    static readonly string[] leadToolNames = ["desktop_close_window", "set_banner_from_url", "set_avatar_from_url", "desktop_click_text", "desktop_windows", "send_message_to", "desktop_scroll", "generate_image", "post_web_image", "set_background", "set_outfit", "set_expression", "desktop_click", "send_image_to", "desktop_focus", "desktop_look", "read_channel", "start_typing", "image_search", "set_username", "find_channel", "desktop_wait", "think_deeper", "watch_screen", "set_pronouns", "desktop_open", "send_message", "desktop_type", "desktop_key", "stage_screen", "screen_clip", "leave_voice", "forget_fact", "run_command", "set_status", "set_avatar", "join_voice", "fetch_page", "web_search", "find_user", "set_mood", "reply_to", "set_bio", "dm_user"];

    public static readonly PyRegex Leaks = Py.Re(@"\(?\s*message\s+id:?\s*\d+\s*\)?|\[\d+\]", PyReFlags.I);
    public static readonly PyRegex LeadTool = Py.Re(Py.F(@"^\s*(?:%s)\b[\s:,.\-]*", string.Join("|", leadToolNames)), PyReFlags.I);

    public static readonly PyRegex LeadAight = Py.Re(@"^\s*(?:aight|aite|ight)\b[\s,.!:\-]*", PyReFlags.I);

    public static string CleanText(object? text, Func<double>? rng = null)
    {
        var s = leadName.Sub("", Identity.Now.Unlead(Py.Str(text)));
        s = LeadTool.Sub("", s);
        s = Leaks.Sub("", s);
        var bare = LeadAight.Sub("", s);
        if (Py.Strip(bare).Length >= 3) s = bare;
        s = FaceRead.Strip(s);
        var parts = blankLine.Split(Py.Strip(s)).Where(p => Py.Strip(p!).Length > 0).ToList();
        if (parts.Count > 1) s = parts[0]!;
        var found = Cinder.Core.Voice.Emoji.FindAllStrings(s);
        s = Cinder.Core.Voice.Emoji.Sub("", s);
        s = Py.Strip(manyBlanks.Sub(" ", s));
        if (found.Count > 0 && (rng ?? throw new InvalidOperationException("clean_text needs platform.Random.Random"))() < 0.2)
            s = Py.Strip(s + " " + found[0]);
        return s;
    }

    public static readonly PyRegex SelfAsk = Py.Re(@"\bdraw\s+(?:your\s*self|urself)\b|\bselfie\b|\bself[\s-]?portrait\b|\b(?:your|ur)\s+face\b|\bwhat\s+(?:do\s+|does\s+)?(?:you|u)\s+look\s+like\b|\bof\s+(?:you|u|yourself|urself)\b", PyReFlags.I);
    public static readonly PyRegex SelfPic = Py.Re(@"\bselfie\b|\bself[\s-]?portrait\b", PyReFlags.I);
    public static readonly PyRegex ImageAsk = Py.Re(@"\b(draw|pic|picture|image|photo|selfie|pfp|avatar|profile|show me)\b", PyReFlags.I);
    public static readonly PyRegex Again = Py.Re(@"\b(again|another|one more|redo|re-?draw|same)\b", PyReFlags.I);
    public static readonly PyRegex Spicy = Py.Re(@"\b(horny|sex(?:ual\w*|ting)?|nsfw|nudes?|naked|lewd|topless|nipples?|vagina|pussy|penis|dick|cock|boobs?|tits|titties|onlyfans|kinky|rule\s*34|r34|porn\w*|hentai|cum\w*)\b", PyReFlags.I);
    public static readonly PyRegex Venting = Py.Re(@"\b(sad|depressed|depressing|vent\w*|crying|cried|lonely|anxious|anxiety|panic\w*|hate\s+my\s+life|my\s+life\s+sucks|breakup|broke\s+up|funeral|died|passed\s+away|grief|hurt\w*|kys|kms|suicid\w*|self\s*harm|unalive\w*|wanna\s+die|want\s+to\s+die|kill\s+(?:my|your|ur|yo)\s*self)\b", PyReFlags.I);
    public static readonly PyRegex Bare = Py.Re(@"^\W*(?:(?:hey|hi|yo|oi|sup|hello)\W+)?@?cinder\W*$", PyReFlags.I);
    public static readonly PyRegex AdultAsk = Py.Re(@"\b(adult|18\s*\+|r-?18|explicit|uncensored|vagina|pussy|penis|dick|cock|breasts?|nipples?|ass|butt|topless|nude|naked|lingerie|bikini|sex|sexual|hentai|ecchi)\b", PyReFlags.I);
    public static readonly PyRegex SelfAge = Py.Re(
        @"\b(?:i'?m|i\s+am|im)\s+(?:only\s+|just\s+)?(?:(?:1[0-7]|[1-9])(?=\s*(?:$|[.,!?)]|y/?o\b|years?\b|yrs?\b|and\b|so\b|lol\b|btw\b|rn\b|now\b|too\b))|"
        + @"(?:eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen)\b|a\s+(?:minor|kid|child|teen\w*)\b|in\s+(?:middle|high|junior\s+high|elementary)\s*school|in\s+(?:[1-9]|1[0-2])(?:st|nd|rd|th)\s+grade)",
        PyReFlags.I);
    public static readonly PyRegex TheyYoung = Py.Re(
        @"\b(?:is|was|she's|he's|they're|are)\s+(?:only\s+|just\s+)?(?:a\s+)?(?:minor|underage|teen\w*|kid|child)\b|\bin\s+(?:middle|high|junior\s+high|elementary)\s*school\b|\b(?:[1-9]|1[0-2])(?:st|nd|rd|th)\s+grade",
        PyReFlags.I);

    static readonly HashSet<string> desktopTools = new(StringComparer.Ordinal) { "desktop_look", "desktop_click", "desktop_click_text", "desktop_type", "desktop_key", "desktop_scroll", "desktop_open", "desktop_windows", "desktop_focus", "desktop_close_window", "desktop_wait" };

    public static readonly IReadOnlyList<(PyRegex Re, IReadOnlySet<string> Names)> Extras =
    [
        (Py.Re(@"\b(vc|voice|call|join|leave|hop in|come in)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "join_voice", "leave_voice" }),
        (Py.Re(@"\b(draw|pic|picture|image|photo|selfie|pfp|avatar|profile)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "generate_image", "set_avatar" }),
        (Py.Re(@"\b(screen|share|screenshot|clip|record)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "screenshot", "screen_clip" }),
        (Py.Re(@"\b(remember|forget|recall|remind)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "remember", "recall" }),
        (Py.Re(@"\b(why|how|explain|calculate|solve|code|difference|prove|think\s+hard|think\s+about|figure\s+out|riddle|puzzle|math|how\s+many)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "think_deeper" }),
        (Py.Re(@"\b(search|google|look\s*(it\s*)?up|find|what\s*is|who\s*is|news|latest|image\s+of|picture\s+of|pic\s+of|photo|gif|link|https?://|website|wiki\w*)", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "web_search", "fetch_page", "image_search", "post_web_image" }),
        (Py.Re(@"\b(status|bio|about\s*me|pfp|avatar|banner|username|rename|nickname|pronouns?|profile)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "set_status", "set_bio", "set_avatar_from_url", "set_banner_from_url", "set_username", "set_pronouns" }),
        (Py.Re(@"\b(computers?|desktop|screen|open|browser|click|type|typing|windows?|terminal|pc|machine|games?|steam)\b", PyReFlags.I), desktopTools),
        (Py.Re(@"\b(run|command|terminal|shell|install|pip|git|curl|script|code|compile|build|games?|steam)\b", PyReFlags.I), new HashSet<string>(StringComparer.Ordinal) { "run_command" }),
        .. Messaging.Extras,
        (Sharing.Trigger, new HashSet<string>(StringComparer.Ordinal) { "watch_screen" }),
        (Scenes.Trigger, new HashSet<string>(StringComparer.Ordinal) { "set_background" }),
        (Outfits.Trigger, new HashSet<string>(StringComparer.Ordinal) { "set_outfit" }),
        (ScreenShare.Offer, new HashSet<string>(StringComparer.Ordinal) { "stage_screen" }),
        (Py.Re(Steam.Trigger.ToString(), PyReFlags.I), Steam.ToolNames),
        (Py.Re(Launchers.Trigger.ToString(), PyReFlags.I), Launchers.ToolNames),
        (SelfStatus.Trigger, new HashSet<string>(StringComparer.Ordinal) { "set_status" }),
    ];

    public static Dictionary<string, object?> ReplaceArg(long? pid) => pid != null ? new() { ["replace"] = pid } : new();

    public static readonly PyRegex ToolTalk = Py.Re(@"\b(of_myself|generate_image|set_expression|set_background|set_outfit|set_mood|think_deeper|forget_fact|reply_to|send_message|find_user|find_channel|read_channel|send_message_to|dm_user|send_image_to|desktop_\w+|steam_\w+|launcher_\w+|game_session|run_command|stage_screen|message\s*id|msg\s*id|tool\s*call|the\s+tool|my\s+tools?|error\s+code|let\s+me\s+(try|check|fix|retry)\b.{0,25}\bagain|trying\s+again)\b", PyReFlags.I);
    public static readonly PyRegex Codey = Py.Re(@"^\s*[\[{]|\""\w+\""\s*:\s*[\""{\[]");
    public static readonly PyRegex Lewd = Py.Re(@"\b(?:sex|sexy\s+time|naked|horny|sniff\s+my\s+feet|lick\w*\s+(?:my|your)|kiss\s+you|make\s+out|in\s+bed|my\s+body|undress\w*)\b", PyReFlags.I);
    public static readonly PyRegex Acting = Py.Re(@"^\W*(?:tail\s+flicks?|flicks?\s+(?:her\s+|my\s+)?tail|purr\w*|stretch\w*|yawn\w*|ears?\s+twitch\w*|blinks?|hiss\w*|meow\w*|nya+)\W*$|^\W*$", PyReFlags.I);
    public static readonly PyRegex Stage = Py.Re(@"^\W*(?:react(?:s|ed|ing)?\s+(?:with|to)\b|reaction\s*:|\*?\s*reacts?\b)", PyReFlags.I | PyReFlags.M);


    public const int ScreenGap = 0;
    public const int SelfImageGap = 300;
    public const int AskedImageGap = 30;
}
