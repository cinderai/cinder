using System.Globalization;
using System.Net;
using Cinder.Core.Bridge;

namespace Cinder.Core;

public sealed record ConfigProblem(bool Fatal, string Text);

public sealed record Feature(string Name, bool On, string Why);

public sealed class ConfigCheck
{
    public const int ExitCode = 78;

    static readonly string[] urls = ["OLLAMA_URL", "WHISPER_URL", "TTS_URL", "IMAGE_URL"];

    readonly Settings settings;

    public ConfigCheck(Settings settings, bool dry = false, string? root = null, Func<string, bool>? displayUp = null)
    {
        this.settings = settings;
        var env = settings.Values;
        Config = Config.From(env);
        if (settings.Unreadable != null) Bad(Py.F("can't read %s: %s", settings.File, settings.Unreadable));
        if (!dry) Required(env);
        if (root != null && new[] { "persona.md", "appearance.md" }.Where(f => !System.IO.File.Exists(Path.Join(root, f))).ToList() is { Count: > 0 } lost)
            Bad(Py.F("%s missing in %s. Copy it from cinder-ui, or point CINDER_ROOT at the folder that has it", string.Join(" and ", lost), root));
        foreach (var note in settings.Notes) Warn(note);
        foreach (var key in urls)
            if (env.TryGetValue(key, out var v) && !Url(v)) Bad(Py.F("%s has to be a full address like %s", key, Settings.All[key].Default));
        if (Config.WebKey.Length > 0 && Config.WebPort is < 1 or > 65535) Bad("WEB_PORT has to be between 1 and 65535");
        foreach (var problem in Config.Problems()) Bad(problem);
        Misspelled();
        Look(env, displayUp ?? DisplayUp);
    }

    public Config Config { get; }
    public List<ConfigProblem> Problems { get; } = [];
    public List<Feature> Features { get; } = [];
    public bool Ok => !Problems.Any(p => p.Fatal);

    void Bad(string text) => Problems.Add(new ConfigProblem(true, text));

    void Warn(string text) => Problems.Add(new ConfigProblem(false, text));

    void Required(IReadOnlyDictionary<string, string> env)
    {
        var token = Py.Strip(env.GetValueOrDefault("DISCORD_TOKEN") ?? "");
        if (token.Length == 0) Bad("DISCORD_TOKEN is empty. Get one at https://discord.com/developers/applications (your app, Bot, Reset Token) and put it in cinder.env");
        else if (token.Split('.').Length != 3 || token.Any(char.IsWhiteSpace)) Bad("DISCORD_TOKEN doesn't look like a bot token, it has three parts with dots between them. Copy it again from the Bot page, not the client secret");
        Id(env, "ALLOWED_GUILD_ID", "Turn on Developer Mode in Discord, right click your server and pick Copy Server ID");
        Id(env, "OWNER_ID", "Turn on Developer Mode in Discord, right click your own name and pick Copy User ID");
    }

