using System.Globalization;
using Tomlyn;
using Tomlyn.Model;

namespace Cinder.Core;

public static class ConfigFile
{
    public const string Name = "cinder.toml";

    static readonly (string Title, string Note, string[] Keys)[] sections =
    [
        ("her", "", ["BOT_NAME", "BOT_ALIASES", "OWNER_NAME", "BOT_TIMEZONE", "BOT_LANGUAGE", "PERSONA_FILE", "PROMPT_EXTRA", "EXAMPLES_FILE", "REPLY_LENGTH", "MOODS", "SWEARING", "STATUS_TEXT", "STATUS_KIND"]),
        ("where", "Turn on Developer Mode in Discord, then right click a channel or person and copy the id. Write lists like [100000000000000001, 100000000000000002]",
            ["CHANNELS_ONLY", "CHANNELS_OFF", "CHANNELS_SILENT", "CHANNELS_MENTION", "CHANNELS_CHAT", "CHANNELS_DEFAULT", "USERS_BLOCKED", "ADMIN_IDS", "DM_MODE"]),
        ("talking", "", ["TALK_FIRST", "TALK_PRESET", "TALK_ABOUT_HER", "REPLY_COOLDOWN", "USER_REPLIES_PER_HOUR", "REPLY_MAX_CHARS"]),
        ("tools", "", ["TOOLS_OFF", "TOOLS_ONLY", "CINDER_MEMORY"]),
        ("filter", "The filter against slurs and worse is on without this. These two only make it stricter", ["FILTER_WORDS", "FILTER_ENABLE"]),
        ("memory", "", ["CHAT_KEEP_DAYS", "MEMORY_PER_PERSON"]),
        ("voice", "", ["VOICE_JOIN", "VOICE_CHANNELS", "VOICE_STUBBORN", "VOICE_MAX_REPLIES", "VOICE_SILENCE_MS"]),
        ("log", "", ["LOG_FILE"]),
        ("model", "These are for the chat model. Which model she uses is LOCAL_MODEL in cinder.env", ["CHAT_TEMPERATURE", "CONTEXT_MESSAGES", "TOOL_ROUNDS", "VRAM_BUDGET_MB", "OLLAMA_NUM_CTX"]),
    ];

    public static IReadOnlyList<string> Listed => sections.SelectMany(s => s.Keys).ToList();

    public static (Dictionary<string, string> Values, List<string> Wrong) Read(string path)
    {
        var values = new Dictionary<string, string>();
        var wrong = new List<string>();
        try
        {
            if (TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(path)) is { } table) Walk(table, values, wrong);
        }
        catch (TomlException err)
        {
            wrong.Add(Py.F("isn't written right: %s. Words need quotes, like bot_name = \"Luna\"", err.Message.ReplaceLineEndings(" ").Trim()));
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException)
        {
            wrong.Add("can't be read: " + err.Message);
        }
        return (values, wrong);
    }

    static void Walk(TomlTable table, Dictionary<string, string> values, List<string> wrong)
    {
        foreach (var (key, value) in table)
        {
            if (value is TomlTable inner)
            {
                Walk(inner, values, wrong);
                continue;
            }
            var name = key.ToUpperInvariant();
            var text = value is TomlArray list ? list.Select(One).ToList() is var all && all.Contains(null) ? null : string.Join(",", all) : One(value);
            if (text == null) wrong.Add(key + " should be text, a number, true or false, or a list of those");
            else if (!values.TryAdd(name, text)) wrong.Add(key + " is in there twice");
        }
    }

    static string? One(object? value) => value switch
    {
        string s => s,
        bool b => b ? "on" : "off",
        long n => n.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    static string Shown(Setting s)
    {
        var rule = s.Rule;
        if (rule is { List: true }) return "[" + string.Join(", ", Rule.Items(s.Default).Select(x => rule.Kind == "ids" ? x : Quote(x))) + "]";
        if (s.Flag) return s.Default == "off" ? "false" : "true";
        return s.Number && s.Default.Length > 0 ? s.Default : Quote(s.Default);
    }

    static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static string Table()
    {
        var lines = new List<string>();
        foreach (var part in Settings.All.Values.GroupBy(s => s.Section))
        {
            lines.AddRange(["", "### " + part.Key, "", "| key | default | what it does |", "|---|---|---|"]);
            lines.AddRange(part.Select(s => Py.F("| `%s` | %s | %s |", s.Name, Settings.Unset(s) is { Length: > 0 } d ? "`" + d + "`" : "empty", s.Help.Replace("|", "\\|"))));
        }
        return string.Join('\n', lines.Skip(1)) + "\n";
    }

    public static string Starter()
    {
        var lines = new List<string>
        {
            "# How Cinder behaves. Everything in here is optional.",
            "# A line that starts with # is off and shows the default. Remove the # to change it, then restart her.",
            "# Tokens, passwords and API keys go in cinder.env, not in here.",
            "# Every other setting from cinder.env works here too, in lowercase. If a setting is in both files, cinder.env wins.",
            "# Test it with: ./cinder config check",
            "# Examples to copy are in docs/CUSTOMIZE.md",
        };
        foreach (var (title, note, keys) in sections)
        {
            lines.Add("");
            lines.Add("[" + title + "]");
            if (note.Length > 0) lines.AddRange(["# " + note, ""]);
            foreach (var key in keys)
            {
                var s = Settings.All[key];
                lines.Add("# " + s.Help);
                lines.Add("#" + key.ToLowerInvariant() + " = " + Shown(s));
            }
        }
        return string.Join('\n', lines) + "\n";
    }
}
