using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record ApiSettings(string Part, string Provider, string BaseUrl, string ApiKey, string Model, IReadOnlyDictionary<string, string> Env)
{
    public bool Remote => Provider.Length > 0 && Provider != "local";

    public string Get(string key, string fallback = "") => Env.TryGetValue(key, out var v) && v.Trim().Length > 0 ? v.Trim() : fallback;

    public double Number(string key, double fallback, double low = double.MinValue, double high = double.MaxValue) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? Math.Clamp(v, low, high) : fallback;

    public override string ToString() => Remote ? Py.F("%s via %s (%s, model %s)", Part, Provider, BaseUrl, Model.Length > 0 ? Model : "default") : Part + " via the local service";
}

public static class MediaProviders
{
    public static readonly string[] Speech = ["openai", "groq", "together", "custom"];
    public static readonly string[] Voices = ["openai", "groq", "together", "custom", "elevenlabs"];
    public static readonly string[] Pictures = ["openai", "together", "custom"];

    public static readonly IReadOnlyDictionary<string, string> Bases = new Dictionary<string, string>
    {
        ["openai"] = "https://api.openai.com/v1",
        ["groq"] = "https://api.groq.com/openai/v1",
        ["together"] = "https://api.together.xyz/v1",
        ["elevenlabs"] = "https://api.elevenlabs.io/v1",
    };

    static readonly Dictionary<string, string> models = new()
    {
        ["WHISPER openai"] = "gpt-4o-mini-transcribe",
        ["WHISPER groq"] = "whisper-large-v3-turbo",
        ["WHISPER together"] = "openai/whisper-large-v3",
        ["TTS openai"] = "gpt-4o-mini-tts",
        ["TTS elevenlabs"] = "eleven_flash_v2_5",
        ["IMAGE openai"] = "gpt-image-1",
        ["IMAGE together"] = "black-forest-labs/FLUX.1-schnell",
    };

    static readonly PyRegex piperName = Py.Re(@"^[a-z]{2,3}_[A-Z]{2}-");

    public static IReadOnlyDictionary<string, string> Env(Platform platform)
    {
        if (Settings.Current != null) return platform.Env.Values;
        var env = Config.ReadEnvFile(Path.Join(Config.Root, "cinder.env"));
        foreach (var kv in platform.Env.Values) env[kv.Key] = kv.Value;
        return env;
    }

    public static ApiSettings Read(string part, IReadOnlyDictionary<string, string> env)
    {
        string Get(string key) => env.TryGetValue(key, out var v) ? Py.Strip(v) : "";
        var provider = Py.Lower(Get(part + "_PROVIDER"));
        if (provider.Length == 0 || provider == "local") return new ApiSettings(part, "local", "", "", "", env);
        var known = part switch { "WHISPER" => Speech, "TTS" => Voices, _ => Pictures };
        if (!known.Contains(provider)) throw new ValueError(Py.F("%s_PROVIDER=%s is not supported, use local or one of %s", part, provider, string.Join(", ", known)));
        var url = Get(part + "_BASE_URL");
        if (url.Length == 0) url = Bases.GetValueOrDefault(provider, "");
        if (url.Length == 0) throw new ValueError(Py.F("%s_PROVIDER=%s needs %s_BASE_URL", part, provider, part));
        var model = Get(part + "_MODEL");
        if (model.Length == 0) model = models.GetValueOrDefault(part + " " + provider, "");
        if (model.Length == 0 && provider != "elevenlabs") throw new ValueError(Py.F("%s_PROVIDER=%s needs %s_MODEL", part, provider, part));
        return new ApiSettings(part, provider, Py.RStrip(url, "/"), Get(part + "_API_KEY"), model, env);
    }

    public static string Voice(ApiSettings s)
    {
        var voice = s.Get("TTS_VOICE");
        if (voice.Length > 0 && piperName.Search(voice) == null) return voice;
        return s.Provider switch { "openai" => "nova", "elevenlabs" => "", _ => "" };
    }

    public static IWhisperClient Whisper(IReadOnlyDictionary<string, string> env, string localUrl, Platform platform, HttpClient? http = null)
    {
        var s = Read("WHISPER", env);
        return s.Remote ? new ApiWhisperClient(s, platform, http) : new WhisperClient(localUrl, http, platform.Clock);
    }

    public static ITtsClient Tts(IReadOnlyDictionary<string, string> env, string localUrl, Platform platform, HttpClient? http = null)
    {
        var s = Read("TTS", env);
        if (!s.Remote) return new TtsClient(localUrl, http, platform.Clock);
        return s.Provider == "elevenlabs" ? new ElevenLabsTtsClient(s, platform, http) : new OpenAiTtsClient(s, platform, http);
    }

    public static IImageClient Image(IReadOnlyDictionary<string, string> env, string localUrl, Platform platform, HttpClient? http = null)
    {
        var s = Read("IMAGE", env);
        return s.Remote ? new ApiImageClient(s, platform, http) : new ImageClient(localUrl, http, platform.Clock);
    }

