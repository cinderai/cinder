using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public abstract class ApiTtsClient : ITtsClient
{
    public const int MaxChars = 600;
    public const string Finish = "acompressor=threshold=0.12:ratio=3:attack=5:release=60,loudnorm=I=-16:TP=-1.5:LRA=11";

    public static readonly IReadOnlyDictionary<string, string[]> Sounds = new Dictionary<string, string[]>
    {
        ["laugh"] = ["hahaha", "haha", "ahaha", "hahah"],
        ["giggle"] = ["hehe", "hehehe", "hihi"],
        ["sigh"] = ["haah", "hhaa"],
        ["gasp"] = ["oh!", "ah!"],
        ["hmm"] = ["hmm", "hmmm", "mm"],
        ["aww"] = ["aww", "awww"],
    };

    static readonly PyRegex link = Py.Re(@"https?://\S+");
    static readonly PyRegex marks = Py.Re(@"[*_`#~>|]");
    static readonly PyRegex spaces = Py.Re(@"\s+");
    static readonly PyRegex tag = Py.Re(@"\[(laugh|giggle|sigh|gasp|hmm|aww)\]", PyReFlags.I);

    protected readonly ApiCall api;
    protected readonly Platform platform;
    bool warned;

    protected ApiTtsClient(ApiSettings settings, Platform platform, HttpClient? http = null)
    {
        Settings = settings;
        this.platform = platform;
        api = new ApiCall("tts", settings, platform, http);
        Voice = MediaProviders.Voice(settings);
        Pitch = settings.Number("TTS_PITCH", 1.1, 0.5, 2.0);
        Tempo = settings.Number("TTS_TEMPO", 1.04, 0.5, 2.0);
        Speed = settings.Number("TTS_SPEED", 1.0, 0.25, 4.0);
        Shaped = settings.Get("TTS_CHAIN", "1") != "0";
        Timeout = settings.Number("TTS_TIMEOUT", 45, 3, 300);
    }

    public string Name => "tts";
    public bool Remote => true;
    public ApiSettings Settings { get; }
    public ApiCall Api => api;
    public Func<JsonObject?>? Tuning { get; set; }
    public string Voice { get; set; }
    public double Pitch { get; set; }
    public double Tempo { get; set; }
    public double Speed { get; set; }
    public bool Shaped { get; set; }
    public double Timeout { get; set; }
    public string Ffmpeg { get; set; } = "ffmpeg";

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(api.Healthy);

    public Task Close()
    {
        api.Close();
        return Task.CompletedTask;
    }

    public static string Clean(string? text)
    {
        var t = link.Sub("a link", text ?? "");
        t = marks.Sub("", t);
        var sb = new StringBuilder();
        foreach (var r in t.EnumerateRunes())
            if (r.Value < 0x10000 && !(r.Value >= 0x2600 && r.Value <= 0x27bf)) sb.Append(r.ToString());
        return Py.Head(Py.Strip(spaces.Sub(" ", sb.ToString())), MaxChars);
    }

    public static string Voiced(string text, IRandom rng) => Py.Strip(spaces.Sub(" ", tag.Sub(m => " " + rng.Choice(Sounds[Py.Lower(m.Group(1)!)]) + " ", text)));

    protected abstract Task<byte[]> Fetch(string text, double speed, CancellationToken ct);

    static double? Tune(JsonObject? tune, string key)
    {
        if (tune is not { Count: > 0 } || tune[key] == null) return null;
        try
        {
            return Math.Clamp(Py.Float(PyJson.ToPlain(tune[key])), 0.5, 2.0);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            throw new ServiceError("tts 400: bad " + key, 400);
        }
    }

    public async Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default)
    {
        var said = Voiced(Clean(text), platform.Random);
        if (said.Length == 0) throw new ServiceError("tts 400: no text", 400);
        tune ??= Tuning?.Invoke();
        var pitch = (Tune(tune, "pitch") ?? Pitch) * platform.Random.Uniform(0.97, 1.03);
        var tempo = (Tune(tune, "tempo") ?? Tempo) * platform.Random.Uniform(0.97, 1.03);
        var speed = Tune(tune, "length") is { } length ? Math.Clamp(1 / length, 0.25, 4.0) : Speed;
        var wav = await Fetch(said, speed, ct);
        return Shaped ? await Shape(wav, pitch, tempo, ct) : wav;
    }

    public static int RateOf(byte[] wav, int fallback = 24000) =>
        wav.Length >= 44 && wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) ? (int)BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24)) : fallback;

    public static string Chain(double pitch, double tempo) =>
        Py.F("highpass=f=90,rubberband=pitch=%.3f:tempo=%.3f,treble=g=3:f=3500,", pitch, tempo) + Finish;

    public static string PlainChain(double pitch, double tempo, int rate) =>
        Py.F("highpass=f=90,asetrate=%d,aresample=%d,atempo=%.3f,treble=g=3:f=3500,", (int)Math.Round(rate * pitch), rate, Math.Clamp(tempo / pitch, 0.5, 2.0)) + Finish;

    public async Task<byte[]> Shape(byte[] wav, double pitch, double tempo, CancellationToken ct = default)
    {
        var path = Path.Join(Path.GetTempPath(), "cinder-tts-" + Guid.NewGuid().ToString("N")[..12] + ".audio");
        try
        {
            platform.Files.WriteBytes(path, wav);
            foreach (var chain in new[] { Chain(pitch, tempo), PlainChain(pitch, tempo, RateOf(wav)) })
            {
                try
                {
                    var done = await platform.Processes.Run([Ffmpeg, "-hide_banner", "-loglevel", "error", "-i", path, "-af", chain, "-ac", "1", "-ar", "48000", "-f", "s16le", "pipe:1"], 60, ct: ct);
                    if (done.Code == 0 && done.Stdout.Length > 0) return Audio.Wav(done.Stdout, 1, 2, 48000);
                    if (!warned) platform.Out.Print(Py.F("tts: voice chain failed (%s), trying a simpler one", Py.Head(Py.Strip(Py.DecodeUtf8Replace(done.Stderr)), 160)));
                }
                catch (Exception err) when (!Errs.Cancel(err))
                {
                    if (!warned) platform.Out.Print("tts: voice chain failed: " + Errs.Repr(err));
                }
            }
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            if (!warned) platform.Out.Print("tts: couldn't write the audio for the voice chain: " + Errs.Repr(err));
        }
        finally
        {
            try
            {
                platform.Files.Delete(path);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
            }
        }
        if (!warned) platform.Out.Print("tts: no voice chain, playing the api audio as it came");
        warned = true;
        return wav;
    }

    protected byte[] AsWav(byte[] body, string format, int rate)
    {
        if (body.Length >= 4 && body.AsSpan(0, 4).SequenceEqual("RIFF"u8)) return body;
        return format == "pcm" || format.StartsWith("pcm_", StringComparison.Ordinal) ? Audio.Wav(body.Length % 2 == 0 ? body : body[..^1], 1, 2, rate) : body;
    }
}