    void Id(IReadOnlyDictionary<string, string> env, string key, string how)
    {
        var value = Py.Strip(env.GetValueOrDefault(key) ?? "");
        if (value.Length == 0 && key == "OWNER_ID") Warn("OWNER_ID is empty, so she takes whoever made the Discord app as her owner and parts of the dashboard don't know you. " + how);
        else if (value.Length == 0) Bad(Py.F("%s is empty. %s", key, how));
        else if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) Bad(Py.F("%s has to be a number, not a name. %s", key, how));
    }

    static bool Url(string value) => Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0;

    void Misspelled()
    {
        foreach (var key in settings.InFile.Keys.Where(k => !Settings.All.ContainsKey(k)))
        {
            if (key.StartsWith("export ", StringComparison.Ordinal)) Warn(Py.F("take the word export off the %s line, it's ignored like this", key[7..]));
            else if (Difflib.GetCloseMatches(key, Settings.All.Keys, 1, 0.85) is [var near, ..]) Warn(Py.F("%s isn't a setting, did you mean %s?", key, near));
        }
    }

    static bool DisplayUp(string display)
    {
        var number = display.StartsWith(':') ? display[1..].Split('.')[0] : "";
        return number.Length == 0 || System.IO.File.Exists("/tmp/.X11-unix/X" + number);
    }

    static string Plain(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "an address that isn't valid";
        return u.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
    }

    void Add(string name, bool on, string why) => Features.Add(new Feature(name, on, why));

    void Brain(string name, LlmSettings llm, string part)
    {
        var broken = Providers.Problem(llm, part, part + "_MODEL");
        Add(name, broken == null, broken ?? Where(llm));
    }

    static string Where(LlmSettings llm) => llm.Remote ? Py.F("%s at %s, model %s", llm.Name, Plain(llm.BaseUrl), llm.Model) : Py.F("Ollama at %s, model %s", Plain(llm.BaseUrl), llm.Model);

    void Look(IReadOnlyDictionary<string, string> env, Func<string, bool> displayUp)
    {
        Brain("chat", Config.Llm, "LLM");
        if (Config.VisionModel.Length > 0 || Config.VisionUnnamed) Brain("vision", Config.VisionLlm, "VISION");
        else Add("vision", false, "VISION_MODEL is empty");
        if (Config.HelperSet || Config.DeepseekApiKey.Length > 0) Brain("hard questions", Config.Helper, "HELPER");
        else Add("hard questions", false, "no HELPER_API_KEY");
        Media("hearing", "WHISPER", Config.WhisperUrl, env);
        Media("speaking", "TTS", Config.TtsUrl, env);
        Media("pictures", "IMAGE", Config.ImageUrl, env);
        Add("desktop and games", Config.DesktopOn, Config.DesktopOn ? "display " + Config.DesktopDisplay : "CINDER_DESKTOP is off");
        if (Config.DesktopOn && !displayUp(Config.DesktopDisplay)) Warn(Py.F("nothing runs on display %s. Start her desktop, or set CINDER_DESKTOP=off if this machine has none", Config.DesktopDisplay));
        Add("avatar", Config.AvatarOn && Config.WebKey.Length > 0, !Config.AvatarOn ? "CINDER_AVATAR is off" : Config.WebKey.Length > 0 ? "a page on the dashboard" : "it's part of the dashboard, set WEB_KEY");
        var bridge = BridgeOptions.From(env);
        var broken = bridge.Enabled ? bridge.Problem() : null;
        if (broken != null) Warn(broken + ", so the browser and game bridge stays off");
        Add("browser and game bridge", bridge.Enabled && broken == null, !bridge.Enabled ? "CINDER_BRIDGE is off" : broken ?? Py.F("%s:%s", bridge.Bind, bridge.Port));
        Dashboard(env, bridge);
        if (Config.FilterModel.Length > 0) Brain("AI output filter", Config.FilterLlm, "FILTER");
        else Add("AI output filter", false, "FILTER_MODEL is empty, the word lists still work");
        var basePath = env.GetValueOrDefault("TRAIN_BASE_PATH") ?? "";
        Add("training", basePath.Length > 0 && !Config.Llm.Remote, Config.Llm.Remote ? "only works with a local chat model" : basePath.Length > 0 ? "base model in " + basePath : "TRAIN_BASE_PATH is empty");
    }

    void Media(string name, string part, string url, IReadOnlyDictionary<string, string> env)
    {
        if (Py.Lower(Py.Strip(env.GetValueOrDefault(part + "_PROVIDER") ?? "")) == "custom" && new[] { part + "_BASE_URL", part + "_MODEL" }.Where(k => string.IsNullOrWhiteSpace(env.GetValueOrDefault(k))).ToList() is { Count: > 0 } missing)
        {
            Bad(Py.F("%s_PROVIDER=custom needs %s", part, string.Join(" and ", missing)));
            Add(name, false, "its settings need fixing");
            return;
        }
        try
        {
            var api = MediaProviders.Read(part, env);
            if (!api.Remote)
            {
                Add(name, true, "local service at " + Plain(url));
                return;
            }
            if (!Url(api.BaseUrl)) Bad(Py.F("%s_BASE_URL has to start with http:// or https://", part));
            var keyed = api.ApiKey.Length > 0 || api.Provider == "custom";
            if (!keyed) Warn(Py.F("%s_API_KEY is empty, %s_PROVIDER=%s can't work without it", part, part, api.Provider));
            Add(name, keyed, keyed ? Py.F("%s at %s, model %s", api.Provider, Plain(api.BaseUrl), api.Model.Length > 0 ? api.Model : "default") : Py.F("%s_API_KEY is empty", part));
        }
        catch (ValueError err)
        {
            Bad(err.PyStr);
            Add(name, false, "its settings need fixing");
        }
    }

    void Dashboard(IReadOnlyDictionary<string, string> env, BridgeOptions bridge)
    {
        var on = Config.WebKey.Length > 0;
        Add("dashboard", on, on ? Py.F("%s:%s%s", Config.WebBind, Config.WebPort, Config.BasePath) : "WEB_KEY is empty");
        var login = Config.DiscordClientId.Length > 0 && Config.DiscordClientSecret.Value.Length > 0;
        var hosted = env.ContainsKey("SITE_HOST");
        Add("public site and Activity", on && login && hosted, !on ? "needs the dashboard, set WEB_KEY" : !login ? "needs DISCORD_CLIENT_ID and DISCORD_CLIENT_SECRET" : hosted ? "https://" + env["SITE_HOST"] : "SITE_HOST is empty");
        if (Config.DiscordClientId.Length > 0 != Config.DiscordClientSecret.Value.Length > 0) Warn("DISCORD_CLIENT_ID and DISCORD_CLIENT_SECRET only work together, one of them is empty");
        if (!on) return;
        if (!env.ContainsKey("WEB_OWNER_USER")) Warn("WEB_OWNER_USER isn't set. If your proxy sends a Remote-User header, put your login name there or the dashboard turns you away");
        if (!IPAddress.TryParse(Config.WebBind, out _) && Config.WebBind != "localhost") Warn("WEB_BIND should be an IP address like 127.0.0.1");
        if (bridge.Enabled && bridge.Port == Config.WebPort) Warn("WEB_PORT and CINDER_BRIDGE_PORT are the same, only one of them can start");
    }

    string Hide(string text)
    {
        foreach (var (name, value) in settings.Values)
            if (Settings.Secret(name) && value.Length >= 6) text = text.Replace(value, "[hidden]");
        return text;
    }

    public string Summary()
    {
        var lines = Problems.OrderByDescending(p => p.Fatal).Select(p => (p.Fatal ? "  fix   " : "  note  ") + p.Text).ToList();
        lines.Insert(0, Ok ? "cinder.env works, but look at these:" : Py.F("Cinder can't start yet, %d thing%s to fix in %s:", Problems.Count(p => p.Fatal), Problems.Count(p => p.Fatal) == 1 ? "" : "s", settings.File));
        return Hide(string.Join('\n', lines));
    }

    public string Report()
    {
        var lines = new List<string>
        {
            Py.F("settings file: %s (%s)", settings.File, settings.Unreadable != null ? "can't be read" : settings.Found ? Py.F("%d values set", settings.InFile.Count(kv => kv.Value.Length > 0)) : "not there, copy cinder.env.example to it"),
            "",
            Problems.Count > 0 ? Summary() : "no problems found",
            "",
            "features:",
        };
        lines.AddRange(Features.Select(f => "  " + (f.On ? "on   " : "off  ") + f.Name.PadRight(26) + f.Why));
        return Hide(string.Join('\n', lines));
    }
}
