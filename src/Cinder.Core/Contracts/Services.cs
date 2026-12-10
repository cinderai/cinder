using System.Text.Json.Nodes;

namespace Cinder.Core;

public interface ISurface
{
    Task<long> Send(long channelId, string text, long? replyTo = null);

    Task<long> Say(long channelId, string text);

    Task<long?> SendStatus(long channelId, string text);

    Task EditStatus(long channelId, long messageId, string text);

    Task<long> SendImage(long channelId, byte[] data, string filename, long? replace = null);

    Task<bool> RestrictedChannel(long channelId);

    Task<string> Standing(long userId);

    Task React(long channelId, long messageId, string emoji);

    Task StartTyping(long channelId);

    Task StopTyping(long channelId);

    Task<long?> VoiceChannelOf(long userId);

    Task SetAvatar(byte[] data);

    Task<long> OpenDm(long userId) => Task.FromResult(0L);
}

public interface IHeld
{
    string? Held { get; set; }
}

public interface IModelService
{
    string Name { get; }

    Task Load(CancellationToken ct = default);

    Task Unload(CancellationToken ct = default);

    Task<bool> Health(CancellationToken ct = default);

    bool Remote => false;

    Task Close() => Task.CompletedTask;
}

public interface ILlmClient : IHeld
{
    string Model { get; }

    JsonObject? LastStats { get; }

    Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default);
}

public interface IChatModel : ILlmClient, IModelService
{
}

public interface IOllama : IChatModel
{
    Task<JsonNode?> Running(CancellationToken ct = default);
}

public interface IDeepSeek
{
    Task<string> Ask(string question, string system = "Answer briefly. Plain text, no markdown headers.", CancellationToken ct = default);

    Task Close() => Task.CompletedTask;
}

public interface IImageClient : IModelService
{
    string Warm { get; set; }

    bool Polls => true;

    Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default);

    Task<JsonNode?> Progress(CancellationToken ct = default);

    Task<JsonNode?> RefsStatus(CancellationToken ct = default);
}

public interface IWhisperClient : IModelService
{
    Task<string> Transcribe(byte[] wav, CancellationToken ct = default);
}

public interface ITtsClient : IModelService
{
    Func<JsonObject?>? Tuning { get; set; }

    Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default);
}

public interface IGpu : IHeld
{
    IReadOnlyDictionary<string, IModelService> Clients { get; }

    bool Locked { get; }

    bool AnyLoading { get; }

    bool Leased => false;

    Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default);

    Task Release(string name, CancellationToken ct = default);

    Task ReleaseAll(CancellationToken ct = default);

    JsonObject Status();
}

public interface IVoiceControl
{
    bool Connected { get; }

    long? ChannelId { get; }

    Task JoinVc(long channelId);

    Task LeaveVc(string reason = "asked");

    string? ChangeVoice(double? pitch, double? speed, bool reset) => null;
}

public interface IVoice : IVoiceControl
{
    bool Talking { get; }

    IVoiceLink? Link { get; }

    ITtsClient? Tts { get; }

    VoiceConnector? Connector { get; set; }

    Func<long, string?>? Namer { get; set; }

    Func<int>? Crowd { get; set; }

    void SetListener(VoiceListener listener);

    Task Speak(string text);

    IReadOnlyDictionary<string, long> PacketCounts => new Dictionary<string, long>();

    JsonObject? DaveInfo => null;
}

public delegate void PcmSink(long userId, string name, byte[] pcm);

public interface IVoiceLink
{
    Task Play(string path, CancellationToken ct = default);

    Task Stop();

    Task Disconnect();

    Dave? Dave => null;

    void WatchDrop(Action dropped) { }
}

public delegate Task<IVoiceLink> VoiceConnector(long channelId, PcmSink onPcm);

public delegate Task VoiceListener(long userId, string name, string text, bool directed, bool small, bool quiet);

public interface IScreen
{
    Task<byte[]> Shot(CancellationToken ct = default);

    Task<byte[]> Clip(int seconds, CancellationToken ct = default);
}

public sealed record FetchedPage(string Url, string Kind, byte[] Data, string? Charset);

public interface IFetcher
{
    Task<FetchedPage> Get(string url, long cap, IReadOnlyDictionary<string, string> kinds, CancellationToken ct = default);
}

public interface ISearch
{
    Task<List<JsonObject>> Text(string query, CancellationToken ct = default);

    Task<List<string>> Images(string query, CancellationToken ct = default);
}

public interface IAccount
{
    Task Presence(string kind, string text);

    Task Presence(string kind, string text, string? state, double? start) => Presence(kind, text);

    Task Edit(string field, byte[] data);

    Task Bio(string text);

    Task Username(string name);

    IReadOnlyList<string> Names();
}
