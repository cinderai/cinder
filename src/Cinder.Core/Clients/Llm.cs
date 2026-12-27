using System.Text.Json.Nodes;

namespace Cinder.Core;

public class LlmError(string message) : PyError("LLMError", message);

public sealed partial class OllamaClient : IOllama
{
    public static double Timeout { get; set; } = EnvFloat("LLM_TIMEOUT", 90);

    internal static double EnvFloat(string key, double fallback)
    {
        var raw = Environment.GetEnvironmentVariable(key);
        return string.IsNullOrEmpty(raw) ? fallback : Py.ParseFloat(raw);
    }

    readonly IClock clock;

    public OllamaClient(string url, string model, HttpClient? http = null, string keepAlive = "30m", int numCtx = 8192, IClock? clock = null)
    {
        Url = Py.RStrip(url, "/");
        Model = model;
        KeepAlive = keepAlive;
        NumCtx = numCtx;
        Session = http;
        this.clock = clock ?? SystemClock.Instance;
    }

    public string Name => "llm";
    public string Url { get; }
    public string Model { get; private set; } = "";
    public void UseModel(string name)
    {
        if (!string.IsNullOrEmpty(name)) Model = name;
    }
    public string KeepAlive { get; }
    public int NumCtx { get; }
    public double Temperature { get; init; } = 0.9;
    public double TopP { get; init; } = 0.9;
    public double RepeatPenalty { get; init; } = 1.15;
    public HttpClient? Session { get; private set; }
    public JsonObject? LastStats { get; private set; }
    public string? Held { get; set; }

    public async Task<JsonNode?> Post(string path, JsonObject payload, double? timeout = null, CancellationToken ct = default)
    {
        Session ??= Http.Session();
        var limit = timeout is { } t && t != 0 ? t : Timeout;
        var url = Url + path;
        try
        {
            return await clock.WaitFor(async c =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = Http.Json(payload) };
                using var res = await Session.SendAsync(req, c);
                var body = await Http.ReadJson(res, url, c);
                if ((int)res.StatusCode >= 400) throw new LlmError(Py.F("ollama %s: %s", (int)res.StatusCode, PyJson.ToPlain(body)));
                return body;
            }, limit, ct);
        }
        catch (HttpRequestException err)
        {
            throw new LlmError(Py.F("ollama unreachable: %s", Http.Unreachable(err, url)));
        }
        catch (PyTimeoutError)
        {
            throw new LlmError(Py.F("ollama took longer than %ds", limit));
        }
    }

    public async Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
    {
        if (Held != null) throw new RuntimeError(Held);
        var options = new JsonObject { ["num_ctx"] = NumCtx, ["temperature"] = Temperature, ["top_p"] = TopP, ["repeat_penalty"] = RepeatPenalty };
        var payload = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.DeepClone()).ToArray()),
            ["stream"] = false,
            ["keep_alive"] = PyJson.FromPlain(KeepAlive),
            ["options"] = options,
        };
        if (tools is { Count: > 0 }) payload["tools"] = tools.DeepClone();
        payload["think"] = think ?? false;
        if (temperature != null) options["temperature"] = temperature.Value;
        if (maxTokens is { } n && n != 0) options["num_predict"] = n;
        var body = await Post("/api/chat", payload, ct: ct);
        Note(body);
        if (body is not JsonObject obj) throw new PyError("AttributeError", Py.F("'%s' object has no attribute 'get'", Py.TypeName(PyJson.ToPlain(body))));
        if (obj["message"] is not JsonObject message || (message.Count == 0)) throw new LlmError("ollama sent no message");
        return message;
    }

    public void Note(JsonNode? body)
    {
        if (body is not JsonObject b) return;
        try
        {
            var count = Py.Int(Or(b["eval_count"], 0L));
            var took = Py.Int(Or(b["eval_duration"], 0L)) / 1e9;
            var model = Py.Truthy(PyJson.ToPlain(b["model"])) ? b["model"]!.DeepClone() : JsonValue.Create(Model);
            var prompt = Py.Int(Or(b["prompt_eval_count"], 0L));
            var seconds = Py.Round(Py.Int(Or(b["total_duration"], 0L)) / 1e9, 2);
            LastStats = new JsonObject
            {
                ["model"] = model,
                ["tokens"] = count,
                ["prompt_tokens"] = prompt,
                ["seconds"] = seconds,
                ["per_second"] = took > 0 ? Py.Round(count / took, 1) : null,
            };
        }
        catch (Exception err) when (err is TypeError or ValueError or OverflowError)
        {
        }
    }

    static object? Or(JsonNode? node, object fallback)
    {
        var v = PyJson.ToPlain(node);
        return Py.Truthy(v) ? v : fallback;
    }

    public Task<JsonNode?> Running(CancellationToken ct = default) => Get("/api/ps", ct: ct);

    public async Task<JsonNode?> Get(string path, double timeout = 5, CancellationToken ct = default)
    {
        Session ??= Http.Session();
        var url = Url + path;
        try
        {
            return await clock.WaitFor(async c =>
            {
                using var res = await Session.GetAsync(url, c);
                return await Http.ReadJson(res, url, c);
            }, timeout, ct);
        }
        catch (HttpRequestException err)
        {
            throw new LlmError(Py.F("ollama unreachable: %s", Http.Unreachable(err, url)));
        }
    }

    public async Task Load(CancellationToken ct = default) =>
        await Post("/api/chat", new JsonObject { ["model"] = Model, ["messages"] = new JsonArray(), ["keep_alive"] = PyJson.FromPlain(KeepAlive), ["stream"] = false, ["options"] = new JsonObject { ["num_ctx"] = NumCtx } }, ct: ct);

    public async Task Unload(CancellationToken ct = default) =>
        await Post("/api/chat", new JsonObject { ["model"] = Model, ["messages"] = new JsonArray(), ["keep_alive"] = 0, ["stream"] = false }, ct: ct);

    public async Task<bool> Health(CancellationToken ct = default)
    {
        Session ??= Http.Session();
        var url = Url + "/api/tags";
        try
        {
            return await clock.WaitFor(async c =>
            {
                using var res = await Session.GetAsync(url, c);
                return (int)res.StatusCode < 400;
            }, 3, ct);
        }
        catch (HttpRequestException err)
        {
            throw new LlmError(Py.F("ollama unreachable: %s", Http.Unreachable(err, url)));
        }
    }

    public Task Close()
    {
        Session?.Dispose();
        return Task.CompletedTask;
    }
}

