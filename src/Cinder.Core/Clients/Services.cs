using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public class ServiceError(string message, int status = 0) : PyError("ServiceError", message)
{
    public int Status { get; } = status;
}

public class Service : IModelService
{
    readonly IClock clock;

    public Service(string url, HttpClient? http = null, IClock? clock = null)
    {
        Url = Py.RStrip(url, "/");
        Session = http;
        this.clock = clock ?? SystemClock.Instance;
    }

    public virtual string Name => "service";
    public string Url { get; }
    public HttpClient? Session { get; private set; }

    public virtual async Task<(byte[] Data, string Kind)> Request(string method, string path, double wait = 300, JsonNode? json = null, byte[]? data = null, string? contentType = null, CancellationToken ct = default)
    {
        Session ??= Http.Session();
        var url = Url + path;
        try
        {
            return await clock.WaitFor(async c =>
            {
                using var req = new HttpRequestMessage(new HttpMethod(method), url);
                if (json != null) req.Content = Http.Json(json);
                else if (data != null)
                {
                    req.Content = new ByteArrayContent(data);
                    if (contentType != null) req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                }
                using var res = await Session.SendAsync(req, c);
                var body = await res.Content.ReadAsByteArrayAsync(c);
                if ((int)res.StatusCode >= 400) throw new ServiceError(Py.F("%s %s: %s", Name, (int)res.StatusCode, Py.Repr(body.Take(200).ToArray())), (int)res.StatusCode);
                var kind = Http.MediaType(res);
                return (body, kind.Length > 0 ? kind : "application/octet-stream");
            }, wait, ct);
        }
        catch (HttpRequestException err)
        {
            throw new ServiceError(Py.F("%s unreachable: %s", Name, Http.Unreachable(err, url)));
        }
    }

    public async Task<bool> Health(CancellationToken ct = default)
    {
        try
        {
            await Request("GET", "/health", ct: ct);
            return true;
        }
        catch (ServiceError)
        {
            return false;
        }
    }

    public virtual async Task Load(CancellationToken ct = default) => await Request("POST", "/load", ct: ct);

    public async Task Unload(CancellationToken ct = default) => await Request("POST", "/unload", ct: ct);

    public Task Close()
    {
        Session?.Dispose();
        return Task.CompletedTask;
    }
}

public class ImageClient(string url, HttpClient? http = null, IClock? clock = null) : Service(url, http, clock), IImageClient
{
    public override string Name => "image";
    public string Warm { get; set; } = "sfw";

    public override async Task Load(CancellationToken ct = default) => await Request("POST", "/load", json: new JsonObject { ["tier"] = Warm }, ct: ct);

    public async Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
    {
        var body = new JsonObject { ["prompt"] = prompt, ["width"] = width, ["height"] = height, ["self_portrait"] = selfPortrait };
        if (refs is { Count: > 0 })
        {
            body["refs"] = new JsonArray(refs.Take(4).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
            if (refScale != null) body["ref_scale"] = refScale.Value;
        }
        var (data, _) = await Request("POST", "/generate", json: body, ct: ct);
        return data;
    }

    public async Task<JsonNode?> Progress(CancellationToken ct = default)
    {
        byte[] data;
        try
        {
            (data, _) = await Request("GET", "/progress", wait: 3, ct: ct);
        }
        catch (ServiceError err) when (err.Status == 404)
        {
            return null;
        }
        return Py.JsonLoads(Py.DecodeUtf8Replace(data));
    }

    public async Task<JsonNode?> RefsStatus(CancellationToken ct = default)
    {
        var (data, _) = await Request("GET", "/refs/status", ct: ct);
        return Py.JsonLoads(Py.DecodeUtf8Replace(data));
    }
}

public class WhisperClient(string url, HttpClient? http = null, IClock? clock = null) : Service(url, http, clock), IWhisperClient
{
    public override string Name => "whisper";

    public async Task<string> Transcribe(byte[] wav, CancellationToken ct = default)
    {
        var (data, _) = await Request("POST", "/transcribe", data: wav, contentType: "audio/wav", ct: ct);
        return Py.Strip(Py.DecodeUtf8Replace(data));
    }
}

public class TtsClient(string url, HttpClient? http = null, IClock? clock = null) : Service(url, http, clock), ITtsClient
{
    public override string Name => "tts";
    public Func<JsonObject?>? Tuning { get; set; }

    public async Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default)
    {
        var body = new JsonObject { ["text"] = text };
        tune ??= Tuning?.Invoke();
        foreach (var key in new[] { "pitch", "tempo", "length" })
            if (tune is { Count: > 0 } && tune[key] != null) body[key] = Py.Float(PyJson.ToPlain(tune[key]));
        var (data, _) = await Request("POST", "/speak", json: body, ct: ct);
        return data;
    }
}
