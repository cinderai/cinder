using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class ApiWhisperClient : IWhisperClient
{
    public static readonly HashSet<string> Junk =
    [
        "", "you", "thank you", "thanks", "thanks for watching", "thank you for watching", "thank you so much for watching",
        "bye", "okay", "so", "beep", "music", "bzzz", "subtitles by the amaraorg community", "please subscribe", "cinder", "hotwords cinder",
    ];

    static readonly PyRegex notLetters = Py.Re(@"[^a-z ]");

    readonly ApiCall api;

    public ApiWhisperClient(ApiSettings settings, Platform platform, HttpClient? http = null)
    {
        Settings = settings;
        api = new ApiCall("whisper", settings, platform, http);
        Language = settings.Get("WHISPER_LANGUAGE", "en");
        Prompt = settings.Get("WHISPER_HOTWORDS", Identity.Names(settings.Env));
        Timeout = settings.Number("WHISPER_TIMEOUT", 30, 3, 300);
        Format = settings.Get("WHISPER_FORMAT", Py.Lower(settings.Model).Contains("whisper") ? "verbose_json" : "json");
    }

    public string Name => "whisper";
    public bool Remote => true;
    public ApiSettings Settings { get; }
    public ApiCall Api => api;
    public string Language { get; set; }
    public string Prompt { get; set; }
    public double Timeout { get; set; }
    public string Format { get; set; }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(api.Healthy);

    public Task Close()
    {
        api.Close();
        return Task.CompletedTask;
    }

    public static bool Solid(JsonNode? segment)
    {
        double Num(string key, double fallback) => segment?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;
        return !(Num("no_speech_prob", 0) > 0.6 && Num("avg_logprob", 0) < -0.7);
    }

    public static string Tidy(string text)
    {
        var low = Py.Strip(notLetters.Sub("", Py.Lower(text)));
        return Junk.Contains(low) ? "" : text;
    }

    public static string Read(JsonNode? reply)
    {
        if (reply is not JsonObject o) return "";
        if (o["segments"] is JsonArray { Count: > 0 } segments)
            return Py.Strip(string.Join(" ", segments.Where(Solid).Select(s => Py.Strip(PyJson.ToPlain(s?["text"]) as string ?? "")).Where(t => t.Length > 0)));
        return Py.Strip(PyJson.ToPlain(o["text"]) as string ?? "");
    }

    public async Task<string> Transcribe(byte[] wav, CancellationToken ct = default)
    {
        if (wav.Length < 44) throw new ServiceError("whisper 400: no audio", 400);
        if (wav.Length == 44) return "";
        var reply = await api.Json(() =>
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(wav);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "audio.wav");
            form.Add(new StringContent(Settings.Model), "model");
            if (Language.Length > 0) form.Add(new StringContent(Language), "language");
            if (Prompt.Length > 0) form.Add(new StringContent(Prompt), "prompt");
            form.Add(new StringContent("0"), "temperature");
            form.Add(new StringContent(Format), "response_format");
            return new HttpRequestMessage(HttpMethod.Post, api.Url("/audio/transcriptions")) { Content = form };
        }, Timeout, ct);
        return Py.Strip(Tidy(Read(reply)));
    }
}
