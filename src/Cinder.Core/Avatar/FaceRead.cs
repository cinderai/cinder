using System.Text.RegularExpressions;

namespace Cinder.Core;

public readonly record struct Feeling(string Emotion, int Level, double Score, string Why)
{
    public static readonly Feeling None = new("neutral", 0, 0, "");

    public bool Some => Level > 0;
}

public readonly record struct Heard(Feeling Face, bool Question, bool Loud);

public static class FaceRead
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    sealed record Rule(Cue Cue, Regex Re, bool Words);

    static readonly Rule[] rules = FaceRules.Kaomoji.Select(c => new Rule(c, new Regex(@"(?<![A-Za-z0-9])(?:" + c.Pattern + @")(?![A-Za-z0-9])", RegexOptions.CultureInvariant), false))
        .Concat(FaceRules.Emoji.Select(c => new Rule(c, new Regex(Regex.Escape(c.Pattern), RegexOptions.CultureInvariant), false)))
        .Concat(FaceRules.Raw.Select(c => new Rule(c, new Regex(c.Pattern, Opt), false)))
        .Concat(FaceRules.Words.Select(c => new Rule(c, new Regex(@"(?<![\w'])(?:" + c.Pattern + @")(?![\w'])", Opt), true)))
        .ToArray();

    static readonly Regex[] sarcasm = FaceRules.Sarcasm.Select(p => new Regex(p, Opt)).ToArray();
    static readonly Regex boost = new(@"(?<![\w'])(?:" + FaceRules.Intensifiers + @")(?![\w'])", Opt);
    static readonly Regex stretch = new(@"([a-z])\1{2,}", Opt);
    static readonly Regex bangs = new(@"!{2,}|‼");
    static readonly Regex bang = new(@"!");
    static readonly Regex interrobang = new(@"\?!|!\?|‽|⁉");
    static readonly Regex trail = new(@"\.\.\.|…");
    static readonly Regex word = new(@"[\w']+", RegexOptions.CultureInvariant);
    static readonly Regex insult = new(FaceRules.Insult, Opt);
    static readonly Regex praise = new(FaceRules.Praise, Opt);
    static readonly Regex sentenceEnd = new(@"(?<=[.!?…‼⁉~])\s+|\n+", RegexOptions.CultureInvariant);
    static readonly Regex question = new(@"\?\s*$|^\s*(?:who|what|why|how|when|where|which|do|does|did|can|could|would|will|is|are|should)\b", Opt);

    public static readonly Regex Markers = new(@"\[\s*(" + string.Join("|", Avatar.Emotions.Concat(Avatar.Aliases.Keys).Where(k => Avatar.Tag.Search("[" + k + "]") == null).Distinct().OrderByDescending(k => k.Length)) + @")\s*\]", Opt);

    public static HashSet<string> WordSet(string? text) => word.Matches((text ?? "").ToLowerInvariant()).Select(m => m.Value).Where(w => w.Any(char.IsLetter)).ToHashSet();

    public static string Strip(string text) => Markers.Replace(text, " ");

    public static string? Marker(string? text)
    {
        var found = Markers.Matches(text ?? "");
        return found.Count == 0 ? null : Avatar.Resolve(found[^1].Groups[1].Value);
    }

    public static int LevelOf(double score)
    {
        var level = 0;
        foreach (var at in FaceRules.LevelAt)
            if (score >= at) level++;
        return level;
    }

    static bool Negated(string low, int at)
    {
        var before = word.Matches(low[..at]);
        for (var i = before.Count - 1; i >= 0 && i >= before.Count - FaceRules.NegateWindow; i--)
            if (FaceRules.Negators.Contains(before[i].Value)) return true;
        return false;
    }

    static bool Shouting(string text)
    {
        var letters = text.Where(char.IsLetter).ToList();
        if (letters.Count < FaceRules.ShoutLetters) return false;
        return (double)letters.Count(char.IsUpper) / letters.Count >= FaceRules.ShoutShare;
    }

    public static Dictionary<string, double> Scores(string? text, out List<string> why)
    {
        var notes = new List<string>();
        why = notes;
        var scores = Avatar.Emotions.ToDictionary(e => e, _ => 0.0);
        var raw = text ?? "";
        var low = raw.ToLowerInvariant();
        var work = raw.ToCharArray();
        void Add(string emotion, double weight, string note)
        {
            scores[emotion] += weight;
            notes.Add(note);
        }
        foreach (var rule in rules)
        {
            foreach (Match m in rule.Re.Matches(new string(work)))
            {
                if (m.Length == 0) continue;
                var cue = rule.Cue;
                if (rule.Words && Negated(low, m.Index))
                {
                    var flip = FaceRules.Flip.GetValueOrDefault(cue.Emotion);
                    flip = cue.Flip ?? flip;
                    if (flip != null) Add(flip, cue.Weight * FaceRules.FlipWeight, "not " + m.Value.ToLowerInvariant() + ">" + flip);
                    else why.Add("not " + m.Value.ToLowerInvariant());
                }
                else Add(cue.Emotion, cue.Weight, m.Value.ToLowerInvariant() + ">" + cue.Emotion);
                for (var i = m.Index; i < m.Index + m.Length; i++) work[i] = ' ';
            }
        }
        if (interrobang.IsMatch(raw)) Add("surprised", FaceRules.QuestionBang, "?!");
        if (trail.IsMatch(raw))
        {
            Add("sad", FaceRules.Trail, "...");
            scores["sleepy"] += FaceRules.Trail * 0.85;
        }
        if (sarcasm.Any(r => r.IsMatch(raw)))
        {
            Add("smug", FaceRules.SarcasmSmug + scores["happy"] * FaceRules.SarcasmCarry, "sarcasm");
            scores["happy"] = 0;
        }
        var amp = 1.0;
        if (bangs.IsMatch(raw)) amp *= FaceRules.Bangs;
        else if (bang.IsMatch(raw)) amp *= FaceRules.Bang;
        if (Shouting(raw)) amp *= FaceRules.Shout;
        var lift = Math.Min(FaceRules.BoostMax, Math.Pow(FaceRules.Boost, boost.Matches(raw).Count) * (stretch.IsMatch(raw) ? FaceRules.Stretch : 1));
        amp *= lift;
        if (amp != 1.0) why.Add(Py.F("x%.2f", amp));
        foreach (var k in scores.Keys.ToList()) scores[k] *= amp;
        return scores;
    }

    public static Feeling Read(string? text, string? mood = null)
    {
        var scores = Scores(text, out var why);
        if (mood != null && FaceRules.MoodBias.TryGetValue(mood, out var bias))
            foreach (var (k, m) in bias)
                if (scores.ContainsKey(k)) scores[k] *= m;
        var best = "neutral";
        var top = 0.0;
        foreach (var e in FaceRules.Order)
            if (scores[e] > top + 1e-9)
            {
                best = e;
                top = scores[e];
            }
        var level = LevelOf(top);
        if (level == 0) return Feeling.None with { Score = top, Why = string.Join(" ", why) };
        return new Feeling(best, level, Math.Round(top, 3), string.Join(" ", why));
    }

    public static List<(int Start, string Text)> Sentences(string? text)
    {
        var output = new List<(int, string)>();
        var s = text ?? "";
        var at = 0;
        foreach (Match m in sentenceEnd.Matches(s))
        {
            if (m.Index > at && s[at..m.Index].Trim().Length > 0) output.Add((at, s[at..m.Index]));
            at = m.Index + m.Length;
        }
        if (at < s.Length && s[at..].Trim().Length > 0) output.Add((at, s[at..]));
        if (output.Count == 0) output.Add((0, s));
        return output;
    }

    public static Heard Hear(string? text)
    {
        var raw = text ?? "";
        var loud = Shouting(raw) || bangs.IsMatch(raw) || interrobang.IsMatch(raw);
        var asked = question.IsMatch(raw.Trim());
        if (insult.IsMatch(raw)) return new Heard(new Feeling("annoyed", loud ? 3 : 2, 2.0, "insult"), asked, loud);
        if (praise.IsMatch(raw)) return new Heard(new Feeling("happy", loud ? 3 : 2, 2.0, "praise"), asked, loud);
        var read = Read(raw);
        if (!read.Some) return new Heard(loud ? new Feeling("surprised", 1, 0.6, "loud") : Feeling.None, asked, loud);
        if (!FaceRules.HearMap.TryGetValue(read.Emotion, out var map)) return new Heard(loud ? new Feeling("surprised", 1, 0.6, "loud") : Feeling.None, asked, loud);
        var level = Math.Max(0, Math.Min(3, read.Level + map.Shift));
        if (level == 0) return new Heard(Feeling.None, asked, loud);
        return new Heard(new Feeling(map.Face, level, read.Score, "heard " + read.Why), asked, loud);
    }
}
