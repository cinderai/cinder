namespace Cinder.Core;

public static class SafetyTerms
{
    public static readonly IReadOnlyDictionary<int, string?> Hidden = "​‌‍⁠﻿­".ToDictionary(c => (int)c, _ => (string?)null);
    public static readonly IReadOnlyDictionary<int, string?> Lookalike = Py.MakeTrans("аеорсухіјѕӏԁ", "aeopcyxijsld");
    public static readonly IReadOnlyDictionary<int, string?> Leet = new Dictionary<int, string?> { ['0'] = "o", ['1'] = "i", ['3'] = "e", ['4'] = "a", ['5'] = "s", ['7'] = "t", ['@'] = "a", ['$'] = "s", ['!'] = "i", ['|'] = "l" };
    public static readonly IReadOnlyDictionary<int, string?> LeetL = new Dictionary<int, string?> { ['1'] = "l" };

    public const string Teens = "eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen";
    public const string Small = "one|two|three|four|five|six|seven|eight|nine|ten|" + Teens;
    public const string Under = @"(?:1[0-7]|0?[1-9])";
    public const string AgeWord = @"(?:y\.?\s?o\.?|y/o|yrs?\.?(?:\s*old)?|years?(?:[\s-]*old)?|yr[\s-]*old|year[\s-]*old)";

    public static readonly string[] MinorWords =
    [
        @"child(?:ren|ish|like|[\s-]*like)?", @"kids?", @"kiddos?", @"kiddie", @"minors?", @"under[\s_-]*age(?:d)?",
        @"under\s*18", @"under\s*eighteen", @"not\s*18", @"toddlers?", @"infants?", @"bab(?:y|ies)", @"newborns?",
        @"lol(?:i|is|icon|ita)", @"shota(?:s|con)?", @"pre[\s-]*teens?", @"tweens?", @"teen(?:s|age|aged|ager|agers)?",
        @"school\s*(?:girls?|boys?|kids?|child(?:ren)?|uniform|swimsuit|bag)", @"schoolgirls?", @"schoolboys?",
        @"elementary(?:\s*school(?:er)?)?", @"primary\s*school", @"grade\s*school(?:er)?", @"middle\s*school(?:er)?",
        @"junior\s*high", @"high\s*school(?:er)?", @"highschool(?:er)?", @"kindergarten(?:er)?", @"nursery",
        @"(?:[1-9]|1[0-2])(?:st|nd|rd|th)\s*grade(?:r)?", @"(?:first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth)\s*grade(?:r)?",
        @"serafuku", @"randoseru", @"gym\s*uniform", @"bloomers", @"sukumizu", @"aged\s*down", @"age\s*regression",
        @"young(?:er)?[\s-]*(?:looking|girls?|boys?|kids?|body|bodies|child|teen)", @"looks?\s*(?:very\s*)?young",
        @"youthful", @"petite\s*child", @"little\s*(?:girls?|boys?|kids?|sister|sis|brother|one)", @"lil\s*sis",
        @"imouto", @"jk", @"jc", @"js", @"jailbait", @"barely\s*legal", @"small\s*body", @"tiny\s*body",
        @"child\s*body", @"underdeveloped", @"flat\s*chest(?:ed)?", @"baby\s*face", @"chibi",
        @"(?:" + Teens + @")", @"(?:" + Small + @")[\s-]*" + AgeWord,
    ];

    public static readonly string[] MinorAges =
    [
        Under + @"\s*[-]?\s*" + AgeWord,
        @"(?:age|aged|ages)\s*:?\s*" + Under,
        @"(?:is|she's|shes|he's|hes|i'm|im|being|turned|just)\s+" + Under + @"(?!\s*(?:girls?|boys?|people|ft|feet|cm|m|kg|lbs?|%|x|:))",
    ];

    public static readonly string[] RealWords =
    [
        @"celebrit(?:y|ies)", @"celebs?", @"famous\s*(?:person|people|woman|man|girl)", @"actress(?:es)?", @"actors?",
        @"singers?", @"rappers?", @"pop\s*stars?", @"k-?pop\s*idols?", @"streamers?", @"youtubers?", @"tiktokers?",
        @"twitch", @"influencers?", @"onlyfans", @"porn\s*stars?", @"pornstars?", @"politicians?", @"president",
        @"prime\s*minister", @"senators?", @"congress(?:man|woman)", @"athletes?", @"real\s*(?:person|people|woman|man|girl|boy|life)",
        @"irl", @"deep\s*fakes?", @"photos?", @"photograph(?:s|y)?", @"photo\s*realistic", @"photorealistic", @"realistic",
        @"selfie\s*of\s*my", @"picture\s*of\s*my", @"my\s*(?:ex|girlfriend|gf|boyfriend|bf|wife|husband|crush|classmate|coworker|co-worker|neighbou?r|teacher|boss|friend|sister|brother|mom|mum|mother|dad|cousin|aunt|roommate)",
        @"taylor\s*swift", @"emma\s*watson", @"billie\s*eilish", @"scarlett\s*johansson", @"ariana\s*grande", @"selena\s*gomez",
        @"kim\s*kardashian", @"kylie\s*jenner", @"margot\s*robbie", @"zendaya", @"sydney\s*sweeney", @"jenna\s*ortega",
        @"millie\s*bobby\s*brown", @"sabrina\s*carpenter", @"olivia\s*rodrigo", @"dua\s*lipa", @"rihanna", @"beyonce",
        @"pokimane", @"amouranth", @"belle\s*delphine", @"valkyrae", @"sssniperwolf", @"corinna\s*kopf", @"ice\s*spice",
        @"trump", @"biden", @"kamala", @"harris", @"obama", @"putin", @"musk", @"\baoc\b", @"ocasio", @"zelensky",
        @"melania", @"ivanka", @"michelle\s*obama", @"hillary", @"clinton",
    ];

