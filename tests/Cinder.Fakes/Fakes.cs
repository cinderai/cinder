using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Fakes;

public static class Ev
{
    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (int x, long y) => x == y,
        (long x, int y) => x == y,
        (byte[] x, byte[] y) => x.SequenceEqual(y),
        _ => a.Equals(b),
    };

    public static bool Match(object?[] ev, object?[] want) => ev.Length == want.Length && ev.Zip(want).All(p => Same(p.First, p.Second));

    public static string Show(object?[] ev) => "(" + string.Join(", ", ev.Select(e => e is byte[] b ? Py.Repr(b) : Py.Repr(e))) + ")";
}

public class FakeSurface : ISurface
{
    public readonly List<object?[]> Events = new();
    public readonly List<(long Channel, string Filename)> Files = new();
    public long NextId = 1000;
    public long? VoiceChannel = 55;
    public readonly Dictionary<long, string> Ranks = new();
    public readonly HashSet<long> Restricted = new();

    public long DmChannel;

    public virtual Task<long> OpenDm(long userId) => Task.FromResult(DmChannel);

    public long NewId() => ++NextId;

    public bool Has(params object?[] want) => Events.Any(e => Ev.Match(e, want));

    public List<object?[]> Kind(string kind) => Events.Where(e => (string?)e[0] == kind).ToList();

    public virtual Task<long> Send(long channelId, string text, long? replyTo = null)
    {
        Events.Add(["send", channelId, text, replyTo]);
        return Task.FromResult(NewId());
    }

    public virtual Task<long> Say(long channelId, string text)
    {
        Events.Add(["say", channelId, text]);
        return Task.FromResult(NewId());
    }

    public virtual Task<long?> SendStatus(long channelId, string text)
    {
        Events.Add(["status", channelId, text]);
        return Task.FromResult<long?>(NewId());
    }

    public virtual Task EditStatus(long channelId, long messageId, string text)
    {
        Events.Add(["edit_status", messageId, text]);
        return Task.CompletedTask;
    }

    public virtual Task<long> SendImage(long channelId, byte[] data, string filename, long? replace = null)
    {
        Events.Add(["image", channelId, data]);
        Files.Add((channelId, filename));
        if (replace != null)
        {
            Events.Add(["replaced", replace]);
            return Task.FromResult(replace.Value);
        }
        return Task.FromResult(NewId());
    }

    public virtual Task<bool> RestrictedChannel(long channelId) => Task.FromResult(Restricted.Contains(channelId));

    public virtual Task<string> Standing(long userId) => Task.FromResult(Ranks.TryGetValue(userId, out var r) ? r : "crew");

    public virtual Task React(long channelId, long messageId, string emoji)
    {
        Events.Add(["react", messageId, emoji]);
        return Task.CompletedTask;
    }

    public virtual Task StartTyping(long channelId)
    {
        Events.Add(["typing", channelId]);
        return Task.CompletedTask;
    }

    public virtual Task StopTyping(long channelId)
    {
        Events.Add(["stop_typing", channelId]);
        return Task.CompletedTask;
    }

    public virtual Task<long?> VoiceChannelOf(long userId) => Task.FromResult(VoiceChannel);

    public virtual Task SetAvatar(byte[] data)
    {
        Events.Add(["avatar", data]);
        return Task.CompletedTask;
    }
}

public sealed record LlmCall(List<JsonObject> Messages, JsonArray? Tools, bool? Think, int? MaxTokens, double? Temperature);

public class FakeLLM(IEnumerable<object> replies) : ILlmClient
{
    public readonly List<object> Replies = replies.ToList();
    public readonly List<LlmCall> Calls = new();

    public string Model { get; set; } = "fake";
    public JsonObject? LastStats { get; set; }
    public string? Held { get; set; }

    public virtual Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
    {
        Calls.Add(new LlmCall(messages.Select(m => (JsonObject)m.DeepClone()).ToList(), tools, think, maxTokens, temperature));
        if (Replies.Count == 0) throw new PyError("IndexError", "pop from empty list");
        var reply = Replies[0];
        Replies.RemoveAt(0);
        if (reply is Exception err) throw err;
        return Task.FromResult((JsonObject)((JsonObject)reply).DeepClone());
    }
}

public static class Llm
{
    public static JsonObject Call(string name, JsonObject? args = null) => new()
    {
        ["role"] = "assistant",
        ["content"] = "",
        ["tool_calls"] = new JsonArray(new JsonObject { ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() } }),
    };

    public static JsonObject Say(string text) => new() { ["role"] = "assistant", ["content"] = text };
}

public class FakeImage : IImageClient
{
    public readonly List<string> Prompts = new();
    public readonly List<bool> Portraits = new();
    public readonly List<(IReadOnlyList<string>? Refs, double? Scale)> Refs = new();
    public readonly List<string> Tiers = new();
    public byte[] Result = "png-bytes"u8.ToArray();

    public string Name => "image";
    public string Warm { get; set; } = "sfw";
    public virtual bool Polls => false;

    public virtual Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
    {
        Tiers.Add(tier);
        Prompts.Add(prompt);
        Portraits.Add(selfPortrait);
        Refs.Add((refs, refScale));
        return Task.FromResult(Result);
    }

    public virtual Task<JsonNode?> Progress(CancellationToken ct = default) => throw new PyError("AttributeError", "'FakeImage' object has no attribute 'progress'");

    public virtual Task<JsonNode?> RefsStatus(CancellationToken ct = default) => Task.FromResult<JsonNode?>(new JsonObject());

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
}

public class FakeDeepSeek(string answer = "forty two") : IDeepSeek
{
    public string Answer = answer;
    public readonly List<string> Questions = new();

    public Task<string> Ask(string question, string system = "Answer briefly. Plain text, no markdown headers.", CancellationToken ct = default)
    {
        Questions.Add(question);
        return Task.FromResult(Answer);
    }
}

public class FakeVoice : IVoiceControl
{
    public long? Joined;

    public bool Connected => Joined != null;

    public long? ChannelId => Joined;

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
}

public class FakeScreen : IScreen
{
    public int Shots;
    public readonly List<int> Clips = new();
    public byte[] ClipData = "mp4-bytes"u8.ToArray();

    public Task<byte[]> Shot(CancellationToken ct = default)
    {
        Shots++;
        return Task.FromResult("screen-png"u8.ToArray());
    }

    public Task<byte[]> Clip(int seconds, CancellationToken ct = default)
    {
        Clips.Add(seconds);
        return Task.FromResult(ClipData);
    }
}

public sealed class ManualClock
{
    public double Now = 1000.0;

    public double Call() => Now;

    public static implicit operator Func<double>(ManualClock c) => c.Call;
}

public sealed class CaptureOutput : IOutput
{
    public readonly List<string> Lines = new();

    public void Print(string line) => Lines.Add(line);
}
