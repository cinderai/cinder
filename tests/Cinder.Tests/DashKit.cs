using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;

namespace Cinder.Tests;

public sealed class KitService(bool up, string name = "svc") : IModelService
{
    public bool Up = up;
    public string Name => name;
    public Task Load(CancellationToken ct = default) => Task.CompletedTask;
    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(Up);
}

public sealed class KitGpu : IGpu
{
    public int Unloaded;
    public readonly List<string> Ensured = new();
    public Dictionary<string, IModelService> Map = new() { ["llm"] = new KitService(true, "llm"), ["whisper"] = new KitService(false, "whisper") };
    public IReadOnlyDictionary<string, IModelService> Clients => Map;
    public string? Held { get; set; }
    public bool Locked => false;
    public bool AnyLoading => false;

    public Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default)
    {
        Ensured.Add(name);
        return Task.FromResult(new List<string>());
    }

    public Task Release(string name, CancellationToken ct = default) => Task.CompletedTask;

    public Task ReleaseAll(CancellationToken ct = default)
    {
        Unloaded++;
        return Task.CompletedTask;
    }

    public JsonObject Status() => new() { ["resident"] = new JsonArray("llm"), ["used_mb"] = 5500, ["budget_mb"] = 16000 };
}

public sealed class KitGate(Memory memory) : IGateView
{
    public bool Enabled() => true;
    public bool PingsOn() => memory.GetState("pings") != "off";
    public void SetPings(bool on) => memory.SetState("pings", on ? "on" : "off");
    public bool HasGuild() => true;
    public long? GuildId() => 1;
    public long? CrewId() => 77;
    public (int Crew, int Unverified)? Counts() => (3, 1);
}

public sealed class Sender : FakeSurface
{
    public readonly List<(long, string)> Sent = new();

    public override Task<long> Send(long channelId, string text, long? replyTo = null)
    {
        Sent.Add((channelId, text));
        return Task.FromResult(777L);
    }
}

public sealed class KitLive : ILive
{
    public List<ChannelInfo> Text = [new("123456789012345678", "general", "text")];
    public List<ChannelInfo> Voices = [];
    public Dictionary<long, string> Names = new();
    public int Typed;
    public bool Forgot;

    public IReadOnlyList<ChannelInfo> TextChannels() => Text;
    public IReadOnlyList<ChannelInfo> VoiceChannels() => Voices;
    public IReadOnlyList<JsonObject> VoicePeople(long channelId) => [];
    public IReadOnlyList<JsonObject> Members(string query = "", int limit = 10) => [];
    public string? MemberName(long userId) => Names.GetValueOrDefault(userId);

    public Task Typing(long channelId, double seconds = 8)
    {
        Typed++;
        return Task.CompletedTask;
    }

    public Task<JsonObject> Profile() => Task.FromResult(new JsonObject());
    public JsonObject GuildInfo() => new();
    public Task<int> PingNow() => Task.FromResult(0);
    public Task<string> RunSetup(bool undo = false) => Task.FromResult("");
    public void Forget() => Forgot = true;
}

public sealed class KitBot(Memory memory, Config config) : IBot
{
    public Config Config => config;
    public Memory Memory => memory;
    public IToolbox? Tools { get; set; }
    public IVoice? Voice { get; set; }
    public ITtsClient? Tts => Voice?.Tts;
    public IMessageHandler? Core { get; set; }
    public IGpu? Gpu { get; set; } = new KitGpu();
    public IReflector? Reflector { get; set; }
    public ILive? Live { get; set; } = new KitLive();
    public bool IsReady { get; set; } = true;
    public long? SelfId { get; set; } = 99;
    public long OwnerId { get; set; } = 5;
    public ISurface? Surface { get; set; } = new Sender();
    public IGateView? Gate { get; set; }
    public double? Latency { get; set; } = double.PositiveInfinity;
    public Func<long, string?>? MemberName { get; set; } = _ => "ned";
    public GuildView? Guild { get; set; } = new(1, "friends", 9);
    public string? ChannelName(long channelId) => channelId == 123456789012345678 ? "general" : null;
    public Backfill? Backfill { get; set; }
    public KitGpu KitGpu => (KitGpu)Gpu!;
    public Sender Sender => (Sender)Surface!;
}

public static class DashKit
{
    static DashKit()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(System.IO.Path.Join(dir.FullName, "Cinder.sln"))) dir = dir.Parent;
        if (Environment.GetEnvironmentVariable("CINDER_UI") is not { Length: > 0 } && dir != null)
            WebUi.Here = System.IO.Path.GetFullPath(System.IO.Path.Join(dir.FullName, "..", "cinder-ui", "ui"));
    }

    public const string Key = "kkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkkk";

    public static Dictionary<string, string> Ask => new() { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1" };

    public static Dictionary<string, string> K => new() { ["X-Cinder-Key"] = Key };

    public static Platform Platform(IOutput? output = null) => new()
    {
        Clock = SystemClock.Instance,
        Random = new PyRandom(),
        Secrets = SystemSecrets.Instance,
        Files = RealFileSystem.Instance,
        Processes = ProcessRunner.Instance,
        Out = output ?? new CaptureOutput(),
        Env = new Env(new Dictionary<string, string>()),
    };

    public static Config Config(string dbPath = "/nonexistent/x.db") => new() { AllowedGuildId = 1, OwnerId = 5, LocalModel = "m", PingHours = 2.0, DbPath = dbPath };

    public static KitBot Bot(Memory memory)
    {
        var bot = new KitBot(memory, Config());
        bot.Gate = new KitGate(memory);
        return bot;
    }

    public static Dash Dash(Memory memory, string basePath = "/cinder", Func<double>? clock = null, KitBot? bot = null, string? root = null, string? data = null, Platform? platform = null)
    {
        bot ??= Bot(memory);
        return new(bot, bot.Config, Key, basePath, platform ?? Platform(), live: bot.Live, root: root, data: data,
            smi: () => Task.FromResult("RTX, 6000, 16000, 12\n"), target: new Board(), clock: clock);
    }

    public static T Go<T>(Dash d, Func<LocalClient, Task<T>> fn)
    {
        var app = WebApp.BuildApp(d, new Dictionary<string, string>());
        var c = new LocalClient(app) { RunStartup = false };
        try
        {
            return fn(c).GetAwaiter().GetResult();
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    public static Dictionary<string, string> Csrf(Dash d)
    {
        var token = d.Mint();
        return new() { ["X-Cinder-Csrf"] = token, ["Cookie"] = "cinder_csrf=" + token };
    }

    public static Task<Answered> Post(LocalClient c, Dash d, string path, object? body = null, Dictionary<string, string>? extra = null)
    {
        var h = Ask;
        foreach (var kv in Csrf(d)) h[kv.Key] = kv.Value;
        foreach (var kv in extra ?? new()) h[kv.Key] = kv.Value;
        return c.Post(path, body ?? new Row(), h);
    }

    public static JsonNode? J(string json) => JsonNode.Parse(json);
}
