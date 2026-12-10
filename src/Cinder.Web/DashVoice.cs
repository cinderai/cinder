using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public static readonly Dictionary<string, (double Low, double High, double Default)> TuneRanges = new()
    {
        ["pitch"] = (0.5, 2.0, VoiceOverride.DefaultVoice.Pitch),
        ["tempo"] = (0.5, 2.0, VoiceOverride.DefaultVoice.Tempo),
        ["length"] = (0.5, 2.0, VoiceOverride.DefaultVoice.Length),
    };
    public static readonly string[] Tags = ["laugh", "giggle", "sigh", "gasp", "hmm", "aww"];

    static readonly PyRegex TagRe = Py.Re(@"\[(\w+)\]");

    public Row Tune()
    {
        var output = new Row();
        foreach (var (k, v) in TuneRanges) output[k] = v.Default;
        try
        {
            var saved = PyJson.ToPlain(PyJson.Loads(File.ReadAllText(System.IO.Path.Join(Data, "voice.json"), new System.Text.UTF8Encoding(false, true))));
            if (saved is not IEnumerable<KeyValuePair<string, object?>> map) throw new PyError("AttributeError", "no get");
            var dict = map.ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var (key, (low, high, _)) in TuneRanges)
                if (dict.GetValueOrDefault(key) is long or double or bool)
                    output[key] = Math.Max(low, Math.Min(high, Py.Float(dict[key])));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PyError or System.Text.DecoderFallbackException)
        {
        }
        return output;
    }

    public bool SelfVoiceOn()
    {
        try
        {
            var saved = JsonNode.Parse(File.ReadAllText(System.IO.Path.Join(Data, "voice.json")));
            return saved?["self_voice"] is not JsonValue b || !b.TryGetValue<bool>(out var flag) || flag;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return true;
        }
    }

    void SaveVoice(Row tune, bool on)
    {
        Directory.CreateDirectory(Data);
        var row = new Row();
        foreach (var kv in tune) row[kv.Key] = kv.Value;
        row["self_voice"] = on;
        var tmp = System.IO.Path.Join(Data, "voice.json.tmp");
        File.WriteAllText(tmp, Py.JsonDumps(row));
        File.Move(tmp, System.IO.Path.Join(Data, "voice.json"), true);
    }

    public JsonObject? TuneJson() => (JsonObject?)PyJson.FromPlain(Tune());

    public Row TuneFrom(JsonObject data)
    {
        var output = Tune();
        foreach (var (key, (low, high, _)) in TuneRanges)
        {
            if (!data.ContainsKey(key)) continue;
            var value = Get(data, key);
            if (value is bool || value is not (long or double) || !double.IsFinite(Py.Float(value)))
                throw new Fail(400, Py.F("%s must be a number", key));
            output[key] = Py.Round(Math.Max(low, Math.Min(high, Py.Float(value))), 3);
        }
        return output;
    }

    public Task<Reply> VoiceTab(Req req)
    {
        var channelId = Voice?.ChannelId;
        var ranges = new Row();
        foreach (var (k, v) in TuneRanges) ranges[k] = new List<object?> { v.Low, v.High, v.Default };
        return Task.FromResult(Answer(new Row
        {
            ["voice"] = VoiceInfo(),
            ["people"] = channelId is { } c && c != 0 ? Live!.VoicePeople(c).ToList() : new List<JsonObject>(),
            ["channels"] = ChannelRows(Live!.VoiceChannels()),
            ["heard"] = Board.Heard.ToList(),
            ["turns"] = Board.Turns.ToList(),
            ["tune"] = Tune(),
            ["self_voice"] = SelfVoiceOn(),
            ["ranges"] = ranges,
            ["tags"] = Tags.ToList(),
        }));
    }

    IVoice VoiceOrNone(string attr) => Voice ?? throw new PyError("AttributeError", Py.F("'NoneType' object has no attribute '%s'", attr));

    public async Task<Reply> VoiceJoin(Req req)
    {
        var data = Body(req);
        var channel = Snowflake(data, "channel")!.Value;
        if (!Live!.VoiceChannels().Select(c => c.Id).Contains(Py.Str(channel))) throw new Fail(400, "unknown voice channel");
        RateLimits.Hit("join", 3.0);
        await VoiceOrNone("join_vc").JoinVc(channel);
        return Answer(new Row { ["ok"] = true });
    }

    public async Task<Reply> VoiceLeave(Req req)
    {
        Body(req);
        if (!(Voice?.Connected ?? false)) throw new Fail(409, "not in voice");
        await Voice!.LeaveVc("dashboard");
        return Answer(new Row { ["ok"] = true });
    }

    public Task<Reply> VoiceSpeak(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 600);
        var v = Voice;
        if (!(v?.Connected ?? false)) throw new Fail(409, "not in voice");
        if (Cinder.Core.Tools.HasSlur(text)) throw new Fail(400, "can't say that word");
        RateLimits.Hit("speak", 2.0);
        _ = Aio.Spawn(() => RunSpeak(v!, text));
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public async Task RunSpeak(IVoice v, string text)
    {
        try
        {
            await v.Speak(text);
        }
        catch (Exception err)
        {
            Platform.Out.Print("web: speaking failed: " + WebMod.Repr(err));
        }
    }

    public async Task<Reply> VoicePreview(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 600);
        var tune = data["tune"] is JsonObject t ? TuneFrom(t) : Tune();
        var tts = Tts ?? throw new Fail(503, "no tts service");
        var said = Cinder.Core.Voice.Speakable(text);
        if (said.Length == 0) throw new Fail(400, "nothing to say in that");
        RateLimits.Hit("preview", 1.0);
        var gpu = Gpu;
        if (gpu != null && gpu.Clients.ContainsKey("tts")) await gpu.Ensure("tts");
        var wav = await tts.Speak(said, (JsonObject?)PyJson.FromPlain(tune));
        return Reply.Bytes(wav, "audio/wav");
    }

    public Task<Reply> VoiceTune(Req req)
    {
        var data = Body(req);
        var tune = TuneFrom(data);
        var on = SelfVoiceOn();
        if (data.ContainsKey("self_voice"))
        {
            if (Get(data, "self_voice") is not bool flag) throw new Fail(400, "self_voice must be true or false");
            on = flag;
        }
        SaveVoice(tune, on);
        Platform.Out.Print("web: voice tuned " + PyDictRepr(tune));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["tune"] = tune, ["self_voice"] = on }));
    }

    public Task<Reply> VoiceReset(Req req)
    {
        Body(req);
        var tune = new Row();
        foreach (var (k, v) in TuneRanges) tune[k] = v.Default;
        SaveVoice(tune, SelfVoiceOn());
        Platform.Out.Print("web: voice reset " + PyDictRepr(tune));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["tune"] = tune }));
    }

    public static string PyDictRepr(Row row) => "{" + string.Join(", ", row.Select(kv => Py.Repr(kv.Key) + ": " + Py.Repr(kv.Value))) + "}";

    public Task<Reply> VoiceTags(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 600);
        var spoken = Cinder.Core.Voice.Speakable(text);
        return Task.FromResult(Answer(new Row { ["spoken"] = spoken, ["typed"] = Cinder.Core.Voice.Plain(text), ["tags"] = TagRe.FindAll(spoken) }));
    }
}
