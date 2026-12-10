using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record Incoming(
    long Id,
    long ChannelId,
    long GuildId,
    long AuthorId,
    string AuthorName,
    string Text,
    bool Mentioned = false,
    bool RepliedToMe = false,
    bool FromBot = false,
    bool ViaVoice = false,
    bool SmallCall = false,
    bool ListenOnly = false,
    bool RepliedOther = false,
    bool Dm = false,
    bool Called = false,
    long ReplyToId = 0,
    IReadOnlyList<Attach>? Files = null,
    Quoted? Reply = null);

public sealed record Attach(long Id, string Name, string Type, long Size, string Url, int Width = 0, int Height = 0);

public sealed record Quoted(long Id, long AuthorId, string AuthorName, string Text, IReadOnlyList<Attach> Files, bool Mine = false);

public sealed class RunContext
{
    public long ChannelId { get; set; }
    public long GuildId { get; set; }
    public long TriggerMessageId { get; set; }
    public long AuthorId { get; set; }
    public string AuthorName { get; set; } = "";
    public string TriggerText { get; set; } = "";
    public List<long> Sent { get; set; } = new();
    public bool ViaVoice { get; set; }
    public bool Owner { get; set; }
    public bool Force { get; set; }
    public HashSet<string>? Offered { get; set; }
    public int Blocked { get; set; }
    public string Why { get; set; } = "";
    public List<string> Avoid { get; set; } = new();
    public List<string> Tried { get; set; } = new();
    public int Pictures { get; set; }
    public HashSet<(string, long)>? MsgDone { get; set; }
    public bool Lenient { get; set; }
    public bool ContextPressure { get; set; }
    public bool OpenNudged { get; set; }
    public bool FilterNudged { get; set; }
    public int FilterHits { get; set; }
    public List<(string Name, string Output)> Outcomes { get; set; } = new();
    public List<ExtraTool>? Extra { get; set; }
    public HashSet<string>? BaseOnly { get; set; }
    public HashSet<string> Hide { get; } = [];
    public bool Quiet { get; set; }
    public bool Done { get; set; }
    public int Bounces { get; set; }
    public string Seen { get; set; } = "";
}

public sealed record ExtraTool(string Name, JsonObject Spec, ToolRun Run);

public sealed class RunResult
{
    public int Rounds { get; set; }
    public int ToolCalls { get; set; }
    public int Errors { get; set; }
    public List<long> Sent { get; set; } = new();
    public bool FellBack { get; set; }
    public string Failed { get; set; } = "";
}

public sealed class ToolArgs(JsonObject raw)
{
    public JsonObject Raw { get; } = raw;

    public bool Has(string name) => Raw.ContainsKey(name);

    public object? Get(string name) => Raw.TryGetPropertyValue(name, out var v) ? PyJson.ToPlain(v) : null;

    public object? Get(string name, object? fallback) => Raw.TryGetPropertyValue(name, out var v) ? PyJson.ToPlain(v) : fallback;

    public IEnumerable<string> Names => Raw.Select(kv => kv.Key);
}

public delegate Task<string?> ToolRun(RunContext ctx, ToolArgs args);

public sealed record ToolSpec(string Name, string Qual, IReadOnlyList<string> Required, IReadOnlyList<string> Optional, ToolRun Run);

public delegate Task<string> ToolAround(string name, JsonNode? args, RunContext ctx, Func<Task<string>> inner);

public interface IToolGroup
{
    IToolbox? Tools { get; set; }

    IReadOnlyList<ToolSpec> Handlers();
}

public interface IToolbox
{
    ISurface? Surface { get; set; }

    Func<double>? Clock => null;

    ToolAround? Around { get; set; }

    Action<byte[], string, bool>? OnImage { get; set; }

    JsonArray SchemasFor(string? text, bool voice = false);

    Task<string> Dispatch(string name, JsonNode? args, RunContext ctx);

    void LogOwn(RunContext ctx, string text, long messageId);
}

public interface IAgent
{
    ILlmClient Llm { get; }

    IToolbox Tools { get; }

    IGpu? Gpu { get; }

    Func<string, string>? PromptHook { get; set; }

    string SystemPrompt(string notes = "");

    Task<RunResult> Run(RunContext ctx, IReadOnlyList<JsonObject> turns, string notes = "", CancellationToken ct = default);
}

public interface IDecider
{
    ILlmClient? Llm { get; }

    IGpu? Gpu { get; set; }

    Func<double> Clock { get; }

    void MarkSpoke(long channelId);

    bool CoolingDown(long channelId);

    Task<bool> ShouldSpeak(long channelId, string transcript, string hint = "", CancellationToken ct = default);
}

public interface IMessageHandler
{
    double? Seen { get; }

    double? Poked { get; }

    bool AnyLocked { get; }

    Task<string> OnMessage(Incoming msg);

    void Steer(long channelId, string? hint);

    Task<RunResult> Nudge(long channelId, string hint);

    IReadOnlyDictionary<long, string>? Steers => null;
}

public interface IReflector
{
    string Request();

    JsonObject Status();

    Task<string> Tick();
}

public sealed record ChannelInfo(string Id, string Name, string Kind, IReadOnlyList<string>? People = null);

public interface ILive
{
    IReadOnlyList<ChannelInfo> TextChannels();

    IReadOnlyList<ChannelInfo> VoiceChannels();

    IReadOnlyList<JsonObject> VoicePeople(long channelId);

    IReadOnlyList<JsonObject> Members(string query = "", int limit = 10);

    string? MemberName(long userId);

    Task Typing(long channelId, double seconds = 8);

    Task<JsonObject> Profile();

    JsonObject? GuildInfo();

    Task<int> PingNow();

    Task<string> RunSetup(bool undo = false);

    void Forget();

    Task<string?> MyNick() => Task.FromResult<string?>(null);

    Task<bool> SetMyNick(string? nick) => Task.FromResult(false);
}

public interface IBot
{
    Config Config { get; }

    Memory Memory { get; }

    IToolbox? Tools { get; }

    IVoice? Voice { get; }

    ITtsClient? Tts { get; }

    IMessageHandler? Core { get; }

    IGpu? Gpu { get; }

    IReflector? Reflector { get; }

    ILive? Live { get; }

    bool IsReady { get; }

    long? SelfId { get; }

    long OwnerId { get; }

    ISurface? Surface => null;

    IGateView? Gate => null;

    string? UserText => null;

    double? Latency => null;

    Func<long, string?>? MemberName => null;

    GuildView? Guild => null;

    string? ChannelName(long channelId) => null;

    Backfill? Backfill => null;
}

public interface IGateView
{
    bool Enabled();

    bool PingsOn();

    void SetPings(bool on);

    bool HasGuild();

    long? GuildId();

    long? CrewId();

    (int Crew, int Unverified)? Counts();
}
