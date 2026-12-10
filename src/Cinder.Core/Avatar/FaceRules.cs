namespace Cinder.Core;

public sealed record Cue(string Emotion, double Weight, string Pattern, string? Flip = null);

public static class FaceRules
{
    public static readonly double[] LevelAt = [0.6, 1.5, 2.6];
    public static readonly string[] Order = ["laugh", "annoyed", "surprised", "sad", "smug", "happy", "sleepy"];

    public const double MinHold = 1.2;
    public const int BreakThrough = 2;
    public const double SameGap = 2.5;
    public const double WaitKeep = 2.5;
    public static readonly double[] HoldFor = [0, 1.8, 3.0, 4.5];
    public static readonly double[] HearFor = [0, 1.4, 2.2, 3.2];
    public const double SpeechTail = 1.5;
    public const double SpeechEndGap = 0.35;
    public const double ReadPerChar = 0.045;
    public const double ReadMin = 1.3;
    public const double ListenFor = 4.0;
    public const double HintKeep = 90;
    public const double HintOverlap = 0.6;

    public const int Seed = 1337;
    public const double TickSeconds = 0.1;
    public const double IdleMin = 7;
    public const double IdleMax = 20;
    public const double IdleAfterBusy = 4;
    public const double IdleMsMin = 900;
    public const double IdleMsMax = 1700;
    public static readonly HashSet<int> NightHours = [23, 0, 1, 2, 3, 4];
    public const double NightDroop = 0.6;
    public const double NightDroopMs = 2600;
    public static readonly Dictionary<string, double> IdlePace = new()
    {
        ["hyper"] = 0.6, ["chaotic"] = 0.7, ["curious"] = 0.8, ["sassy"] = 0.9, ["smug"] = 1.0, ["soft"] = 1.0, ["sleepy"] = 1.5,
    };
    public static readonly Dictionary<string, (string Face, double Weight)[]> Idle = new()
    {
        ["hyper"] = [("happy", 3), ("surprised", 1), ("laugh", 0.5)],
        ["chaotic"] = [("laugh", 2), ("surprised", 1.5), ("smug", 1), ("happy", 1)],
        ["curious"] = [("happy", 2), ("surprised", 1), ("smug", 0.5)],
        ["sassy"] = [("smug", 1), ("annoyed", 1), ("happy", 0.5)],
        ["smug"] = [("happy", 1), ("smug", 1)],
        ["soft"] = [("smug", 0.5), ("happy", 1), ("sleepy", 0.3)],
        ["sleepy"] = [("sleepy", 1), ("happy", 0.5)],
        [""] = [("happy", 2), ("smug", 1), ("sleepy", 0.4)],
    };

    public static readonly Dictionary<string, Dictionary<string, double>> MoodBias = new()
    {
        ["hyper"] = new() { ["happy"] = 1.25, ["laugh"] = 1.25, ["surprised"] = 1.2, ["sleepy"] = 0.6 },
        ["smug"] = new() { ["smug"] = 1.35, ["sad"] = 0.85 },
        ["sleepy"] = new() { ["sleepy"] = 1.5, ["happy"] = 0.85, ["laugh"] = 0.85, ["surprised"] = 0.8 },
        ["sassy"] = new() { ["smug"] = 1.25, ["annoyed"] = 1.2 },
        ["curious"] = new() { ["surprised"] = 1.25 },
        ["chaotic"] = new() { ["laugh"] = 1.3, ["surprised"] = 1.2 },
        ["soft"] = new() { ["happy"] = 1.35, ["sad"] = 1.1, ["annoyed"] = 0.75 },
    };

    public static readonly Dictionary<string, string?> Flip = new()
    {
        ["happy"] = "sad", ["laugh"] = "annoyed", ["smug"] = null, ["sad"] = null, ["annoyed"] = null, ["sleepy"] = null, ["surprised"] = "smug",
    };
    public const double FlipWeight = 0.7;
    public const int NegateWindow = 3;
    public static readonly HashSet<string> Negators =
    [
        "not", "no", "never", "dont", "don't", "doesnt", "doesn't", "didnt", "didn't", "isnt", "isn't", "aint", "ain't", "cant", "can't",
        "wont", "won't", "wasnt", "wasn't", "arent", "aren't", "hardly", "barely", "without", "nothing", "neither", "nor",
    ];

    public const double Bang = 1.15;
    public const double Bangs = 1.35;
    public const double Shout = 1.3;
    public const double Stretch = 1.15;
    public const double Boost = 1.15;
    public const double BoostMax = 1.45;
    public static readonly string Intensifiers = @"so|sooo+|really|very|super|extremely|literally|hella|mega|insanely|totally|absolutely";
    public const double ShoutShare = 0.6;
    public const int ShoutLetters = 6;

