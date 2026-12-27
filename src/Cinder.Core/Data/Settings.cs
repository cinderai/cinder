using System.Globalization;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record Setting(string Name, string Default, string Help, string Section)
{
    static readonly string[] yesNo = ["IMAGE_NEGATIVE"];

    public Rule? Rule => Rule.All.Value.GetValueOrDefault(Name);
    public bool Flag => Rule is { } rule ? rule.Switch : Default is "on" or "off" && Choices == null || yesNo.Contains(Name);
    public bool Number => Rule is { } rule ? rule.Number : Choices == null && double.TryParse(Default, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    public string[]? Choices => Name switch
    {
        "IMAGE_OFFLOAD" => ["on", "off", "full", "1", "0"],
        "WHISPER_DEVICE" => ["auto", "cuda", "cpu"],
        "TRAIN_PROMOTE" => ["merge", "adapter"],
        _ => Rule?.Choices,
    };
}

public sealed partial class Settings
{
    static readonly Lazy<IReadOnlyDictionary<string, Setting>> all = new(Parse);
    static readonly string[] envOnly = ["CINDER_ROOT", "CINDER_CONFIG"];
    static readonly Dictionary<string, string> unset = new() { ["CINDER_DESKTOP"] = "on", ["CINDER_SHELL"] = "on" };
    static readonly string[] emptyCounts = ["VISION_MODEL", "BASE_PATH", "TRAIN_LLAMA_DIR"];

    public static readonly HashSet<string> Dashboard = ["TALK_FIRST", "TALK_PRESET", "TALK_REPLIES", "TALK_REACT", "INITIATIVE_GAP", "INITIATIVE_PER_HOUR", "AWARE_JOIN_GREET", "AUTO_SHARE", "CINDER_BRIDGE_SAY", "CINDER_BRIDGE_CHANNEL", "FILTER_MODEL", "TRAIN_AUTO", "TRAIN_MIN_MESSAGES", "TRAIN_MIN_HOURS", "TRAIN_WINDOW_HOURS"];

    public static IReadOnlyDictionary<string, Setting> All => all.Value;
    public static Settings? Current { get; private set; }

    public required string File { get; init; }
    public bool Found { get; init; }
    public string? Unreadable { get; init; }
    public required IReadOnlyDictionary<string, string> InFile { get; init; }
    public required Dictionary<string, string> Values { get; init; }
    public string ConfigPath { get; private set; } = "";
    public bool ConfigFound { get; private set; }
    public Dictionary<string, string> InConfig { get; private set; } = [];
    public Dictionary<string, string> Origin { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> Wrong { get; } = [];

    [GeneratedRegex("^#?([A-Z][A-Z0-9_]*)=(.*)$")]
    private static partial Regex Line();

    static Dictionary<string, Setting> Parse()
    {
        using var stream = typeof(Settings).Assembly.GetManifestResourceStream("cinder.env.example")!;
        using var reader = new StreamReader(stream);
        var found = new Dictionary<string, Setting>();
        var section = "";
        var help = "";
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("# == ", StringComparison.Ordinal)) section = line.Trim('#', '=', ' ');
            else if (Line().Match(line) is { Success: true } m) found[m.Groups[1].Value] = new Setting(m.Groups[1].Value, m.Groups[2].Value, help, section);
            else if (line.StartsWith("# ", StringComparison.Ordinal)) help = line[2..];
        }
        return found;
    }

    public static bool Secret(string name) => name.EndsWith("_TOKEN", StringComparison.Ordinal) || name.EndsWith("_KEY", StringComparison.Ordinal) || name.EndsWith("_SECRET", StringComparison.Ordinal);

    public static bool? Switch(string? value) => Py.Lower(Py.Strip(value ?? "")) switch
    {
        "1" or "on" or "true" or "yes" => true,
        "0" or "off" or "false" or "no" => false,
        _ => null,
    };

    public static bool On(IReadOnlyDictionary<string, string> env, string name) => Switch(env.GetValueOrDefault(name)) ?? true;

    public static Settings Read(string? file = null, IReadOnlyDictionary<string, string>? process = null)
    {
        process ??= file == null ? Env.Process().Values : new Dictionary<string, string>();
        file ??= Path.Join(Config.Root, "cinder.env");
        var inFile = new Dictionary<string, string>();
        string? unreadable = null;
        var found = System.IO.File.Exists(file);
        try
        {
            inFile = Config.ReadEnvFile(file);
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException)
        {
            unreadable = err.Message;
        }
        var values = new Dictionary<string, string>(inFile);
        foreach (var kv in process) values[kv.Key] = kv.Value;
        var read = new Settings { File = file, Found = found, Unreadable = unreadable, InFile = inFile, Values = values };
        foreach (var key in values.Keys) read.Origin[key] = process.ContainsKey(key) ? "environment" : "cinder.env";
        read.Below();
        read.Tidy();
        return read;
    }

    string FindConfig()
    {
        if (Values.GetValueOrDefault("CINDER_CONFIG") is { Length: > 0 } set) return Path.GetFullPath(set, Path.GetDirectoryName(Path.GetFullPath(File))!);
        var beside = Path.Join(Path.GetDirectoryName(Path.GetFullPath(File)), ConfigFile.Name);
        if (!System.IO.File.Exists(beside) && Values.GetValueOrDefault("CINDER_ROOT") is { Length: > 0 } home) return Path.Join(Path.GetFullPath(home), ConfigFile.Name);
        return beside;
    }

    void Below()
    {
        ConfigPath = FindConfig();
        ConfigFound = System.IO.File.Exists(ConfigPath);
        if (!ConfigFound)
        {
            if (Values.GetValueOrDefault("CINDER_CONFIG") is { Length: > 0 }) Wrong.Add(Py.F("CINDER_CONFIG points at %s, but that file isn't there. Make one with: cinder config init", ConfigPath));
            return;
        }
        var (read, wrong) = ConfigFile.Read(ConfigPath);
        foreach (var line in wrong) Wrong.Add(ConfigPath + ": " + line);
        InConfig = read;
        foreach (var (key, value) in read)
        {
            var small = key.ToLowerInvariant();
            if (Secret(key) || envOnly.Contains(key)) Wrong.Add(Py.F("%s belongs in cinder.env, take it out of %s", key, ConfigPath));
            else if (!All.ContainsKey(key)) Wrong.Add(Py.F("%s in %s isn't a setting%s", small, ConfigPath, Near(key) is { } near ? ", did you mean " + near.ToLowerInvariant() + "?" : ""));
            else if (Values.TryGetValue(key, out var above) && (Py.Strip(above).Length > 0 || emptyCounts.Contains(key)))
            {
                if (Py.Strip(above) != Py.Strip(value)) Notes.Add(Py.F("%s is set in %s and in the %s, the %s wins", key, ConfigPath, Origin[key], Origin[key]));
            }
            else
            {
                Values[key] = value;
                Origin[key] = ConfigFile.Name;
            }
        }
    }

    public static string? Near(string key) => Difflib.GetCloseMatches(key, All.Keys, 1, 0.85) is [var near, ..] ? near : null;

    public static string Unset(Setting setting) => unset.GetValueOrDefault(setting.Name, setting.Default);

    public IEnumerable<(Setting Setting, string Value, string From)> Effective()
    {
        foreach (var setting in All.Values)
        {
            var set = Values.TryGetValue(setting.Name, out var value);
            if (setting.Flag && set) value = value == "1" ? "on" : "off";
            yield return (setting, set ? value! : Unset(setting), set ? Origin.GetValueOrDefault(setting.Name, "cinder.env") : "default");
        }
    }

    public static Settings Boot()
    {
        var process = Env.Process().Values;
        var read = Read(null, process);
        read.Apply(process, Environment.SetEnvironmentVariable);
        if (!process.ContainsKey("CINDER_ROOT") && read.Values.TryGetValue("CINDER_ROOT", out var root)) Config.Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Identity.Now = Identity.From(read.Values);
        return Current = read;
    }

    public void Apply(IReadOnlyDictionary<string, string> process, Action<string, string?> set)
    {
        foreach (var name in All.Keys.Union(InFile.Keys))
        {
            var now = Values.GetValueOrDefault(name);
            if (process.TryGetValue(name, out var had) ? had != now : now != null && !Secret(name)) set(name, now);
        }
    }

    void Tidy()
    {
        foreach (var setting in All.Values)
        {
            if (!Values.TryGetValue(setting.Name, out var raw)) continue;
            var value = Py.Strip(raw);
            if (value.Length == 0)
            {
                if (!emptyCounts.Contains(setting.Name)) Values.Remove(setting.Name);
                continue;
            }
            if (setting.Rule is { } rule)
            {
                value = Values[setting.Name] = rule.Clean(value);
                if (rule.Wrong(value) is not { } why) continue;
                Values.Remove(setting.Name);
                Wrong.Add(setting.Name + " " + why);
            }
            else if (setting.Flag)
            {
                if (Switch(value) is { } on) Values[setting.Name] = on ? "1" : "0";
                else Drop(setting, "should be on or off");
            }
            else if (setting.Choices is { } choices)
            {
                if (choices.Contains(Py.Lower(value))) Values[setting.Name] = Py.Lower(value);
                else Drop(setting, "should be one of " + string.Join(", ", choices));
            }
            else if (setting.Number && !(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n))) Drop(setting, "should be a number");
        }
    }

    void Drop(Setting setting, string why)
    {
        Values.Remove(setting.Name);
        Notes.Add(Py.F("%s %s, using the default (%s). Comments need a line of their own", setting.Name, why, setting.Default.Length > 0 ? setting.Default : "empty"));
    }
}