public sealed class OpenAiTtsClient : ApiTtsClient
{
    public OpenAiTtsClient(ApiSettings settings, Platform platform, HttpClient? http = null) : base(settings, platform, http)
    {
        Format = settings.Get("TTS_FORMAT", settings.Provider == "openai" ? "pcm" : "wav");
        Rate = (int)settings.Number("TTS_RATE", 24000, 8000, 48000);
        Instructions = settings.Get("TTS_INSTRUCTIONS");
    }

    public string Format { get; set; }
    public int Rate { get; set; }
    public string Instructions { get; set; }

    protected override async Task<byte[]> Fetch(string text, double speed, CancellationToken ct)
    {
        if (Voice.Length == 0) throw new ServiceError("tts: set TTS_VOICE for " + Settings.Provider, 400);
        var body = new JsonObject { ["model"] = Settings.Model, ["voice"] = Voice, ["input"] = text, ["response_format"] = Format };
        if (Math.Abs(speed - 1) > 0.001) body["speed"] = Math.Round(speed, 3);
        if (Instructions.Length > 0) body["instructions"] = Instructions;
        var (data, _) = await api.Send(() => new HttpRequestMessage(HttpMethod.Post, api.Url("/audio/speech")) { Content = Http.Json(body) }, Timeout, ct);
        return AsWav(data, Format, Rate);
    }
}

public sealed class ElevenLabsTtsClient : ApiTtsClient
{
    public ElevenLabsTtsClient(ApiSettings settings, Platform platform, HttpClient? http = null) : base(settings, platform, http)
    {
        Rate = (int)settings.Number("TTS_RATE", 24000, 8000, 48000);
    }

    public int Rate { get; set; }

    protected override async Task<byte[]> Fetch(string text, double speed, CancellationToken ct)
    {
        if (Voice.Length == 0) throw new ServiceError("tts: set TTS_VOICE to an ElevenLabs voice id", 400);
        var body = new JsonObject { ["text"] = text };
        if (Settings.Model.Length > 0) body["model_id"] = Settings.Model;
        if (Math.Abs(speed - 1) > 0.001) body["voice_settings"] = new JsonObject { ["speed"] = Math.Round(Math.Clamp(speed, 0.7, 1.2), 3) };
        var url = api.Url("/text-to-speech/" + Uri.EscapeDataString(Voice) + "?output_format=pcm_" + Rate);
        var (data, _) = await api.Send(() => new HttpRequestMessage(HttpMethod.Post, url) { Content = Http.Json(body) }, Timeout, ct);
        return AsWav(data, "pcm", Rate);
    }
}