    public const double SarcasmSmug = 1.6;
    public const double SarcasmCarry = 0.6;
    public static readonly string[] Sarcasm =
    [
        @"/s\b", @"\bgreat,? just great\b", @"\boh (great|wonderful|joy|perfect|fantastic)\b", @"\byeah,? right\b", @"\bsure,? jan\b",
        @"\bwow,? thanks\b", @"\bthanks a lot\b", @"\blove that for (me|you)\b", @"\bcool cool cool\b", @"\bhow fun\b",
        @"\bwhat a (surprise|shock)\b", @"\blucky me\b", @"\bso glad i asked\b", @"\bwow,? (genius|amazing)\b", @"\bnice going\b",
    ];

    public static readonly Cue[] Kaomoji =
    [
        new("annoyed", 1.6, @">:\("), new("smug", 1.4, @">:\)"), new("sad", 1.8, @"T_T"), new("sad", 1.8, @";_;"), new("sad", 1.6, @":'\("),
        new("annoyed", 1.4, @"-_-"), new("annoyed", 1.3, @"-\.-"), new("annoyed", 1.2, @">_<"), new("annoyed", 1.0, @"ಠ_ಠ"),
        new("surprised", 1.5, @"[oO0]_[oO0]"), new("surprised", 1.3, @"[oO]\.[oO]"), new("happy", 1.4, @"\^_\^"), new("happy", 1.3, @"\^\^"),
        new("happy", 1.2, @":\)"), new("happy", 1.2, @"=\)"), new("happy", 1.5, @":D"), new("happy", 1.3, @":3"), new("happy", 1.2, @"<3"),
        new("laugh", 1.6, @"[xX]D+"), new("smug", 1.3, @";\)"), new("smug", 1.2, @";3"), new("smug", 1.2, @":[pP]"), new("smug", 1.2, @";[pP]"),
        new("sad", 1.4, @":\("), new("surprised", 1.3, @":[oO]"), new("annoyed", 1.0, @":/(?!/)"), new("sleepy", 1.2, @"[zZ]_[zZ]"),
        new("happy", 1.2, @"\(:"), new("happy", 1.3, @"owo|uwu"),
    ];

    public static readonly Cue[] Raw = [new("smug", 1.0, @"(?<=\w)~+(?=\s|$)")];

    public static readonly Cue[] Emoji =
    [
        new("laugh", 2.0, "🤣"), new("laugh", 1.8, "😂"), new("laugh", 1.6, "💀"), new("laugh", 1.4, "😆"), new("laugh", 1.3, "😹"),
        new("happy", 1.4, "😊"), new("happy", 1.4, "😄"), new("happy", 1.3, "😁"), new("happy", 1.6, "🥰"), new("happy", 1.5, "😍"),
        new("happy", 1.3, "❤"), new("happy", 1.3, "💕"), new("happy", 1.2, "💖"), new("happy", 1.0, "✨"), new("happy", 1.1, "😸"),
        new("happy", 1.1, "🙂"), new("happy", 1.3, "🥳"), new("happy", 1.0, "👍"),
        new("smug", 1.6, "😏"), new("smug", 1.4, "😼"), new("smug", 1.2, "😈"), new("smug", 1.0, "🙃"), new("smug", 1.0, "😎"),
        new("sad", 1.6, "😢"), new("sad", 2.0, "😭"), new("sad", 1.4, "🥺"), new("sad", 1.6, "💔"), new("sad", 1.3, "😞"), new("sad", 1.2, "😿"),
        new("surprised", 1.6, "😮"), new("surprised", 1.8, "😱"), new("surprised", 1.6, "😲"), new("surprised", 1.8, "🤯"), new("surprised", 1.4, "😳"),
        new("surprised", 1.2, "‼"), new("surprised", 1.2, "⁉"),
        new("sleepy", 1.6, "😴"), new("sleepy", 1.6, "🥱"), new("sleepy", 1.4, "💤"), new("sleepy", 1.2, "😪"),
        new("annoyed", 1.8, "😠"), new("annoyed", 2.0, "😡"), new("annoyed", 1.4, "🙄"), new("annoyed", 1.5, "😤"), new("annoyed", 1.3, "😒"), new("annoyed", 2.0, "🤬"),
    ];

