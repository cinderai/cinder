using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;

namespace Cinder.Tests;

public class TabsService(bool up = true, string name = "svc") : IModelService
{
    public bool Up = up;
    public string Name => name;
    public Task Load(CancellationToken ct = default) => Task.CompletedTask;
    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(Up);
}

public sealed class TabsLlm() : TabsService(true, "llm"), IOllama
{
    public string Model => "m";
    public string? Held { get; set; }
    public JsonObject? LastStats => new() { ["model"] = "m", ["tokens"] = 40, ["prompt_tokens"] = 900, ["seconds"] = 1.5, ["per_second"] = 32.0 };

    public Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default) =>
        Task.FromResult(new JsonObject { ["role"] = "assistant", ["content"] = "" });

    public Task<JsonNode?> Running(CancellationToken ct = default) => Task.FromResult<JsonNode?>(new JsonObject
    {
        ["models"] = new JsonArray(new JsonObject { ["name"] = "m", ["size_vram"] = 5L * 1048576 * 1024, ["size"] = 5L * 1048576 * 1024, ["expires_at"] = "2026-12-04T20:00:00Z" }),
    });
}

public sealed class TabsGpu : IGpu
{
    public readonly List<string> Ensured = new();
    public Dictionary<string, IModelService> Map = new() { ["llm"] = new TabsLlm(), ["whisper"] = new TabsService(false, "whisper"), ["tts"] = new TabsService(true, "tts"), ["image"] = new TabsService(true, "image") };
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
    public Task ReleaseAll(CancellationToken ct = default) => Task.CompletedTask;
    public JsonObject Status() => new() { ["resident"] = new JsonArray("llm"), ["used_mb"] = 5500, ["budget_mb"] = 16000 };
}

public sealed class TabsTts : ITtsClient
{
    public readonly List<(string Text, JsonObject? Tune)> Said = new();
    public Func<JsonObject?>? Tuning { get; set; }
    public string Name => "tts";
    public Task Load(CancellationToken ct = default) => Task.CompletedTask;
    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);

    public Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default)
    {
        Said.Add((text, tune));
        return Task.FromResult(Encoding.ASCII.GetBytes("RIFF").Concat(new byte[40]).ToArray());
    }
}

public sealed class TabsVoice : IVoice
{
    public readonly TabsTts TabsTts = new();
    public readonly List<string> Spoken = new();
    public long? Joined;
    public bool Connected => Joined != null;
    public long? ChannelId => Joined;
    public bool Talking => false;
    public IReadOnlyDictionary<long, JsonObject> Counts => new Dictionary<long, JsonObject>();
    public IVoiceLink? Link => null;
    public ITtsClient? Tts => TabsTts;
    public VoiceConnector? Connector { get; set; }
    public Func<long, string?>? Namer { get; set; }
    public Func<int>? Crowd { get; set; }
    public void SetListener(VoiceListener listener) { }

    public Task JoinVc(long channelId)
    {
        Joined = channelId;
        return Task.CompletedTask;
    }

    public Task LeaveVc(string reason = "asked")
    {
        Joined = null;
        return Task.CompletedTask;
    }

    public Task Speak(string text)
    {
        Spoken.Add(text);
        return Task.CompletedTask;
    }
}

public sealed class TabsAccount : IAccount
{
    public readonly List<object[]> Calls = new();

    public Task Presence(string kind, string text)
    {
        Calls.Add(["presence", kind, text]);
        return Task.CompletedTask;
    }

    public Task Edit(string field, byte[] data)
    {
        Calls.Add(["edit", field]);
        return Task.CompletedTask;
    }

    public Task Bio(string text)
    {
        Calls.Add(["bio", text]);
        return Task.CompletedTask;
    }

    public Task Username(string name)
    {
        Calls.Add(["edit", "username"]);
        return Task.CompletedTask;
    }

    public IReadOnlyList<string> Names() => ["mia"];
}

public sealed class TabsCore : IMessageHandler
{
    public readonly Dictionary<long, string> SteerMap = new();
    public readonly List<(long, string)> Nudged = new();
    public double? Seen => null;
    public double? Poked => null;
    public bool AnyLocked => false;
    public IReadOnlyDictionary<long, string>? Steers => SteerMap;
    public Task<string> OnMessage(Incoming msg) => Task.FromResult("skipped");

    public void Steer(long channelId, string? hint)
    {
        if (!string.IsNullOrEmpty(hint)) SteerMap[channelId] = hint;
        else SteerMap.Remove(channelId);
    }

    public Task<RunResult> Nudge(long channelId, string hint)
    {
        Nudged.Add((channelId, hint));
        return Task.FromResult(new RunResult());
    }
}

