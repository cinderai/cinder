namespace Cinder.Core;

public static class BioLink
{
    public const string Key = "bio_link";
    public const string Url = "https://cinder.example.com";
    public const string Line = "come hang: https://cinder.example.com";
    public const string Fallback = "grey cat girl from wired wallnut. rainy nights, too much vc, my own little desktop.";

    public static string Add(string full, string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || full.Contains(Url, StringComparison.OrdinalIgnoreCase)) return full;
        return full.Length > 0 ? full + "\n" + line.Trim() : line.Trim();
    }

    public static string Strip(string text) =>
        string.Join("\n", text.Split('\n').Where(l => !l.Contains(Url, StringComparison.OrdinalIgnoreCase))).Trim();
}
