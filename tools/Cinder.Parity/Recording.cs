using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Parity;

public sealed class RecordingSurface(Rig rig) : FakeSurface
{
    public void Configure(JsonObject line)
    {
        if (line["restricted"] is JsonArray restricted)
            foreach (var a in restricted) Restricted.Add(Py.Int(PyJson.ToPlain(a)));
        if (line["ranks"] is JsonObject ranks)
            foreach (var (k, v) in ranks) Ranks[Py.ParseInt(k)] = (string)v!;
        if (line.ContainsKey("voice_channel")) VoiceChannel = line["voice_channel"] is { } vc ? Py.Int(PyJson.ToPlain(vc)) : null;
    }

    void Note(string call, JsonArray args, JsonNode? ret) => rig.Note(new JsonObject { ["surface"] = call, ["args"] = args, ["ret"] = ret });

    static JsonNode? N(object? v) => v is byte[] b ? Transcript.Bytes(b) : PyJson.FromPlain(v);

    static JsonArray A(params object?[] items) => new(items.Select(N).ToArray());

    public override async Task<long> Send(long channelId, string text, long? replyTo = null)
    {
        var id = await base.Send(channelId, text, replyTo);
        Note("send", A(channelId, text, replyTo), id);
        return id;
    }

    public override async Task<long> Say(long channelId, string text)
    {
        var id = await base.Say(channelId, text);
        Note("say", A(channelId, text), id);
        return id;
    }

    public override async Task<long?> SendStatus(long channelId, string text)
    {
        var id = await base.SendStatus(channelId, text);
        Note("send_status", A(channelId, text), id);
        return id;
    }

    public override async Task EditStatus(long channelId, long messageId, string text)
    {
        await base.EditStatus(channelId, messageId, text);
        Note("edit_status", A(channelId, messageId, text), null);
    }

    public override async Task<long> SendImage(long channelId, byte[] data, string filename, long? replace = null)
    {
        var id = await base.SendImage(channelId, data, filename, replace);
        Note("send_image", A(channelId, data, filename, replace), id);
        return id;
    }

    public override async Task<bool> RestrictedChannel(long channelId)
    {
        var ok = await base.RestrictedChannel(channelId);
        Note("restricted_channel", A(channelId), ok);
        return ok;
    }

    public override async Task<string> Standing(long userId)
    {
        var s = await base.Standing(userId);
        Note("standing", A(userId), s);
        return s;
    }

    public override async Task React(long channelId, long messageId, string emoji)
    {
        await base.React(channelId, messageId, emoji);
        Note("react", A(channelId, messageId, emoji), null);
    }

    public override async Task StartTyping(long channelId)
    {
        await base.StartTyping(channelId);
        Note("start_typing", A(channelId), null);
    }

    public override async Task StopTyping(long channelId)
    {
        await base.StopTyping(channelId);
        Note("stop_typing", A(channelId), null);
    }

    public override async Task<long?> VoiceChannelOf(long userId)
    {
        var v = await base.VoiceChannelOf(userId);
        Note("voice_channel_of", A(userId), v);
        return v;
    }

    public override async Task SetAvatar(byte[] data)
    {
        await base.SetAvatar(data);
        Note("set_avatar", A(data), null);
    }
}

public sealed class ScriptLlm(Rig rig) : ILlmClient
{
    public string Model => "scripted";
    public JsonObject? LastStats => null;
    public string? Held { get; set; }

    public Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
    {
        var names = tools == null ? null : new JsonArray(tools.Select(t => (JsonNode?)JsonValue.Create((string?)t?["function"]?["name"])).ToArray());
        rig.Note(new JsonObject
        {
            ["llm"] = "chat",
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode?)m.DeepClone()).ToArray()),
            ["tools"] = names,
            ["tools_sha"] = tools == null ? null : rig.ToolsSha(tools),
            ["think"] = think,
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
        });
        var next = rig.NextLlm();
        if (next["error"] is { } err) throw Rig.Error((string)err!, (string?)next["message"] ?? "");
        return Task.FromResult((JsonObject)next["reply"]!.DeepClone());
    }
}

public sealed class RecordingImage(Rig rig) : IImageClient
{
    public string Name => "image";
    public string Warm { get; set; } = "sfw";

    public Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
    {
        rig.Note(new JsonObject
        {
            ["image"] = "generate",
            ["args"] = new JsonObject
            {
                ["prompt"] = prompt,
                ["width"] = width,
                ["height"] = height,
                ["self_portrait"] = selfPortrait,
                ["refs"] = refs == null ? null : new JsonArray(refs.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()),
                ["ref_scale"] = refScale,
                ["tier"] = tier,
            },
        });
        var next = rig.NextImage();
        if (next["error"] is { } err) throw Rig.Error((string)err!, (string?)next["message"] ?? "");
        return Task.FromResult(Py.Utf8((string?)next["bytes_text"] ?? "png-bytes"));
    }

    public Task<JsonNode?> Progress(CancellationToken ct = default) => Task.FromResult<JsonNode?>(null);

    public Task<JsonNode?> RefsStatus(CancellationToken ct = default) => Task.FromResult<JsonNode?>(new JsonObject());

    public Task Load(CancellationToken ct = default)
    {
        rig.Note(new JsonObject { ["image"] = "load" });
        return Task.CompletedTask;
    }

    public Task Unload(CancellationToken ct = default)
    {
        rig.Note(new JsonObject { ["image"] = "unload" });
        return Task.CompletedTask;
    }

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
}

public sealed class RecordingDeepSeek(Rig rig) : IDeepSeek
{
    public Task<string> Ask(string question, string system = "Answer briefly. Plain text, no markdown headers.", CancellationToken ct = default)
    {
        rig.Note(new JsonObject { ["deepseek"] = "ask", ["question"] = question });
        return Task.FromResult(rig.NextDeepseek());
    }
}

public sealed class RecordingVoice(Rig rig) : IVoiceControl
{
    public long? ChannelId { get; private set; }

    public bool Connected => ChannelId != null;

    public Task JoinVc(long channelId)
    {
        rig.Note(new JsonObject { ["voice"] = "join_vc", ["args"] = new JsonArray(channelId) });
        ChannelId = channelId;
        return Task.CompletedTask;
    }

    public Task LeaveVc(string reason = "asked")
    {
        rig.Note(new JsonObject { ["voice"] = "leave_vc", ["args"] = new JsonArray(reason) });
        ChannelId = null;
        return Task.CompletedTask;
    }
}

public sealed class RecordingScreen(Rig rig) : IScreen
{
    public Task<byte[]> Shot(CancellationToken ct = default)
    {
        rig.Note(new JsonObject { ["screen"] = "shot" });
        return Task.FromResult("screen-png"u8.ToArray());
    }

    public Task<byte[]> Clip(int seconds, CancellationToken ct = default)
    {
        rig.Note(new JsonObject { ["screen"] = "clip", ["args"] = new JsonArray(seconds) });
        return Task.FromResult("mp4-bytes"u8.ToArray());
    }
}