public sealed class TabsGate(Memory memory) : IGateView
{
    public bool Enabled() => true;
    public bool PingsOn() => memory.GetState("pings") != "off";
    public void SetPings(bool on) => memory.SetState("pings", on ? "on" : "off");
    public bool HasGuild() => true;
    public long? GuildId() => 1;
    public long? CrewId() => 77;
    public (int Crew, int Unverified)? Counts() => (2, 1);
}

public sealed class TabsLive : ILive
{
    public readonly List<long> Typed = new();
    public int Pings;
    public readonly List<bool> Setups = new();
    public string? Nick = "Cinder";
    public bool Deny;

    public Task<string?> MyNick() => Task.FromResult(Nick);

    public Task<bool> SetMyNick(string? nick)
    {
        if (Deny) return Task.FromResult(false);
        Nick = nick;
        return Task.FromResult(true);
    }

    public IReadOnlyList<ChannelInfo> TextChannels() => [new(TabsKit.General.ToString(), "general", "text")];
    public IReadOnlyList<ChannelInfo> VoiceChannels() => [new(TabsKit.VoiceId.ToString(), "hangout", "voice", ["mia"])];
    public IReadOnlyList<JsonObject> VoicePeople(long channelId) => [new() { ["name"] = "mia", ["muted"] = false, ["deaf"] = false }];

    public IReadOnlyList<JsonObject> Members(string query = "", int limit = 10)
    {
        var people = new[] { ("111111111111111111", "mia"), ("222222222222222222", "bo") };
        return people.Where(p => p.Item2.StartsWith(query.ToLowerInvariant(), StringComparison.Ordinal)).Take(limit)
            .Select(p => new JsonObject { ["id"] = p.Item1, ["name"] = p.Item2 }).ToList();
    }

    public string? MemberName(long userId) => userId switch { 1 => "mia", 2 => "bo", _ => null };

    public Task Typing(long channelId, double seconds = 8)
    {
        Typed.Add(channelId);
        return Task.CompletedTask;
    }

    public Task<JsonObject> Profile() => Task.FromResult(new JsonObject { ["id"] = "99", ["username"] = "cinder", ["global_name"] = "Cinder", ["avatar"] = null, ["banner"] = null, ["bio"] = "hi" });

    public JsonObject GuildInfo() => new()
    {
        ["name"] = "friends", ["id"] = "1", ["members"] = 9, ["humans"] = 7, ["bots"] = 2, ["text_channels"] = 1, ["voice_channels"] = 1,
        ["roles"] = 4, ["boost_tier"] = 0, ["created"] = 1600000000.0, ["owner"] = "ned", ["icon"] = null,
    };

    public Task<int> PingNow()
    {
        Pings++;
        return Task.FromResult(1);
    }

    public Task<string> RunSetup(bool undo = false)
    {
        Setups.Add(undo);
        return Task.FromResult(undo ? "undid it" : "set it up");
    }

    public void Forget() { }
}

public sealed class TabsBot(Memory memory, Config config) : IBot
{
    public Config Config => config;
    public Memory Memory => memory;
    public IToolbox? Tools { get; set; }
    public IVoice? Voice { get; set; }
    public ITtsClient? Tts => Voice?.Tts;
    public IMessageHandler? Core { get; set; }
    public IGpu? Gpu { get; set; }
    public IReflector? Reflector { get; set; }
    public ILive? Live { get; set; }
    public bool IsReady => true;
    public long? SelfId => 99;
    public long OwnerId => 5;
    public ISurface? Surface { get; set; }
    public IGateView? Gate { get; set; }
    public string? UserText => "namespace(id=99)";
    public double? Latency => 0.05;
    public Func<long, string?>? MemberName => _ => "ned";
    public GuildView? Guild => new(1, "friends", 9);
    public string? ChannelName(long channelId) => channelId == TabsKit.General ? "general" : channelId == TabsKit.VoiceId ? "hangout" : null;
}

public sealed class Tabs : IDisposable
{
    public required string Tmp;
    public required Dictionary<string, string> EnvVars;
    public required Dash D;
    public required TabsBot Bot;
    public required ManualClock Clock;
    public required FakeSurface Surface;
    public required TabsAccount Account;
    public required Core.Tools Tools;
    public required FakeImage Image;
    public required TabsLive Live;
    public Memory Memory => Bot.Memory;
    public TabsVoice Voice => (TabsVoice)Bot.Voice!;
    public TabsCore Core => (TabsCore)Bot.Core!;
    public TabsGpu Gpu => (TabsGpu)Bot.Gpu!;
    public Profile Profile => (Profile)Tools.Profile!;
    public string Root => Path.Join(Tmp, "root");
    public string Data => Path.Join(Tmp, "data");