    public static string[] Keys(IReadOnlyDictionary<string, string> env) =>
        new[] { "WHISPER_API_KEY", "TTS_API_KEY", "IMAGE_API_KEY" }.Select(k => env.TryGetValue(k, out var v) ? Py.Strip(v) : "").Where(v => v.Length > 0).ToArray();
}

public sealed class ApiCall
{
    static readonly PyRegex keyish = Py.Re(@"\b(?:sk|gsk|xi|tgp)[-_][A-Za-z0-9_\-*.]{4,}");
    static readonly PyRegex bearer = Py.Re(@"(?i)bearer\s+\S+");

    readonly ApiSettings settings;
    readonly Platform platform;

    public ApiCall(string name, ApiSettings settings, Platform platform, HttpClient? http = null)
    {
        Name = name;
        this.settings = settings;
        this.platform = platform;
        Session = http;
        Tries = (int)settings.Number("API_RETRIES", 3, 1, 6);
    }

    public string Name { get; }
    public HttpClient? Session { get; private set; }
    public int Tries { get; set; }
    public double MaxWait { get; set; } = 20;
    public bool? LastOk { get; private set; }
    public string Url(string path) => settings.BaseUrl + path;

    public bool Healthy => settings.ApiKey.Length > 0 || settings.Provider == "custom" ? LastOk != false : false;

    public string Redact(string text)
    {
        if (settings.ApiKey.Length >= 4) text = text.Replace(settings.ApiKey, "[key]");
        text = bearer.Sub("Bearer [key]", text);
        return keyish.Sub("[key]", text);
    }

    void Sign(HttpRequestMessage req)
    {
        if (settings.ApiKey.Length == 0) return;
        if (settings.Provider == "elevenlabs") req.Headers.TryAddWithoutValidation("xi-api-key", settings.ApiKey);
        else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
    }

    double Backoff(HttpResponseMessage? res, int attempt)
    {
        var wait = Math.Pow(2, attempt - 1);
        if (res?.Headers.RetryAfter is { } after)
        {
            if (after.Delta is { } d) wait = d.TotalSeconds;
            else if (after.Date is { } at) wait = (at - DateTimeOffset.UtcNow).TotalSeconds;
        }
        return Math.Clamp(wait, 0.5, MaxWait);
    }

    public async Task<(byte[] Body, string Kind)> Send(Func<HttpRequestMessage> make, double timeout, CancellationToken ct = default)
    {
        if (settings.ApiKey.Length == 0 && settings.Provider != "custom") throw new ServiceError(Py.F("%s: no %s_API_KEY set for %s", Name, settings.Part, settings.Provider), 401);
        Session ??= Http.Session();
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage? res = null;
            try
            {
                var (status, body, kind, got) = await platform.Clock.WaitFor(async c =>
                {
                    using var req = make();
                    Sign(req);
                    var r = await Session.SendAsync(req, c);
                    var data = await r.Content.ReadAsByteArrayAsync(c);
                    return ((int)r.StatusCode, data, Http.MediaType(r), r);
                }, timeout, ct);
                res = got;
                if (status < 400)
                {
                    LastOk = true;
                    return (body, kind.Length > 0 ? kind : "application/octet-stream");
                }
                var why = Redact(Py.F("%s %s: %s", Name, status, Py.Head(Py.DecodeUtf8Replace(body), 300)));
                if ((status == 429 || status >= 500) && attempt < Tries)
                {
                    platform.Out.Print(Py.F("%s: %s, retrying", Name, why));
                    await platform.Clock.Sleep(Backoff(res, attempt), ct);
                    continue;
                }
                if (status is 401 or 403) LastOk = false;
                throw new ServiceError(why, status);
            }
            catch (HttpRequestException err)
            {
                var why = Redact(Py.F("%s unreachable: %s", Name, Http.Unreachable(err, settings.BaseUrl)));
                if (attempt >= Tries) throw new ServiceError(why);
                platform.Out.Print(Py.F("%s, retrying", why));
                await platform.Clock.Sleep(Backoff(null, attempt), ct);
            }
            catch (PyTimeoutError)
            {
                throw new ServiceError(Py.F("%s timed out after %s s", Name, (int)timeout));
            }
            finally
            {
                res?.Dispose();
            }
        }
    }

    public async Task<JsonNode?> Json(Func<HttpRequestMessage> make, double timeout, CancellationToken ct = default)
    {
        var (body, _) = await Send(make, timeout, ct);
        try
        {
            return Py.JsonLoads(Py.DecodeUtf8Replace(body));
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            throw new ServiceError(Py.F("%s sent something that isn't json: %s", Name, Redact(Py.Head(Py.DecodeUtf8Replace(body), 120))));
        }
    }

    public void Close() => Session?.Dispose();
}