public sealed partial class DeepSeekClient : IDeepSeek
{
    readonly IClock clock;

    public DeepSeekClient(string apiKey, string baseUrl = "https://api.deepseek.com", string model = "deepseek-chat", HttpClient? http = null, IClock? clock = null)
    {
        ApiKey = apiKey;
        BaseUrl = Py.RStrip(baseUrl, "/");
        Model = model;
        Session = http;
        this.clock = clock ?? SystemClock.Instance;
    }

    public string ApiKey { get; }
    public string BaseUrl { get; }
    public string Model { get; }
    public HttpClient? Session { get; private set; }

    public async Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ApiKey)) throw new LlmError("no deepseek key set");
        Session ??= Http.Session();
        var payload = new JsonObject { ["model"] = Model, ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.DeepClone()).ToArray()), ["stream"] = false };
        if (tools is { Count: > 0 }) payload["tools"] = tools.DeepClone();
        var url = BaseUrl + "/chat/completions";
        JsonNode? body;
        try
        {
            body = await clock.WaitFor(async c =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = Http.Json(payload) };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ApiKey);
                using var res = await Session.SendAsync(req, c);
                var got = await Http.ReadJson(res, url, c);
                if ((int)res.StatusCode >= 400) throw new LlmError(Py.F("deepseek %s: %s", (int)res.StatusCode, PyJson.ToPlain(got)));
                return got;
            }, 120, ct);
        }
        catch (HttpRequestException err)
        {
            throw new LlmError(Py.F("deepseek unreachable: %s", Http.Unreachable(err, url)));
        }
        if (body is JsonObject b && b["choices"] is JsonArray { Count: > 0 } choices && choices[0] is JsonObject first && first.ContainsKey("message"))
            return first["message"] as JsonObject ?? new JsonObject();
        throw new LlmError("deepseek sent no message");
    }

    public async Task<string> Ask(string question, string system = "Answer briefly. Plain text, no markdown headers.", CancellationToken ct = default)
    {
        var message = await Chat([new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = question }], ct: ct);
        var content = PyJson.ToPlain(message["content"]);
        return Py.Strip(Py.Truthy(content) ? Py.Str(content) : "");
    }

    public Task Close()
    {
        Session?.Dispose();
        return Task.CompletedTask;
    }
}