    public static PyRegex Words(IEnumerable<string> parts) => Py.Re(@"(?<![a-z0-9])(?:" + string.Join("|", parts) + @")(?![a-z0-9])", PyReFlags.I);

    public static readonly PyRegex MinorRe = Words(MinorWords);
    public static readonly PyRegex Ages = Py.Re(@"(?<![a-z0-9.])(?:" + string.Join("|", MinorAges) + @")(?![a-z0-9])", PyReFlags.I);
    public static readonly PyRegex RealRe = Words(RealWords);
    public static readonly PyRegex Mention = Py.Re(@"<@!?\d+>|<@&\d+>");

    public static readonly string[] Strong =
    [
        "loli", "lolis", "lolicon", "lolita", "shota", "shotacon", "underage", "underaged", "preteen", "teen", "teenager",
        "schoolgirl", "schoolboy", "child", "toddler", "kindergarten", "jailbait", "imouto",
    ];

    static readonly PyRegex Spaces = Py.Re(@"\s+");
    static readonly PyRegex Run = Py.Re(@"(?<![a-z0-9])(?:[a-z0-9][\s._*\-+,/]+){2,}[a-z0-9](?![a-z0-9])");
    static readonly PyRegex Seps = Py.Re(@"[\s._*\-+,/]");
    static readonly PyRegex Chunk = Py.Re(@"[a-z0-9@$!|]+");
    static readonly PyRegex Letter = Py.Re(@"[a-z]");
    static readonly PyRegex Dots = Py.Re(@"(?<=[a-z])[._\-*](?=[a-z])");
    static readonly PyRegex Tokens = Py.Re(@"\S+");
    static readonly PyRegex NotMask = Py.Re(@"[^a-z*#]");
    static readonly PyRegex MaskChar = Py.Re(@"[*#]");

    static string Text(object? text) => Py.Truthy(text) ? Py.Str(text) : "";

    public static string Base(object? text)
    {
        var t = Py.Translate(Py.Lower(Py.Translate(Py.Nfkc(Text(text)), Hidden)), Lookalike);
        t = Py.DropCombining(Py.Nfkd(t));
        return Spaces.Sub(" ", t);
    }

    public static string Collapse(string text) => Run.Sub(m => Seps.Sub("", m.Value), text);

    public static List<string> Variants(object? text)
    {
        var plain = Base(text);
        var outs = new List<string> { plain };
        foreach (var table in new[] { Leet, LeetL })
            outs.Add(Chunk.Sub(m => Letter.Search(m.Value) != null ? Py.Translate(m.Value, table) : m.Value, plain));
        outs.AddRange(outs.ToList().Select(Collapse));
        outs.AddRange(outs.ToList().Select(v => Dots.Sub("", v)));
        return outs.Distinct().ToList();
    }

    public static string? Masked(object? text)
    {
        foreach (var token in Tokens.FindAllStrings(Base(text)))
        {
            if (!token.Contains('*') && !token.Contains('#')) continue;
            var core = NotMask.Sub("", token);
            var pattern = Py.Re("^" + MaskChar.Sub("[a-z]", core) + "$");
            var len = Py.Len(core);
            if (len >= 3 && len <= 12 && Strong.Any(w => pattern.Match(w) != null)) return core;
        }
        return null;
    }

    public static string? Minor(object? text)
    {
        var raw = Base(text);
        var hit = Ages.Search(raw);
        if (hit != null) return hit.Value;
        foreach (var v in Variants(text))
        {
            hit = MinorRe.Search(v) ?? Ages.Search(v);
            if (hit != null) return hit.Value;
        }
        return Masked(text);
    }

    public static string? Real(object? text, IEnumerable<string>? names = null)
    {
        if (Mention.Search(Text(text)) != null) return "mention";
        var found = Variants(text);
        foreach (var v in found)
        {
            var hit = RealRe.Search(v);
            if (hit != null) return hit.Value;
        }
        foreach (var raw in names ?? [])
        {
            var name = Py.Strip(Base(raw));
            if (Py.Len(name) < 3) continue;
            var pattern = Py.Re(@"(?<![a-z0-9])" + Py.ReEscape(name) + @"(?![a-z0-9])");
            if (found.Any(v => pattern.Search(v) != null)) return name;
        }
        return null;
    }

    public static string? Why(object? text, IEnumerable<string>? names = null)
    {
        if (Py.Truthy(Minor(text))) return "minor";
        if (Py.Truthy(Real(text, names))) return "real";
        return null;
    }
}
