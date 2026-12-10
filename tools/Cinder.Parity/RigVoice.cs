using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Parity;

public sealed partial class Rig
{
    VoiceManager? vm;
    ParityLink? link;
    readonly Queue<string> heardTexts = new();
    readonly Queue<string> replies = new();

    static JsonObject Blob(byte[] data) => new() { ["bytes"] = (long)data.Length, ["sha256"] = Py.Sha256Hex(data) };

    sealed class ParityLink(Rig rig, double playS) : IVoiceLink
    {
        TaskCompletionSource? halt;

        public async Task Play(string path, CancellationToken ct = default)
        {
            rig.Note(new JsonObject { ["link"] = "play", ["wav"] = Blob(File.ReadAllBytes(path)) });
            var h = halt = new TaskCompletionSource();
            try
            {
                await rig.Clock.WaitFor(async c => { await h.Task.WaitAsync(c); }, playS);
            }
            catch (PyTimeoutError)
            {
            }
            halt = null;
        }

        public Task Stop()
        {
            rig.Note(new JsonObject { ["link"] = "stop", ["playing"] = halt != null });
            halt?.TrySetResult();
            return Task.CompletedTask;
        }

        public Task Disconnect()
        {
            rig.Note(new JsonObject { ["link"] = "disconnect" });
            return Task.CompletedTask;
        }
    }

    sealed class ParityTts(Rig rig) : ITtsClient
    {
        public string Name => "tts";
        public Func<JsonObject?>? Tuning { get; set; }

        public Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default)
        {
            rig.Note(new JsonObject { ["tts"] = "speak", ["text"] = text });
            return Task.FromResult(Py.Utf8("wav:" + text));
        }

