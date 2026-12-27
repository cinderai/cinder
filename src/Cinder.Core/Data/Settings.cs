using System.Globalization;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record Setting(string Name, string Default, string Help, string Section)
{
    static readonly string[] yesNo = ["IMAGE_NEGATIVE"];

    public bool Flag => Default is "on" or "off" && Choices == null || yesNo.Contains(Name);
    public bool Number => Choices == null && double.TryParse(Default, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    public string[]? Choices => Name switch
    {
        "IMAGE_OFFLOAD" => ["on", "off", "full", "1", "0"],
        "WHISPER_DEVICE" => ["auto", "cuda", "cpu"],
        "TRAIN_PROMOTE" => ["merge", "adapter"],
        _ => null,
    };
}

public sealed partial class Settings
{
    static readonly Lazy<IReadOnlyDictionary<string, Setting>> all = new(Parse);
    static readonly string[] emptyCounts = ["VISION_MODEL", "BASE_PATH", "TRAIN_LLAMA_DIR"];

    public static IReadOnlyDictionary<string, Setting> All => all.Value;
    public static Settings? Current { get; private set; }

    public required string File { get; init; }
    public bool Found { get; init; }
    public string? Unreadable { get; init; }
    public required IReadOnlyDictionary<string, string> InFile { get; init; }
    public required Dictionary<string, string> Values { get; init; }
    public List<string> Notes { get; } = [];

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
        read.Tidy();
        return read;
    }

    public static Settings Boot()
    {
        var process = Env.Process().Values;
        var read = Read(null, process);
        read.Apply(process, Environment.SetEnvironmentVariable);
        if (!process.ContainsKey("CINDER_ROOT") && read.Values.TryGetValue("CINDER_ROOT", out var root)) Config.Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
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
            if (setting.Flag)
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
