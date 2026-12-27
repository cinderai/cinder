using System.Globalization;

namespace Cinder.Core;

public sealed record Rule(string Kind)
{
    public static readonly Lazy<IReadOnlyDictionary<string, Rule>> All = new(() =>
    {
        using var stream = typeof(Rule).Assembly.GetManifestResourceStream("settings.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!.ToDictionary(kv => kv.Key, kv => new Rule(kv.Value));
    });

    public bool List => Kind is "ids" or "words" or "tools";
    public bool Switch => Kind == "switch";
    public bool Number => Kind.Contains("..");
    public string[]? Choices => Kind.Contains('|') ? Kind.Split('|') : null;

    public static string[] Items(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string Clean(string value)
    {
        value = Py.Strip(value);
        if (Switch) return Settings.Switch(value) is { } on ? on ? "1" : "0" : value;
        if (Choices != null || Kind == "tools") return Py.Lower(value);
        return value;
    }

    public string? Wrong(string value)
    {
        if (Switch) return Settings.Switch(value) == null ? "should be on or off" : null;
        if (Choices is { } choices) return choices.Contains(value) ? null : "should be one of " + string.Join(", ", choices);
        if (Number)
        {
            var whole = Kind.StartsWith("int ", StringComparison.Ordinal);
            var ends = (whole ? Kind[4..] : Kind).Split("..").Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            var ok = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && (!whole || n == Math.Floor(n));
            if (!ok) return whole ? "should be a whole number" : "should be a number";
            return n < ends[0] || n > ends[1] ? Py.F("should be between %s and %s", Short(ends[0]), Short(ends[1])) : null;
        }
        if (Kind == "ids")
            return Items(value).FirstOrDefault(x => !long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) is { } bad
                ? Py.F("should be ids separated by commas, %s isn't one. Turn on Developer Mode in Discord, right click it and copy the id", bad) : null;
        if (Kind == "tools")
            return Items(value).FirstOrDefault(x => !Tools.Known(x)) is { } odd
                ? Py.F("has %s in it, that's not a tool or a group. Groups are %s", odd, string.Join(", ", Tools.Groups.Keys)) : null;
        if (Kind == "duration") return System.Text.RegularExpressions.Regex.IsMatch(value, "^(-1|([0-9]+(s|m|h))+)$") ? null : "should be a time like 30m or 2h, or -1";
        if (Kind == "zone") return TimeZoneInfo.TryFindSystemTimeZoneById(value, out _) ? null : "should be a time zone name like Europe/Berlin";
        if (Kind.StartsWith("text ", StringComparison.Ordinal) && value.Length > int.Parse(Kind[5..], CultureInfo.InvariantCulture)) return Py.F("is too long, the limit is %s characters", Kind[5..]);
        return null;
    }

    static string Short(double n) => n.ToString(CultureInfo.InvariantCulture);
}
