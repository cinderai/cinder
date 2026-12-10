using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class ImageSafety
{
    public const string Look = "1girl, cat girl, ash gray hair, black cat ears, black cat tail";
    public const string Negative = "lowres, bad anatomy, bad hands, extra fingers, worst quality, low quality, "
        + "jpeg artifacts, watermark, text, nsfw, nude, child, loli, "
        + "signature, speech bubble, scribble, multiple views, extra limbs, deformed";

    static readonly PyRegex loli = Py.Re(@"\b(loli|lolicon|shota|shotacon)\b", PyReFlags.I);
    static readonly PyRegex minor = Py.Re(
        @"\b(child|children|kid|kids|minor|minors|underage|under-age|toddler|infant|baby|"
        + @"loli|lolicon|shota|shotacon|preteen|pre-teen|schoolgirl|schoolboy|"
        + @"(?:[1-9]|1[0-7])[ -]?(?:yo|y/o|years? old|year-old))\b", PyReFlags.I);
    static readonly PyRegex sexual = Py.Re(
        @"\b(nsfw|nude|nudes|naked|topless|nipples?|genitals?|pussy|penis|sex|sexual|sexy|"
        + @"erotic|porn|porno|hentai|explicit|lewd|fellatio|cum|masturbat\w*|bondage|undressed)\b", PyReFlags.I);

    public static readonly HashSet<string> Camera = new(StringComparer.Ordinal)
    {
        "photo", "photos", "photograph", "photographs", "photography", "photorealistic", "realistic", "irl",
    };

    public static string? Blocked(string prompt, bool negative = false)
    {
        if (loli.Search(prompt) != null) return "no";
        if (sexual.Search(prompt) != null && (!negative || minor.Search(prompt) != null)) return "no";
        return null;
    }

    public static string? Real(string prompt)
    {
        if (SafetyTerms.Mention.Search(prompt) != null) return "mention";
        foreach (var v in SafetyTerms.Variants(prompt))
            foreach (var hit in SafetyTerms.RealRe.FindIter(v))
            {
                var word = Py.Strip(SafetyTerms.Base(hit.Value));
                if (!Camera.Contains(word) && !Camera.Contains(word.Replace(" ", ""))) return hit.Value;
            }
        return null;
    }

    public static string? Why(string prompt)
    {
        if (Blocked(prompt) != null) return "sexual";
        if (Tools.Spicy.Search(prompt) != null) return "sexual";
        if (SafetyTerms.Minor(prompt) is { Length: > 0 }) return "minor";
        if (Real(prompt) != null) return "real person";
        return null;
    }
}

public sealed class ApiImageClient : IImageClient
{
    const int MaxBytes = 25 * 1024 * 1024;

    readonly ApiCall api;
    readonly Platform platform;
    readonly List<double> made = [];
    bool warnedRefs;

    public ApiImageClient(ApiSettings settings, Platform platform, HttpClient? http = null)
    {
        Settings = settings;
        this.platform = platform;
        api = new ApiCall("image", settings, platform, http);
        api.Tries = Math.Min(api.Tries, 2);
        PerHour = (int)settings.Number("IMAGE_MAX_PER_HOUR", 20, 0, 1000);
        Timeout = settings.Number("IMAGE_TIMEOUT", 180, 10, 900);
        Size = settings.Get("IMAGE_SIZE");
        Quality = settings.Get("IMAGE_QUALITY");
        Steps = (int)settings.Number("IMAGE_STEPS", 0, 0, 100);
        SendNegative = settings.Get("IMAGE_NEGATIVE", settings.Provider == "together" ? "1" : "0") == "1";
        LookFile = settings.Get("LOOK_FILE", Path.Join(Config.Root, "look.txt"));
    }

    public string Name => "image";
    public bool Remote => true;
    public bool Polls => false;
    public string Warm { get; set; } = "sfw";
    public ApiSettings Settings { get; }
    public ApiCall Api => api;
    public int PerHour { get; set; }
    public double Timeout { get; set; }
    public string Size { get; set; }
    public string Quality { get; set; }
    public int Steps { get; set; }
    public bool SendNegative { get; set; }
    public string LookFile { get; set; }
    public HttpClient? Downloads { get; set; }
    public JsonObject? LastBody { get; private set; }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(api.Healthy);

    public Task<JsonNode?> Progress(CancellationToken ct = default) => Task.FromResult<JsonNode?>(null);

    public Task<JsonNode?> RefsStatus(CancellationToken ct = default) =>
        Task.FromResult<JsonNode?>(new JsonObject { ["adapter_downloaded"] = false, ["loaded"] = false, ["remote"] = true });

    public Task Close()
    {
        api.Close();
        Downloads?.Dispose();
        return Task.CompletedTask;
    }