    public static readonly Cue[] Words =
    [
        new("laugh", 2.4, @"\[laugh(?:s|ing)?\]"), new("laugh", 2.4, @"\*\s*(?:laughs?|laughing|cackles?)\s*\*"),
        new("laugh", 2.4, @"a?(?:ha){3,}h?|(?:he){3,}h?|bahaha\w*|ahaha\w*"), new("laugh", 1.4, @"a?(?:ha){2}h?"),
        new("laugh", 1.7, @"lmf?ao+|rofl|lmfaoo+"), new("laugh", 1.0, @"lol+|lul|kek"), new("laugh", 1.5, @"i'?m (?:dead|dying|crying)|dying|pf+t+"),
        new("laugh", 1.2, @"hilarious|so funny"),

        new("happy", 1.4, @"\[(?:giggle|aww)(?:s|ing)?\]"), new("happy", 1.3, @"\*\s*(?:giggles?|smiles?|grins?|beams?)\s*\*"),
        new("happy", 1.2, @"hehe+|teehee"), new("happy", 1.3, @"yay+|yipp?ee+|woo+h?o*|yess+|let'?s go+|lfg"),
        new("happy", 1.1, @"love|loving|adore|aww+|cute|cutie|adorable|sweet|wholesome"),
        new("happy", 1.0, @"nice|awesome|amazing|great|cool|fun|glad|happy|excited|best|perfect|fantastic|wonderful|yummy|tasty"),
        new("happy", 1.0, @"thanks|thank you|ty|thx|proud|good job|well done|can'?t wait|congrats|welcome back"),
        new("happy", 0.6, @"hi+|hey+|hello|heya|yo|good morning|morning"), new("happy", 0.9, @"funny", "annoyed"),

        new("smug", 1.4, @"\[hmm+\]|\*\s*(?:smirks?|hmm+)\s*\*"), new("smug", 1.3, @"heh|hmph? hmph|nice try|skill issue|cope|imagine|too easy|ez|gg ez"),
        new("smug", 1.1, @"obviously|of course|naturally|as expected|told you|i told you|i win|i won|you wish|not even close|try again|predictable|called it"),
        new("smug", 1.0, @"i know|i'?m (?:the best|better|right|always right)|bow down|peasant|mere mortal"), new("smug", 0.9, @"maybe|perhaps|we'?ll see|or not|hmm+"),

        new("sad", 1.6, @"\[sighs?\]|\*\s*sighs?\s*\*"), new("sad", 1.5, @"sad|sadge|cry|crying|cried|tears|heartbroken|depressed|lonely|miss (?:you|him|her|them|it)"),
        new("sad", 1.2, @"sorry|unfortunately|oh no|nooo+|rip|it hurts|hurts|alone|nobody|lost|died|dead (?:cat|dog)|aw man|sigh|i wish|pain"),
        new("sad", 0.8, @"sucks|bummer|meh"),

        new("surprised", 1.8, @"\[gasps?\]|\*\s*gasps?\s*\*"), new("surprised", 1.6, @"wait what|what the|no way|you'?re kidding|holy|omg|oh my god|oh my gosh|wtf"),
        new("surprised", 1.2, @"whoa+|woah+|wow+|huh|surprised|shocked|surprising|really\?+|seriously|for real|fr\?|excuse me\?|what\?+"), new("surprised", 0.8, @"oh|ooh+|wait"),

        new("sleepy", 1.5, @"\*\s*yawns?\s*\*|yawn\w*|zzz+|sleepy|so tired|exhausted|eepy|eep"), new("sleepy", 1.0, @"tired|sleep|nap|bed|bedtime|five more minutes|5 more minutes|mm+h?|late"),

        new("annoyed", 1.6, @"shut up|stfu|leave me alone|go away|how dare|rude|annoying|so done|i'?m done|hate|pissed|furious"),
        new("annoyed", 1.3, @"ugh+|tch|hmph|bruh|seriously\?|stop it|stop|excuse me|mad|angry|grr+|stupid|dumb|idiot|worst|why would you"),
        new("annoyed", 0.8, @"whatever|fine\.|ok and\??|k\."),
    ];

    public const double QuestionBang = 1.2;
    public const double Trail = 0.35;

    public static readonly string Insult = @"\b(?:you(?:'?re| are)? (?:so |such an? |a )?(?:dumb|stupid|annoying|useless|trash|cringe|mid|bad|ugly|weird|idiot|loser|clown)|shut up|stfu|you suck|bad bot|stupid bot|dumb bot|go away|nobody asked|(?:i )?hate you|stfu cinder|kys)\b";
    public static readonly string Praise = @"\b(?:good girl|good kitty|good job|well done|love you|ily|you'?re (?:so )?(?:cute|smart|funny|the best|amazing|cool|adorable|great|pretty)|thank(?:s| you)|ty cinder|proud of you|best (?:girl|cat|kitty|bot)|nice one|you'?re right|you were right|i missed you|missed you)\b";
    public static readonly Dictionary<string, (string Face, int Shift)> HearMap = new()
    {
        ["laugh"] = ("happy", 0), ["happy"] = ("happy", 0), ["sad"] = ("sad", 0), ["smug"] = ("smug", -1),
        ["surprised"] = ("surprised", 0), ["sleepy"] = ("sleepy", -1),
    };
    public const double LoudBlipMs = 700;

    public static readonly Dictionary<string, string> Emote = new() { ["annoyed"] = "anger" };
}