        public Task Load(CancellationToken ct = default) => Task.CompletedTask;
        public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    sealed class ParityWhisper(Rig rig) : IWhisperClient
    {
        public string Name => "whisper";

        public Task<string> Transcribe(byte[] wav, CancellationToken ct = default)
        {
            rig.Note(new JsonObject { ["whisper"] = "transcribe", ["wav"] = Blob(wav) });
            return Task.FromResult(rig.heardTexts.Count > 0 ? rig.heardTexts.Dequeue() : "hi cinder");
        }

        public Task Load(CancellationToken ct = default) => Task.CompletedTask;
        public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    static JsonNode? Plain(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, Plain(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(Plain).ToArray()),
        _ => node?.DeepClone(),
    };

    void BuildVoice()
    {
        if (scenario.Meta["voice"] is not JsonObject opts) return;
        Loop.KeepPending = true;
        double Num(string key, double fallback) => opts[key] is { } n ? Py.Float(PyJson.ToPlain(n)) : fallback;
        var playS = Num("play_s", 0.737);
        var crowd = (int)Num("crowd", 3);
        var names = new Dictionary<long, string>();
        if (opts["names"] is JsonObject n)
            foreach (var (k, v) in n) names[Py.Int(k)] = (string)v!;
        link = new ParityLink(this, playS);
        vm = new VoiceManager(Platform, tts: new ParityTts(this), whisper: new ParityWhisper(this), connector: (channelId, onPcm) =>
        {
            Note(new JsonObject { ["link"] = "connect", ["channel"] = channelId });
            return Task.FromResult<IVoiceLink>(link);
        }, stubborn: Num("stubborn", 0.25), tick: Num("tick", 0.1), bargeMs: (int)Num("barge_ms", 900), graceMs: (int)Num("grace_ms", 400),
            gapMs: (int)Num("gap_ms", 300), holdMs: (int)Num("hold_ms", 4000), recentS: Num("recent_s", 12), gapAfterMs: (int)Num("gap_after_ms", 700),
            shortMs: (int)Num("short_ms", 1200), maxReplies: (int)Num("max_replies", 3), windowS: Num("window_s", 60), tapeOff: true)
        {
            Crowd = () => crowd,
            Namer = id => names.GetValueOrDefault(id),
            Record = (kind, text, info) => Note(new JsonObject { ["record"] = kind, ["text"] = text, ["info"] = Plain(info) }),
        };
        vm.SetListener(async (userId, name, text, directed, small, quiet) =>
        {
            Note(new JsonObject { ["voice"] = "heard", ["args"] = new JsonArray(userId, name, text, directed, small, quiet) });
            if (replies.Count > 0)
            {
                var reply = replies.Dequeue();
                _ = Aio.Spawn(() => SayVoice(reply));
            }
            await Task.CompletedTask;
        });
    }

    async Task SayVoice(string text)
    {
        try
        {
            await vm!.Speak(text);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Note(new JsonObject { ["voice"] = "speak_failed", ["error"] = err is PyError p ? p.PyRepr : Errs.Repr(err) });
        }
    }

    static byte[] Signal(JsonObject ev)
    {
        var level = ev["level"] is { } l ? (short)Py.Int(PyJson.ToPlain(l)) : (short)3000;
        var output = new byte[1920 * 2];
        if ((string?)ev["pattern"] == "square")
        {
            var period = ev["period"] is { } p ? Py.Int(PyJson.ToPlain(p)) : 48;
            for (var i = 0; i < 1920; i++) BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(i * 2), (i / period) % 2 == 0 ? level : (short)-level);
            return output;
        }
        for (var i = 0; i < 1920; i++) BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(i * 2), level);
        return output;
    }

    bool VoiceLine(JsonObject line)
    {
        switch ((string?)line["kind"])
        {
            case "whisper": heardTexts.Enqueue((string)line["text"]!); return true;
            case "reply": replies.Enqueue((string)line["text"]!); return true;
            default: return false;
        }
    }

    async Task<(bool Handled, JsonNode? Result)> VoiceEvent(JsonObject ev)
    {
        var type = (string?)ev["type"];
        if (type == null || !type.StartsWith("voice_")) return (false, null);
        var v = vm ?? throw new InvalidOperationException("voice event in a scenario without a voice meta");
        switch (type)
        {
            case "voice_join":
                await v.JoinVc(Py.Int(PyJson.ToPlain(ev["channel"])));
                return (true, null);
            case "voice_leave":
                await v.LeaveVc((string?)ev["reason"] ?? "asked");
                return (true, null);
            case "voice_speak":
                {
                    var text = (string)ev["text"]!;
                    if (Py.Truthy(PyJson.ToPlain(ev["wait"]))) await SayVoice(text);
                    else _ = Aio.Spawn(() => SayVoice(text));
                    return (true, null);
                }
            case "voice_pcm":
                {
                    var pcm = Signal(ev);
                    var every = ev["every"] is { } e ? Py.Float(PyJson.ToPlain(e)) : 0.02;
                    var frames = ev["frames"] is { } f ? Py.Int(PyJson.ToPlain(f)) : 1;
                    var user = Py.Int(PyJson.ToPlain(ev["user_id"]));
                    var name = (string)ev["name"]!;
                    for (var i = 0; i < frames; i++)
                    {
                        v.OnPcm(user, name, pcm);
                        if (every != 0) await Clock.Sleep(every);
                    }
                    return (true, null);
                }
            case "voice_state":
                {
                    var latestBy = new JsonObject();
                    foreach (var (k, n) in v.LatestBy) latestBy[k] = n;
                    var counts = new JsonObject();
                    foreach (var (k, n) in v.Counts) counts[k] = n;
                    return (true, new JsonObject
                    {
                        ["connected"] = v.Connected,
                        ["talking"] = v.Talking,
                        ["stubborn_now"] = v.StubbornNow,
                        ["seq"] = v.Seq,
                        ["latest"] = v.Latest,
                        ["latest_by"] = latestBy,
                        ["replies"] = (long)v.Replies.Count,
                        ["counts"] = counts,
                    });
                }
            default:
                throw new InvalidOperationException("unknown event type " + type);
        }
    }
}