    public void Dispose()
    {
        try
        {
            Directory.Delete(Tmp, true);
        }
        catch (IOException)
        {
        }
    }
}

public static class TabsKit
{
    public const long General = 123456789012345678;
    public const long VoiceId = 223456789012345678;
    public const string Key = DashKit.Key;
    public static readonly string[] Secrets = ["MTIzNDU2Nzg5MDEyMzQ1Njc4.GaBcDe.abcdefghijklmnopqrstuvwxyz12345", "sk-deepseekcanary123456", Key];
    public const string Canary = "purple-elephant-canary-text";
    public static readonly byte[] Png = [.. new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }, .. Enumerable.Repeat((byte)'x', 4000)];

    public static Tabs Build(Memory memory, ManualClock? clock = null)
    {
        clock ??= new ManualClock();
        var tmp = Directory.CreateTempSubdirectory("cinder-tabs-").FullName;
        var env = new Dictionary<string, string>();
        var platform = DashKit.Platform();
        platform = new Platform { Clock = platform.Clock, Random = platform.Random, Secrets = platform.Secrets, Files = platform.Files, Processes = platform.Processes, Out = platform.Out, Env = new Env(env) };
        var surface = new FakeSurface();
        var account = new TabsAccount();
        var profile = new Profile(memory, platform, account: account);
        var image = new FakeImage();
        var tools = new Core.Tools(surface, memory, platform, image: image, selfId: 99, clock: clock, profile: profile);
        var config = new Config
        {
            AllowedGuildId = 1, OwnerId = 5, LocalModel = "m", PingHours = 2.0, DbPath = Path.Join(tmp, "data", "c.db"),
            DiscordToken = Secrets[0], DeepseekApiKey = Secrets[1], WebKey = Key,
        };
        var live = new TabsLive();
        var bot = new TabsBot(memory, config)
        {
            Tools = tools, Voice = new TabsVoice(), Core = new TabsCore(), Gpu = new TabsGpu(), Surface = surface, Gate = new TabsGate(memory), Live = live,
        };
        var root = Path.Join(tmp, "root");
        Directory.CreateDirectory(Path.Join(root, "services"));
        File.WriteAllText(Path.Join(root, "persona.md"), "you are cinder\n");
        File.WriteAllText(Path.Join(root, "appearance.md"), "gray hair\n");
        File.WriteAllText(Path.Join(root, "look.txt"), "1girl, cat ears\n");
        File.WriteAllText(Path.Join(root, "services", "image_server.py"), "NEGATIVE = (\n    \"lowres, \"\n    \"bad hands\"\n)\n");
        var d = new Dash(bot, config, Key, "/cinder", platform, live: live, root: root, data: Path.Join(tmp, "data"),
            smi: () => Task.FromResult("RTX, 6000, 16000, 12\n"), apps: () => Task.FromResult("1234, /usr/bin/ollama, 5000\n"),
            target: new Board(), clock: clock, mono: clock);
        d.ImportCheck = _ => Task.FromResult(new Row());
        d.HelperCheck = _ => Task.FromResult<string?>(null);
        d.OllamaLoaded = () => Task.FromResult(new List<string>());
        d.OllamaStop = _ => Task.CompletedTask;
        d.OwnerNote = _ => Task.CompletedTask;
        d.MaintenancePath = Path.Join(tmp, "maintenance");
        return new Tabs { EnvVars = env, Tmp = tmp, D = d, Bot = bot, Clock = clock, Surface = surface, Account = account, Tools = tools, Image = image, Live = live };
    }

    public static T Run<T>(Dash d, Func<LocalClient, Task<T>> fn)
    {
        var c = new LocalClient(d.App()) { RunStartup = false };
        try
        {
            return fn(c).GetAwaiter().GetResult();
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    public static Dictionary<string, string> Auth(Dash d, Dictionary<string, string>? extra = null)
    {
        var token = d.Mint();
        var h = new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1", ["X-Cinder-Csrf"] = token, ["Cookie"] = "cinder_csrf=" + token };
        foreach (var kv in extra ?? new()) h[kv.Key] = kv.Value;
        return h;
    }

    public static async Task<(int Status, JsonNode? Json, byte[] Raw)> Post(LocalClient c, Dash d, string path, object? body = null, Dictionary<string, string>? extra = null)
    {
        var r = await c.Post("/cinder" + path, body ?? new Row(), Auth(d, extra));
        JsonNode? json = null;
        try
        {
            json = r.Json;
        }
        catch (Exception)
        {
        }
        return (r.Status, json, r.Body);
    }

    public static async Task<JsonNode?> GetJson(LocalClient c, string path) => (await c.Get("/cinder" + path, DashKit.K)).Json;
}
