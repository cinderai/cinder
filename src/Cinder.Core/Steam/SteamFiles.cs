using System.Text;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public static class Vdf
{
    public static Dictionary<string, object> Parse(string text)
    {
        var at = 0;
        var root = Block(text, ref at, true);
        return root;
    }

    static Dictionary<string, object> Block(string text, ref int at, bool top)
    {
        var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var key = Token(text, ref at);
            if (key == null)
            {
                if (!top) throw new ValueError("vdf ended inside a block");
                return map;
            }
            if (key == "}")
            {
                if (top) throw new ValueError("vdf has a stray }");
                return map;
            }
            var next = Token(text, ref at);
            if (next == null) throw new ValueError("vdf ended after a key");
            if (next == "{") map[key] = Block(text, ref at, false);
            else map[key] = next;
        }
    }

    static string? Token(string text, ref int at)
    {
        while (at < text.Length)
        {
            var c = text[at];
            if (char.IsWhiteSpace(c)) at++;
            else if (c == '/' && at + 1 < text.Length && text[at + 1] == '/')
            {
                while (at < text.Length && text[at] != '\n') at++;
            }
            else break;
        }
        if (at >= text.Length) return null;
        if (text[at] == '{' || text[at] == '}') return text[at++].ToString();
        if (text[at] != '"') throw new ValueError("vdf has an unquoted token");
        at++;
        var sb = new StringBuilder();
        while (at < text.Length && text[at] != '"')
        {
            if (text[at] == '\\' && at + 1 < text.Length)
            {
                at++;
                sb.Append(text[at] switch { 'n' => '\n', 't' => '\t', var o => o });
            }
            else sb.Append(text[at]);
            at++;
        }
        if (at >= text.Length) throw new ValueError("vdf has an open quote");
        at++;
        return sb.ToString();
    }

    public static string? Str(Dictionary<string, object> map, params string[] path)
    {
        object? cur = map;
        foreach (var p in path)
        {
            if (cur is not Dictionary<string, object> d || !d.TryGetValue(p, out cur)) return null;
        }
        return cur as string;
    }

    public static Dictionary<string, object>? Node(Dictionary<string, object> map, params string[] path)
    {
        object? cur = map;
        foreach (var p in path)
        {
            if (cur is not Dictionary<string, object> d || !d.TryGetValue(p, out cur)) return null;
        }
        return cur as Dictionary<string, object>;
    }
}

public sealed record AppManifest(long AppId, string Name, long StateFlags, long SizeOnDisk, long BytesToDownload, long BytesDownloaded, string InstallDir, long BuildId)
{
    public bool Installed => (StateFlags & 4) != 0;

    public bool Busy => (StateFlags & (2 | 256 | 1024)) != 0 || BytesToDownload > BytesDownloaded;

    public bool Paused => (StateFlags & 512) != 0;

    public int Percent => BytesToDownload > 0 ? (int)Math.Min(100, BytesDownloaded * 100 / BytesToDownload) : Installed ? 100 : 0;

    public string State => Paused ? "paused" : Busy ? (Installed ? "updating" : "downloading") : Installed ? "installed" : "incomplete";

    static long Num(Dictionary<string, object> state, string key) => long.TryParse(Vdf.Str(state, key), out var v) ? v : 0;

    public static AppManifest? Parse(string text)
    {
        Dictionary<string, object>? state;
        try
        {
            state = Vdf.Node(Vdf.Parse(text), "AppState");
        }
        catch (ValueError)
        {
            return null;
        }
        if (state == null || Num(state, "appid") <= 0) return null;
        return new AppManifest(Num(state, "appid"), Vdf.Str(state, "name") ?? "", Num(state, "StateFlags"), Num(state, "SizeOnDisk"), Num(state, "BytesToDownload"), Num(state, "BytesDownloaded"), Vdf.Str(state, "installdir") ?? "", Num(state, "buildid"));
    }
}

public static class SteamLibrary
{
    static readonly Regex Name = new(@"^appmanifest_(\d+)\.acf$", RegexOptions.Compiled);

    public static List<AppManifest> Scan(IFileSystem files, string library)
    {
        var apps = Path.Join(library, "steamapps");
        var found = new List<AppManifest>();
        if (!files.IsDir(apps)) return found;
        foreach (var name in files.List(apps))
        {
            if (!Name.IsMatch(name)) continue;
            string text;
            try
            {
                text = files.ReadText(Path.Join(apps, name));
            }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException or PyError)
            {
                continue;
            }
            if (AppManifest.Parse(text) is { } m) found.Add(m);
        }
        return found.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? GameDir(string library, AppManifest m)
    {
        var dir = m.InstallDir;
        if (dir.Length == 0 || dir.Contains('/') || dir.Contains('\\') || dir is "." or ".." || dir.Contains("..")) return null;
        return Path.Join(library, "steamapps", "common", dir);
    }

    public static long Used(IEnumerable<AppManifest> apps) => apps.Sum(a => Math.Max(a.SizeOnDisk, a.BytesDownloaded));
}
