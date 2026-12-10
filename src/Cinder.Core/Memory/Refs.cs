using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class Refs
{
    public static string Dir => Path.Join(Config.Root, "data", "refs");
    public const int MaxBytes = 4 * 1024 * 1024;
    public static int MaxFiles { get; set; } = 20;
    public const int Used = 4;

    public static readonly Dictionary<string, byte[]> Kinds = new()
    {
        [".png"] = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a],
        [".jpg"] = [0xff, 0xd8, 0xff],
        [".jpeg"] = [0xff, 0xd8, 0xff],
        [".webp"] = "RIFF"u8.ToArray(),
    };

    public static readonly (bool Enabled, double Scale) Defaults = (true, 0.6);

    static readonly PyRegex NameRe = Py.Re(@"[\w.-]{1,80}");

    public static string? Kind(byte[] data)
    {
        if (data.AsSpan().StartsWith(Kinds[".png"])) return ".png";
        if (data.AsSpan().StartsWith(Kinds[".jpg"])) return ".jpg";
        if (data.AsSpan().StartsWith("RIFF"u8) && data.Length >= 12 && data.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
        return null;
    }

    public static string Suffix(string name)
    {
        var start = 0;
        while (start < name.Length && name[start] == '.') start++;
        var dot = name.LastIndexOf('.');
        return dot > start ? name[dot..] : "";
    }

    public static List<string> Files(string? folder = null)
    {
        folder ??= Dir;
        if (!Directory.Exists(folder)) return [];
        var found = new List<(double MTime, string Name, string Path)>();
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            var name = Path.GetFileName(path);
            if (!File.Exists(path) || !Kinds.ContainsKey(Py.Lower(Suffix(name)))) continue;
            found.Add((MTime(path), name, path));
        }
        return Py.Sorted(found, p => (p.MTime, p.Name), true, Comparer<(double, string)>.Create((a, b) =>
        {
            var c = a.Item1.CompareTo(b.Item1);
            return c != 0 ? c : Py.Compare(a.Item2, b.Item2);
        })).Select(p => p.Path).ToList();
    }

    static double Clamp(double x)
    {
        var low = x < 1.0 ? x : 1.0;
        return low > 0.0 ? low : 0.0;
    }

    static double MTime(string path) => (File.GetLastWriteTimeUtc(path) - DateTime.UnixEpoch).Ticks / 1e7;

    public static List<JsonObject> ListRefs(string? folder = null) =>
        Files(folder).Select(p => new JsonObject
        {
            ["name"] = Path.GetFileName(p),
            ["bytes"] = new FileInfo(p).Length,
            ["mtime"] = (long)Math.Truncate(MTime(p)),
        }).ToList();

    public static List<string> LoadRefs(string? folder = null, int count = Used)
    {
        var output = new List<string>();
        foreach (var p in Files(folder))
        {
            if (output.Count >= count) break;
            byte[] data;
            try
            {
                data = File.ReadAllBytes(p);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            if (data.Length > 0 && data.Length <= MaxBytes && Kind(data) != null) output.Add(Convert.ToBase64String(data));
        }
        return output;
    }

    public static string SaveRef(byte[] data, string? folder = null, IClock? clock = null, ISecrets? secrets = null)
    {
        if (data == null || data.Length == 0 || data.Length > MaxBytes) throw new ValueError("picture has to be under 4 MB");
        var ext = Kind(data) ?? throw new ValueError("png, jpeg or webp only");
        folder ??= Dir;
        if (Files(folder).Count >= MaxFiles) throw new ValueError(Py.F("already %d references, delete one first", MaxFiles));
        Directory.CreateDirectory(folder);
        var now = (clock ?? SystemClock.Instance).Time();
        var name = Py.F("ref-%d-%s%s", (long)(now * 1000), Py.Hex((secrets ?? SystemSecrets.Instance).TokenBytes(3)), ext);
        var tmp = Path.Join(folder, name + ".part");
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, Path.Join(folder, name), true);
        return name;
    }

    public static string SafeName(object? name)
    {
        var text = name as string ?? (name == null ? "" : Py.Str(name));
        if (NameRe.FullMatch(text) == null || text.StartsWith('.') || !Kinds.ContainsKey(Py.Lower(Suffix(text)))) throw new ValueError("bad name");
        return text;
    }

    public static byte[] ReadRef(object? name, string? folder = null)
    {
        var path = Path.Join(folder ?? Dir, SafeName(name));
        if (!File.Exists(path)) throw new PyError("FileNotFoundError", Py.Str(name));
        return File.ReadAllBytes(path);
    }

    public static bool DeleteRef(object? name, string? folder = null)
    {
        var path = Path.Join(folder ?? Dir, SafeName(name));
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public static JsonObject Settings(string? folder = null)
    {
        var output = new JsonObject { ["enabled"] = Defaults.Enabled, ["scale"] = Defaults.Scale };
        JsonNode? saved;
        try
        {
            saved = PyJson.Loads(File.ReadAllText(Path.Join(folder ?? Dir, "settings.json"), new System.Text.UTF8Encoding(false, true)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValueError or System.Text.DecoderFallbackException)
        {
            return output;
        }
        if (saved is JsonObject dict)
        {
            var enabled = dict.TryGetPropertyValue("enabled", out var en) ? PyJson.ToPlain(en) : null;
            if (enabled is bool b) output["enabled"] = b;
            var scale = dict.TryGetPropertyValue("scale", out var sc) ? PyJson.ToPlain(sc) : null;
            if (scale is long or double) output["scale"] = Clamp(Py.Float(scale));
        }
        return output;
    }

    public static JsonObject SaveSettings(bool? enabled = null, double? scale = null, string? folder = null)
    {
        var output = Settings(folder);
        if (enabled != null) output["enabled"] = enabled.Value;
        if (scale != null) output["scale"] = Clamp(scale.Value);
        folder ??= Dir;
        Directory.CreateDirectory(folder);
        var tmp = Path.Join(folder, "settings.json.part");
        File.WriteAllText(tmp, Py.JsonDumps(output));
        File.Move(tmp, Path.Join(folder, "settings.json"), true);
        return output;
    }
}