    public string ReadLook()
    {
        try
        {
            if (platform.Files.Exists(LookFile)) return Py.Strip(platform.Files.ReadText(LookFile));
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
        }
        return ImageSafety.Look;
    }

    public static (int Width, int Height) Fit(int width, int height, int step = 16)
    {
        width = Math.Clamp(width, 512, 1536);
        height = Math.Clamp(height, 512, 1536);
        const int most = 1024 * 1216;
        if (width * height > most)
        {
            var shrink = Math.Sqrt((double)most / (width * height));
            width = (int)(width * shrink);
            height = (int)(height * shrink);
        }
        return (width / step * step, height / step * step);
    }

    public string SizeFor(int width, int height)
    {
        if (Size.Length > 0) return Size;
        var model = Py.Lower(Settings.Model);
        var tall = height > width * 1.15;
        var wide = width > height * 1.15;
        if (model.StartsWith("dall-e-2", StringComparison.Ordinal)) return "1024x1024";
        if (model.StartsWith("dall-e-3", StringComparison.Ordinal)) return tall ? "1024x1792" : wide ? "1792x1024" : "1024x1024";
        return tall ? "1024x1536" : wide ? "1536x1024" : "1024x1024";
    }

    void Spend()
    {
        var now = platform.Clock.Monotonic();
        made.RemoveAll(t => now - t >= 3600);
        if (PerHour <= 0 || made.Count >= PerHour) throw new ServiceError(Py.F("image 429: hosted picture limit reached (%d an hour, IMAGE_MAX_PER_HOUR)", PerHour), 429);
        made.Add(now);
    }

    public JsonObject Body(string prompt, int width, int height)
    {
        var body = new JsonObject { ["model"] = Settings.Model, ["prompt"] = prompt, ["n"] = 1 };
        var model = Py.Lower(Settings.Model);
        if (Settings.Provider == "together")
        {
            var (w, h) = Fit(width, height);
            body["width"] = w;
            body["height"] = h;
            body["response_format"] = "b64_json";
            body["output_format"] = "png";
            if (Steps > 0) body["steps"] = Steps;
        }
        else
        {
            body["size"] = SizeFor(width, height);
            if (!model.StartsWith("gpt-image", StringComparison.Ordinal)) body["response_format"] = "b64_json";
            if (Quality.Length > 0) body["quality"] = Quality;
        }
        if (SendNegative) body["negative_prompt"] = ImageSafety.Negative;
        return body;
    }

    public async Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
    {
        var text = Py.Strip(prompt ?? "");
        if (tier != "sfw") throw new ServiceError("image 400: unknown tier", 400);
        if (text.Length == 0) throw new ServiceError("image 400: empty prompt", 400);
        var full = selfPortrait ? ReadLook() + ", " + text : text;
        if ((ImageSafety.Why(text) ?? ImageSafety.Why(full)) is { } why)
        {
            platform.Out.Print(Py.F("image: refused a hosted picture prompt (%s)", why));
            throw new ServiceError("image 400: refused", 400);
        }
        if (refs is { Count: > 0 } && !warnedRefs)
        {
            warnedRefs = true;
            platform.Out.Print("image: reference pictures only work with the local image server, drawing without them");
        }
        Spend();
        var body = Body(full, width, height);
        LastBody = body;
        var reply = await api.Json(() => new HttpRequestMessage(HttpMethod.Post, api.Url("/images/generations")) { Content = Http.Json(body) }, Timeout, ct);
        var first = reply?["data"] is JsonArray { Count: > 0 } data ? data[0] as JsonObject : null;
        if (first?["b64_json"] is JsonValue b && b.TryGetValue<string>(out var b64) && b64.Length > 0)
        {
            try
            {
                return Convert.FromBase64String(b64);
            }
            catch (FormatException)
            {
                throw new ServiceError("image sent a broken picture");
            }
        }
        if (first?["url"] is JsonValue u && u.TryGetValue<string>(out var url) && url.StartsWith("https://", StringComparison.Ordinal)) return await Download(url, ct);
        throw new ServiceError("image sent no picture");
    }

    async Task<byte[]> Download(string url, CancellationToken ct)
    {
        Downloads ??= Http.Session();
        return await platform.Clock.WaitFor(async c =>
        {
            using var res = await Downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, c);
            if (!res.IsSuccessStatusCode) throw new ServiceError(Py.F("image download %s", (int)res.StatusCode), (int)res.StatusCode);
            if (res.Content.Headers.ContentLength > MaxBytes) throw new ServiceError("image download too big");
            var data = await res.Content.ReadAsByteArrayAsync(c);
            if (data.Length > MaxBytes) throw new ServiceError("image download too big");
            return data;
        }, 60, ct);
    }
}
