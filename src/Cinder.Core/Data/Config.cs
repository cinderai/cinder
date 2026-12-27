namespace Cinder.Core;

public sealed record Config
{
    bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("settings hidden");
        return true;
    }

    static string? root;

    public static string Root
    {
        get => root ??= Path.TrimEndingDirectorySeparator(System.Environment.GetEnvironmentVariable("CINDER_ROOT") is { Length: > 0 } r ? Path.GetFullPath(r) : AppContext.BaseDirectory);
        set => root = value;
    }

    public string DiscordToken { get; init; } = "";
    public string DeepseekApiKey { get; init; } = "";
    public string OllamaUrl { get; init; } = "http://127.0.0.1:11434";
    public string LocalModel { get; init; } = "qwen3:8b";
    public long AllowedGuildId { get; init; }
    public long OwnerId { get; init; }
    public string ImageUrl { get; init; } = "http://127.0.0.1:7870";
    public string WhisperUrl { get; init; } = "http://127.0.0.1:7871";
    public string TtsUrl { get; init; } = "http://127.0.0.1:7872";
    public string DbPath { get; init; } = Path.Join(Root, "data", "cinder.db");
    public string PersonaPath { get; init; } = Path.Join(Root, "persona.md");
    public double CooldownSeconds { get; init; } = 45.0;
    public int MaxRounds { get; init; } = 6;
    public int ContextMessages { get; init; } = 100;
    public int ContextTokens { get; init; } = 8192;
    public int VramBudgetMb { get; init; } = 16000;
    public int NumCtx { get; init; } = 8192;
    public double Temperature { get; init; } = 0.9;
    public double TopP { get; init; } = 0.9;
    public double RepeatPenalty { get; init; } = 1.15;
    public string KeepAlive { get; init; } = "";
    public double PingHours { get; init; } = 2.0;
    public string ScreenDisplay { get; init; } = ":2";
    public string DesktopDisplay { get; init; } = ":2";
    public bool DesktopOn { get; init; } = true;
    public bool ShellOn { get; init; } = true;
    public bool MemoryOn { get; init; } = true;
    public bool NotesOn => MemoryOn && !ToolsOff.Contains("remember");
    public IReadOnlySet<string> ToolsOff { get; init; } = new HashSet<string>();
    public ChannelRules Channels { get; init; } = new();
    public IReadOnlySet<long> UsersBlocked { get; init; } = new HashSet<long>();
    public IReadOnlySet<long> AdminIds { get; init; } = new HashSet<long>();
    public string DmMode { get; init; } = "members";
    public bool TalkFirst { get; init; } = true;
    public string TalkPreset { get; init; } = "normal";
    public double? AboutChance { get; init; }
    public int UserRepliesPerHour { get; init; }
    public int ReplyMaxChars { get; init; }
    public int ChatKeepDays { get; init; }
    public string VoiceJoin { get; init; } = "anyone";
    public IReadOnlySet<long> VoiceChannels { get; init; } = new HashSet<long>();
    public double VoiceStubborn { get; init; } = 0.65;
    public int VoiceMaxReplies { get; init; } = 7;
    public string BotName { get; init; } = Identity.Stock;
    public string PromptExtra { get; init; } = "";
    public string Examples { get; init; } = "";
    public string ReplyLength { get; init; } = "normal";
    public string Language { get; init; } = "";
    public bool Moods { get; init; } = true;
    public bool Swearing { get; init; } = true;
    public string StatusText { get; init; } = "";
    public string StatusKind { get; init; } = "custom";
    public bool AvatarOn { get; init; } = true;
    public string RpcFile { get; init; } = RpcState.DefaultPath;
    public string DesktopXauth { get; init; } = "";
    public string DesktopApps { get; init; } = Path.Join(Root, "desktop_apps.json");
    public string ScreenXauth { get; init; } = "";
    public int BargeMs { get; init; } = 900;
    public string WebKey { get; init; } = "";
    public int WebPort { get; init; } = 8088;
    public string WebBind { get; init; } = "127.0.0.1";
    public string BasePath { get; init; } = "/cinder";
    public string VisionModel { get; init; } = "qwen2.5vl:3b";
    public string FilterModel { get; init; } = "";
    public string DiscordClientId { get; init; } = "";
    public Hidden DiscordClientSecret { get; init; } = new("");
    public LlmSettings Llm { get; init; } = new("ollama", "ollama", "http://127.0.0.1:11434", new(""), "qwen3:8b");
    public LlmSettings VisionLlm { get; init; } = new("ollama", "ollama", "http://127.0.0.1:11434", new(""), "qwen2.5vl:3b");
    public LlmSettings FilterLlm { get; init; } = new("ollama", "ollama", "http://127.0.0.1:11434", new(""), "");
    public LlmSettings Helper { get; init; } = new("deepseek", "openai", "https://api.deepseek.com", new(""), "deepseek-chat");
    public bool HelperSet { get; init; }
    public bool VisionUnnamed { get; init; }

    public string ChatModel => Llm.Remote ? Llm.Label : LocalModel;

    public IEnumerable<string> Keys() => new[] { Llm.ApiKey.Value, VisionLlm.ApiKey.Value, FilterLlm.ApiKey.Value, Helper.ApiKey.Value }.Where(k => k.Length > 0).Distinct();

    public string? Problem() => Problems().FirstOrDefault();

    public IEnumerable<string> Problems() =>
    [
        .. Providers.Problems(Llm, "LLM", "LLM_MODEL"),
        .. VisionModel.Length > 0 || VisionUnnamed ? Providers.Problems(VisionLlm, "VISION", "VISION_MODEL") : [],
        .. FilterModel.Length > 0 ? Providers.Problems(FilterLlm, "FILTER", "FILTER_MODEL") : [],
        .. HelperSet ? Providers.Problems(Helper, "HELPER", "HELPER_MODEL") : [],
    ];

    public bool Trusted(long userId) => userId != 0 && (userId == OwnerId || AdminIds.Contains(userId));

    public string? NoCall(long channelId) => VoiceJoin == "off" ? "voice calls are turned off here"
        : VoiceChannels.Count > 0 && !VoiceChannels.Contains(channelId) || Channels.NoCalls(channelId) ? "I'm not allowed in that voice channel" : null;

    public static Dictionary<string, string> ReadEnvFile(string path)
    {
        var values = new Dictionary<string, string>();
        if (!File.Exists(path)) return values;
        foreach (var raw in Py.SplitLines(File.ReadAllText(path)))
        {
            var line = Py.Strip(raw);
            if (line.Length == 0 || line.StartsWith('#') || !line.Contains('=')) continue;
            var (key, _, val) = Py.Partition(line, "=");
            values[Py.Strip(key)] = Py.Strip(Py.Strip(Py.Strip(val), "\""), "'");
        }
        return values;
    }

    public static long ToInt(string? val, long fallback = 0)
    {
        if (val == null) return fallback;
        try
        {
            return Py.ParseInt(val);
        }
        catch (ValueError)
        {
            return fallback;
        }
    }

    public static double ToHours(string? val, double fallback = 2.0)
    {
        if (val == null) return fallback;
        double hours;
        try
        {
            hours = Py.ParseFloat(val);
        }
        catch (ValueError)
        {
            return fallback;
        }
        return hours > 0 ? hours : fallback;
    }

    public static Config Load(string? envPath = null, IReadOnlyDictionary<string, string>? environ = null)
    {
        if (envPath == null && environ == null && Settings.Current is { } ready) return From(ready.Values);
        var merged = ReadEnvFile(envPath ?? Path.Join(Root, "cinder.env"));
        foreach (var kv in environ ?? Env.Process().Values) merged[kv.Key] = kv.Value;
        return From(merged);
    }

    static HashSet<string> Off(IReadOnlyDictionary<string, string> env)
    {
        var off = Tools.Without(Rule.Items(env.GetValueOrDefault("TOOLS_OFF") ?? ""), Rule.Items(env.GetValueOrDefault("TOOLS_ONLY") ?? ""));
        if (!Settings.On(env, "CINDER_SHELL")) off.UnionWith(Tools.Groups["shell"]);
        if (!Settings.On(env, "CINDER_MEMORY")) off.UnionWith(Tools.Groups["memory"]);
        if (!Settings.On(env, "MOODS")) off.UnionWith(Tools.Groups["moods"]);
        if ((env.GetValueOrDefault("STATUS_TEXT") ?? "").Length > 0) off.Add("set_status");
        return off;
    }

    public static Config From(IReadOnlyDictionary<string, string> merged)
    {
        string Get(string key, string fallback) => merged.TryGetValue(key, out var v) ? v : fallback;
        string? Maybe(string key) => merged.TryGetValue(key, out var v) ? v : null;
        string Or(params string[] keys)
        {
            foreach (var k in keys)
                if (merged.TryGetValue(k, out var v) && v.Length > 0) return v;
            return "";
        }
        string Full(string key, string fallback) => Or(key) is { Length: > 0 } v ? v : fallback;
        double Num(string key, double fallback) => double.TryParse(Or(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : fallback;
        var ollama = Full("OLLAMA_URL", "http://127.0.0.1:11434").TrimEnd('/');
        var llm = Providers.Read(merged, "LLM", "ollama", ollama, "");
        llm = llm with { Model = llm.Remote ? Or("LLM_MODEL") : Or("LLM_MODEL") is { Length: > 0 } lm ? lm : Full("LOCAL_MODEL", "qwen3:8b") };
        var visionLlm = Providers.Read(merged, "VISION", "ollama", ollama, "", llm);
        var visionModel = Py.Strip(Get("VISION_MODEL", visionLlm.Remote ? visionLlm.Name == llm.Name ? llm.Model : "" : "qwen2.5vl:3b"));
        var filterModel = Py.Strip(Get("FILTER_MODEL", ""));
        var helperSet = new[] { "HELPER_PROVIDER", "HELPER_BASE_URL", "HELPER_API_KEY", "HELPER_MODEL" }.Any(k => Or(k).Length > 0);
        var helper = helperSet
            ? Providers.Read(merged, "HELPER", "deepseek", ollama, Or("HELPER_MODEL"), llm)
            : new LlmSettings("deepseek", "openai", (Or("DEEPSEEK_BASE_URL") is { Length: > 0 } db ? db : "https://api.deepseek.com").TrimEnd('/'), new(Get("DEEPSEEK_API_KEY", "")), Or("DEEPSEEK_MODEL") is { Length: > 0 } dm ? dm : "deepseek-chat");
        if (helperSet && helper.Model.Length == 0 && helper.Name == "deepseek") helper = helper with { Model = "deepseek-chat" };
        if (helperSet && helper.Remote && helper.ApiKey.Value.Length == 0 && helper.Name == "deepseek") helper = helper with { ApiKey = new(Get("DEEPSEEK_API_KEY", "")) };
        return new Config
        {
            Llm = llm,
            VisionLlm = visionLlm with { Model = visionModel },
            FilterLlm = Providers.Read(merged, "FILTER", "ollama", ollama, filterModel, llm),
            Helper = helper,
            HelperSet = helperSet,
            VisionUnnamed = visionLlm.Remote && visionModel.Length == 0 && !merged.ContainsKey("VISION_MODEL"),
            DiscordToken = Get("DISCORD_TOKEN", ""),
            DeepseekApiKey = Get("DEEPSEEK_API_KEY", ""),
            OllamaUrl = ollama,
            LocalModel = llm.Remote ? Full("LOCAL_MODEL", "qwen3:8b") : llm.Model,
            AllowedGuildId = ToInt(Maybe("ALLOWED_GUILD_ID")),
            OwnerId = ToInt(Maybe("OWNER_ID")),
            ImageUrl = Full("IMAGE_URL", "http://127.0.0.1:7870").TrimEnd('/'),
            WhisperUrl = Full("WHISPER_URL", "http://127.0.0.1:7871").TrimEnd('/'),
            TtsUrl = Full("TTS_URL", "http://127.0.0.1:7872").TrimEnd('/'),
            CooldownSeconds = Num("REPLY_COOLDOWN", 45),
            MaxRounds = (int)Num("TOOL_ROUNDS", 6),
            ContextMessages = (int)Num("CONTEXT_MESSAGES", 100),
            VramBudgetMb = (int)Num("VRAM_BUDGET_MB", 16000),
            NumCtx = (int)Num("OLLAMA_NUM_CTX", 8192),
            Temperature = Num("CHAT_TEMPERATURE", 0.9),
            TopP = Num("CHAT_TOP_P", 0.9),
            RepeatPenalty = Num("CHAT_REPEAT_PENALTY", 1.15),
            KeepAlive = Or("CHAT_KEEP_ALIVE") is var keep && keep == "-1" ? "-1m" : keep,
            PingHours = ToHours(Maybe("PING_HOURS")),
            ScreenDisplay = Or("SCREEN_DISPLAY", "DESKTOP_DISPLAY") is { Length: > 0 } sd ? sd : ":2",
            ScreenXauth = Or("SCREEN_XAUTH") is { Length: > 0 } sx ? sx : Get("DESKTOP_XAUTH", ""),
            DesktopDisplay = Or("DESKTOP_DISPLAY") is { Length: > 0 } dd ? dd : ":2",
            RpcFile = Or("RPC_STATE") is { Length: > 0 } rs ? rs : RpcState.DefaultPath,
            DesktopOn = Settings.On(merged, "CINDER_DESKTOP"),
            ShellOn = Settings.On(merged, "CINDER_SHELL"),
            MemoryOn = Settings.On(merged, "CINDER_MEMORY"),
            ToolsOff = Off(merged),
            Channels = ChannelRules.From(merged),
            UsersBlocked = ChannelRules.Ids(merged, "USERS_BLOCKED"),
            AdminIds = ChannelRules.Ids(merged, "ADMIN_IDS"),
            DmMode = Full("DM_MODE", "members"),
            TalkFirst = Settings.On(merged, "TALK_FIRST"),
            TalkPreset = Full("TALK_PRESET", "normal"),
            AboutChance = Or("TALK_ABOUT_HER").Length > 0 ? Num("TALK_ABOUT_HER", 0.08) : null,
            UserRepliesPerHour = (int)Num("USER_REPLIES_PER_HOUR", 0),
            ReplyMaxChars = (int)Num("REPLY_MAX_CHARS", 0),
            ChatKeepDays = (int)Num("CHAT_KEEP_DAYS", 0),
            VoiceJoin = Full("VOICE_JOIN", "anyone"),
            VoiceChannels = ChannelRules.Ids(merged, "VOICE_CHANNELS"),
            VoiceStubborn = Num("VOICE_STUBBORN", 0.65),
            VoiceMaxReplies = (int)Num("VOICE_MAX_REPLIES", 7),
            BotName = Full("BOT_NAME", Identity.Stock),
            PersonaPath = Or("PERSONA_FILE") is { Length: > 0 } pf ? Path.GetFullPath(pf, Root) : Path.Join(Root, "persona.md"),
            PromptExtra = Py.Strip(Or("PROMPT_EXTRA")),
            Examples = Or("EXAMPLES_FILE") is { Length: > 0 } ef ? Path.GetFullPath(ef, Root) : "",
            ReplyLength = Full("REPLY_LENGTH", "normal"),
            Language = Or("BOT_LANGUAGE"),
            Moods = Settings.On(merged, "MOODS"),
            Swearing = Settings.On(merged, "SWEARING"),
            StatusText = Or("STATUS_TEXT"),
            StatusKind = Full("STATUS_KIND", "custom"),
            AvatarOn = Settings.On(merged, "CINDER_AVATAR"),
            DesktopXauth = Get("DESKTOP_XAUTH", ""),
            DesktopApps = Or("DESKTOP_APPS") is { Length: > 0 } da ? da : Path.Join(Root, "desktop_apps.json"),
            ContextTokens = (int)ToInt(Maybe("CONTEXT_TOKENS"), 8192) is var ct && ct >= 512 ? ct : 8192,
            BargeMs = (int)ToInt(Maybe("BARGE_MS"), 900),
            WebKey = Get("WEB_KEY", ""),
            WebPort = (int)ToInt(Maybe("WEB_PORT"), 8088),
            WebBind = Get("WEB_BIND", "127.0.0.1") is { Length: > 0 } wb ? wb : "127.0.0.1",
            BasePath = Get("BASE_PATH", "/cinder"),
            VisionModel = visionModel,
            FilterModel = filterModel,
            DiscordClientId = Py.Strip(Get("DISCORD_CLIENT_ID", "")),
            DiscordClientSecret = new(Py.Strip(Get("DISCORD_CLIENT_SECRET", ""))),
        };
    }
}

public sealed class Hidden(string value)
{
    public string Value { get; } = value;

    public override string ToString() => Value.Length > 0 ? "[hidden]" : "";
}
