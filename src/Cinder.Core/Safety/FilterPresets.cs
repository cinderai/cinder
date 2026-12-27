using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed class FilterPreset
{
    public string Id { get; init; } = "";
    public string Label { get; set; } = "";
    public bool Soft { get; init; }
    public bool Default { get; init; }
    public bool Locked { get; init; }
    public string Kind { get; init; } = "patterns";
    public List<Regex> Patterns { get; } = [];

    static readonly TimeSpan limit = TimeSpan.FromMilliseconds(150);

    public static Regex? Compile(string pattern)
    {
        try
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, limit);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static Regex? Word(string word, bool whole)
    {
        var body = Regex.Escape(word.Trim());
        if (body.Length == 0) return null;
        return Compile(whole ? @"(?<![\p{L}\p{N}])" + body + @"(?![\p{L}\p{N}])" : body);
    }

    public bool Hits(string text, IEnumerable<string> views)
    {
        foreach (var re in Patterns)
        {
            try
            {
                if (re.IsMatch(text)) return true;
                foreach (var v in views)
                    if (re.IsMatch(v)) return true;
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }
        return false;
    }

    public static List<string> Ids()
    {
        using var stream = typeof(FilterPreset).Assembly.GetManifestResourceStream("filter-presets.json")!;
        return JsonNode.Parse(stream)!["presets"]!.AsArray().Select(p => (string)p!["id"]!).ToList();
    }

    public static List<FilterPreset> Load(string defaultsJson, string defaultSlurs, string? overrideJson, string? extraSlurs, Action<string> note)
    {
        var all = new List<FilterPreset>();
        Read(defaultsJson, true);
        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            try
            {
                Read(overrideJson, false);
            }
            catch (Exception err) when (err is System.Text.Json.JsonException or InvalidOperationException)
            {
                note("filter: presets override file is not valid json, ignored");
            }
        }
        var slurs = all.FirstOrDefault(p => p.Kind == "slurs");
        if (slurs != null)
            foreach (var line in (defaultSlurs + "\n" + (extraSlurs ?? "")).Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith('#')) continue;
                if (Compile(t) is { } re) slurs.Patterns.Add(re);
                else note("filter: bad slur pattern skipped");
            }
        return all;

        void Read(string json, bool shipped)
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["presets"] is not JsonArray list) return;
            foreach (var node in list)
            {
                if (node is not JsonObject o || o["id"]?.GetValue<string>() is not { Length: > 0 } id) continue;
                var found = all.FirstOrDefault(p => p.Id == id);
                if (found == null)
                {
                    found = new FilterPreset
                    {
                        Id = id,
                        Label = o["label"]?.GetValue<string>() ?? id,
                        Soft = o["soft"]?.GetValue<bool>() ?? true,
                        Default = o["default"]?.GetValue<bool>() ?? !shipped,
                        Locked = shipped && (o["locked"]?.GetValue<bool>() ?? false),
                        Kind = shipped ? o["kind"]?.GetValue<string>() ?? "patterns" : "patterns",
                    };
                    all.Add(found);
                }
                else if (shipped) continue;
                else if (!found.Locked && o["label"]?.GetValue<string>() is { Length: > 0 } label) found.Label = label;
                if (found.Locked && !shipped) continue;
                foreach (var key in new[] { "patterns", "extra_patterns" })
                    if (o[key] is JsonArray pats)
                        foreach (var p in pats)
                            if (p?.GetValue<string>() is { Length: > 0 } s && Compile(s) is { } re) found.Patterns.Add(re);
                foreach (var key in new[] { "words", "extra_words" })
                    if (o[key] is JsonArray words)
                        foreach (var w in words)
                            if (w?.GetValue<string>() is { Length: > 0 } s && Word(s, true) is { } re) found.Patterns.Add(re);
            }
        }
    }
}
