using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public abstract class RemoteLlm : IChatModel
{
    public static double Timeout { get; set; } = OllamaClient.EnvFloat("LLM_TIMEOUT", 90);

    static readonly int[] again = [429, 500, 502, 503, 504, 529];
    static readonly Regex keyShape = new(@"\b(?:sk|gsk|xai)[-_][A-Za-z0-9*_.-]{4,}|\bAIza[0-9A-Za-z_-]{10,}", RegexOptions.Compiled);
    static readonly Regex thinkBlock = new(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.Compiled);

    readonly string apiKey;
    bool noTemperature;

    protected RemoteLlm(string label, string baseUrl, string apiKey, string model, HttpClient? http, IClock? clock, string name)
    {
        Label = label;
        BaseUrl = baseUrl.TrimEnd('/');
        this.apiKey = apiKey;
        Model = model;
        Session = http;
        Clock = clock ?? SystemClock.Instance;
        Name = name;
    }

    protected IClock Clock { get; }
    protected bool HasKey => apiKey.Length > 0;
    protected string Key => apiKey;
    public string Name { get; }
    public string Label { get; }
    public string BaseUrl { get; }
    public string Model { get; private set; }
    public HttpClient? Session { get; private set; }
    public JsonObject? LastStats { get; private set; }
    public string? Held { get; set; }
    public int Retries { get; set; } = 3;
    public double MaxWait { get; set; } = 30;
    public double? Limit { get; set; }
    public double Temperature { get; set; } = 0.9;
    public int MaxTokens { get; set; } = (int)OllamaClient.EnvFloat("LLM_MAX_TOKENS", 1024);
    public int MinTokens { get; set; } = (int)OllamaClient.EnvFloat("LLM_MIN_TOKENS", 512);

    public abstract string Url { get; }

    protected abstract JsonObject Payload(IReadOnlyList<JsonObject> messages, JsonArray? tools, int? maxTokens, double temperature);

    protected abstract void Sign(HttpRequestMessage req);

    protected abstract JsonObject Read(JsonNode? body);

    protected abstract (long Prompt, long Output) Usage(JsonObject body);

    protected abstract bool Truncated(JsonObject body);

    protected virtual int Cap(int? asked) => asked ?? MaxTokens;

    protected virtual bool Adapt(JsonObject payload, string why)
    {
        var lower = why.ToLowerInvariant();
        if (!payload.ContainsKey("temperature") || !lower.Contains("temperature")) return false;
        if (!lower.Contains("unsupported") && !lower.Contains("not support") && !lower.Contains("only the default") && !lower.Contains("deprecated")) return false;
        payload.Remove("temperature");
        noTemperature = true;
        return true;
    }

    public void UseModel(string name)
    {
        if (!string.IsNullOrEmpty(name)) Model = name;
    }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);

    public Task Close()
    {
        Session?.Dispose();
        return Task.CompletedTask;
    }

    public string Redact(string text)
    {
        if (apiKey.Length >= 4) text = text.Replace(apiKey, "[hidden]");
        return keyShape.Replace(text, "[hidden]");
    }

    public async Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
    {
        if (Held != null) throw new RuntimeError(Held);
        var cap = maxTokens is > 0 ? Math.Max(maxTokens.Value, MinTokens) : (int?)null;
        var began = Clock.Monotonic();
        JsonObject reply;
        JsonNode? body;
        var tries = 0;
        while (true)
        {
            var payload = Payload(messages, tools is { Count: > 0 } ? tools : null, cap, temperature ?? Temperature);
            if (noTemperature) payload.Remove("temperature");
            body = await Send(payload, ct);
            reply = Read(body);
            if (tries++ > 0 || reply.ContainsKey("tool_calls") || Text(reply["content"]).Length > 0 || !Truncated((JsonObject)body!)) break;
            cap = Math.Min(Cap(cap) * 4, 16384);
        }
        Note((JsonObject)body!, Clock.Monotonic() - began);
        return reply;
    }

    async Task<JsonNode?> Send(JsonObject payload, CancellationToken ct)
    {
        Session ??= Http.Session();
        var limit = Limit ?? Timeout;
        var url = Url;
        var start = Clock.Monotonic();
        try
        {
            return await Clock.WaitFor(async c =>
            {
                var adapted = 0;
                var attempt = 0;
                while (true)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = Http.Json(payload) };
                    Sign(req);
                    using var res = await Session.SendAsync(req, c);
                    var text = await res.Content.ReadAsStringAsync(c);
                    var status = (int)res.StatusCode;
                    if (status < 400) return Parse(text);
                    var why = Redact(Why(text));
                    if (status == 400 && adapted < 2 && Adapt(payload, why))
                    {
                        adapted++;
                        continue;
                    }
                    if (again.Contains(status) && attempt < Retries)
                    {
                        var wait = Wait(res, attempt);
                        attempt++;
                        if (wait < limit - (Clock.Monotonic() - start) - 1)
                        {
                            await Clock.Sleep(wait, c);
                            continue;
                        }
                    }
                    throw new LlmError(Py.F("%s %s: %s", Label, status, why));
                }
            }, limit, ct);
        }
        catch (HttpRequestException err)
        {
            throw new LlmError(Py.F("%s unreachable: %s", Label, Redact(Http.Unreachable(err, url))));
        }
        catch (PyTimeoutError)
        {
            throw new LlmError(Py.F("%s took longer than %ds", Label, limit));
        }
    }

    JsonNode? Parse(string text)
    {
        JsonNode? body;
        try
        {
            body = Py.Strip(text).Length == 0 ? null : Py.JsonLoads(text);
        }
        catch (ValueError)
        {
            throw new LlmError(Py.F("%s sent something that isn't json: %s", Label, Py.Head(Redact(Py.Strip(text)), 200)));
        }
        if (body is not JsonObject) throw new LlmError(Label + " sent no message");
        return body;
    }

    static string Why(string text)
    {
        try
        {
            var body = Py.JsonLoads(text);
            JsonNode? hit = body?["error"] is JsonObject e ? e["message"] : body?["error"] ?? body?["message"] ?? body?["detail"];
            if (body is JsonArray { Count: > 0 } arr) hit = arr[0]?["error"]?["message"];
            if (hit is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0) return Py.Head(Py.Strip(s), 300);
            if (hit != null) return Py.Head(hit.ToJsonString(), 300);
        }
        catch (Exception err) when (err is ValueError or InvalidOperationException)
        {
        }
        return Py.Head(Py.Strip(text), 300);
    }

    double Wait(HttpResponseMessage res, int attempt)
    {
        if (res.Headers.TryGetValues("retry-after-ms", out var ms) && double.TryParse(ms.First(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m)) return Math.Max(0, m / 1000);
        if (res.Headers.RetryAfter?.Delta is { } d) return Math.Max(0, d.TotalSeconds);
        if (res.Headers.RetryAfter?.Date is { } at) return Math.Max(0, (at - DateTimeOffset.UtcNow).TotalSeconds);
        return Math.Min(MaxWait, Math.Pow(2, attempt));
    }

    void Note(JsonObject body, double seconds)
    {
        var (prompt, output) = Usage(body);
        LastStats = new JsonObject
        {
            ["model"] = body["model"] is JsonValue v && v.TryGetValue<string>(out var m) && m.Length > 0 ? m : Model,
            ["tokens"] = output,
            ["prompt_tokens"] = prompt,
            ["seconds"] = Math.Round(seconds, 2),
            ["per_second"] = seconds > 0 && output > 0 ? Math.Round(output / seconds, 1) : null,
        };
    }

    protected static long Count(JsonNode? node) => node is JsonValue v && v.TryGetValue<long>(out var n) ? n : node is JsonValue d && d.TryGetValue<double>(out var f) ? (long)f : 0;

    protected static string Text(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray parts => string.Join("", parts.OfType<JsonObject>().Select(p => p["text"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : "")),
        null => "",
        _ => Py.Str(PyJson.ToPlain(node)),
    };

    protected static string Role(JsonObject m) => m["role"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "user";

    public static string Unthink(string text)
    {
        var clean = thinkBlock.Replace(text, "");
        var open = clean.IndexOf("<think>", StringComparison.Ordinal);
        if (open >= 0) clean = clean[..open];
        var close = clean.LastIndexOf("</think>", StringComparison.Ordinal);
        if (close >= 0) clean = clean[(close + 8)..];
        return clean.Trim();
    }

    public sealed record Call(string Id, string Name, JsonNode? Arguments);

    public static List<Call> Calls(JsonObject message)
    {
        var calls = new List<Call>();
        if (message["tool_calls"] is not JsonArray list) return calls;
        foreach (var item in list.OfType<JsonObject>())
        {
            var fn = item["function"] as JsonObject ?? new JsonObject();
            var id = item["id"] is JsonValue i && i.TryGetValue<string>(out var s) ? s : "";
            var name = fn["name"] is JsonValue n && n.TryGetValue<string>(out var t) ? t : "";
            calls.Add(new Call(id, name, fn["arguments"]?.DeepClone()));
        }
        return calls;
    }

    public static JsonObject Args(JsonNode? args)
    {
        if (args is JsonObject o) return (JsonObject)o.DeepClone();
        if (args is JsonValue v && v.TryGetValue<string>(out var s))
        {
            try
            {
                if (Py.JsonLoads(s) is JsonObject parsed) return parsed;
            }
            catch (ValueError)
            {
            }
        }
        return new JsonObject();
    }

    public static JsonNode? ParseArgs(JsonNode? raw)
    {
        if (raw is not JsonValue v || !v.TryGetValue<string>(out var s)) return raw?.DeepClone() ?? new JsonObject();
        if (Py.Strip(s).Length == 0) return new JsonObject();
        try
        {
            return Py.JsonLoads(s) ?? new JsonObject();
        }
        catch (ValueError)
        {
            return JsonValue.Create(s);
        }
    }

    public static string Described(IEnumerable<Call> calls) =>
        string.Join("\n", calls.Select(c => Py.F("(called %s %s)", c.Name, c.Arguments is JsonValue v && v.TryGetValue<string>(out var s) ? s : (c.Arguments ?? new JsonObject()).ToJsonString())));

    public static string OrphanText(JsonObject m, string text)
    {
        var name = m["tool_name"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : "tool";
        return Py.F("[%s result] %s", name, text);
    }

    public static List<string> Images(JsonObject m) =>
        m["images"] is JsonArray list ? list.Select(i => i is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToList() : [];

    public static string MediaType(string b64)
    {
        byte[] head;
        try
        {
            head = Convert.FromBase64String(b64[..Math.Min(b64.Length, 24)]);
        }
        catch (FormatException)
        {
            return "image/jpeg";
        }
        if (head.Length >= 4 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) return "image/png";
        if (head.Length >= 4 && head[0] == 0x47 && head[1] == 0x49 && head[2] == 0x46) return "image/gif";
        if (head.Length >= 12 && head[0] == 0x52 && head[1] == 0x49 && head[8] == 0x57 && head[9] == 0x45 && head[10] == 0x42 && head[11] == 0x50) return "image/webp";
        return "image/jpeg";
    }
}

public sealed class OpenAiClient(string baseUrl, string apiKey, string model, HttpClient? http = null, IClock? clock = null, string name = "llm", string label = "openai")
    : RemoteLlm(label, baseUrl, apiKey, model, http, clock, name)
{
    bool completionTokens;

    public override string Url => BaseUrl + "/chat/completions";

    protected override void Sign(HttpRequestMessage req)
    {
        if (HasKey) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Key);
    }

    protected override JsonObject Payload(IReadOnlyList<JsonObject> messages, JsonArray? tools, int? maxTokens, double temperature)
    {
        var payload = new JsonObject { ["model"] = Model, ["messages"] = Wire(messages), ["stream"] = false };
        if (tools != null) payload["tools"] = tools.DeepClone();
        payload["temperature"] = Math.Clamp(temperature, 0, 2);
        if (maxTokens is { } n) payload[completionTokens ? "max_completion_tokens" : "max_tokens"] = n;
        return payload;
    }

    protected override bool Adapt(JsonObject payload, string why)
    {
        if (payload.ContainsKey("max_tokens") && why.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase))
        {
            var n = payload["max_tokens"]!.DeepClone();
            payload.Remove("max_tokens");
            payload["max_completion_tokens"] = n;
            completionTokens = true;
            return true;
        }
        return base.Adapt(payload, why);
    }

    public static JsonArray Wire(IReadOnlyList<JsonObject> messages)
    {
        var output = new JsonArray();
        var pending = new Queue<string>();
        void Flush()
        {
            while (pending.Count > 0) output.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = pending.Dequeue(), ["content"] = "(no result)" });
        }
        foreach (var m in messages)
        {
            var role = Role(m);
            var text = Text(m["content"]);
            if (role == "tool")
            {
                if (pending.Count > 0) output.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = pending.Dequeue(), ["content"] = text });
                else output.Add(new JsonObject { ["role"] = "user", ["content"] = OrphanText(m, text) });
                continue;
            }
            Flush();
            if (role == "assistant")
            {
                var calls = Calls(m);
                if (calls.Count > 0 && calls.All(c => c.Id.Length > 0))
                {
                    var wire = new JsonArray();
                    foreach (var c in calls)
                    {
                        wire.Add(new JsonObject
                        {
                            ["id"] = c.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments is JsonValue v && v.TryGetValue<string>(out var s) ? s : (c.Arguments ?? new JsonObject()).ToJsonString() },
                        });
                        pending.Enqueue(c.Id);
                    }
                    output.Add(new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text : null, ["tool_calls"] = wire });
                }
                else if (calls.Count > 0) output.Add(new JsonObject { ["role"] = "assistant", ["content"] = Py.Strip(text + "\n" + Described(calls)) });
                else if (text.Length > 0) output.Add(new JsonObject { ["role"] = "assistant", ["content"] = text });
                continue;
            }
            if (role == "system")
            {
                output.Add(new JsonObject { ["role"] = "system", ["content"] = text });
                continue;
            }
            var images = Images(m);
            if (images.Count == 0)
            {
                output.Add(new JsonObject { ["role"] = "user", ["content"] = text });
                continue;
            }
            var parts = new JsonArray();
            if (text.Length > 0) parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            foreach (var img in images)
                parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:" + MediaType(img) + ";base64," + img } });
            output.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
        }
        Flush();
        return output;
    }

    protected override JsonObject Read(JsonNode? body)
    {
        if (body?["choices"] is not JsonArray { Count: > 0 } choices || choices[0]?["message"] is not JsonObject message) throw new LlmError(Label + " sent no message");
        var reply = new JsonObject { ["role"] = "assistant", ["content"] = Unthink(Text(message["content"])) };
        if (message["tool_calls"] is JsonArray { Count: > 0 } list)
        {
            var calls = new JsonArray();
            foreach (var item in list.OfType<JsonObject>())
            {
                var fn = item["function"] as JsonObject ?? new JsonObject();
                var call = new JsonObject();
                if (item["id"] is JsonValue id && id.TryGetValue<string>(out var s) && s.Length > 0) call["id"] = s;
                call["function"] = new JsonObject { ["name"] = fn["name"]?.DeepClone() ?? "", ["arguments"] = ParseArgs(fn["arguments"]) };
                calls.Add(call);
            }
            reply["tool_calls"] = calls;
        }
        return reply;
    }

    protected override (long Prompt, long Output) Usage(JsonObject body) => (Count(body["usage"]?["prompt_tokens"]), Count(body["usage"]?["completion_tokens"]));

    protected override bool Truncated(JsonObject body) => body["choices"]?[0]?["finish_reason"] is JsonValue v && v.TryGetValue<string>(out var s) && s == "length";

    protected override int Cap(int? asked) => asked ?? 1024;
}

public sealed class AnthropicClient(string baseUrl, string apiKey, string model, HttpClient? http = null, IClock? clock = null, string name = "llm", string label = "anthropic")
    : RemoteLlm(label, baseUrl, apiKey, model, http, clock, name)
{
    public const string Version = "2023-06-01";

    public override string Url => BaseUrl.EndsWith("/v1", StringComparison.Ordinal) ? BaseUrl + "/messages" : BaseUrl + "/v1/messages";

    protected override void Sign(HttpRequestMessage req)
    {
        if (!HasKey) throw new LlmError("no " + Label + " key set");
        req.Headers.TryAddWithoutValidation("x-api-key", Key);
        req.Headers.TryAddWithoutValidation("anthropic-version", Version);
    }

    protected override JsonObject Payload(IReadOnlyList<JsonObject> messages, JsonArray? tools, int? maxTokens, double temperature)
    {
        var (system, wire) = Wire(messages);
        var payload = new JsonObject { ["model"] = Model, ["max_tokens"] = maxTokens ?? MaxTokens };
        if (system.Length > 0) payload["system"] = system;
        payload["messages"] = wire;
        if (tools != null) payload["tools"] = Tools(tools);
        payload["temperature"] = Math.Clamp(temperature, 0, 1);
        return payload;
    }

    public static JsonArray Tools(JsonArray tools)
    {
        var output = new JsonArray();
        foreach (var t in tools.OfType<JsonObject>())
        {
            var fn = t["function"] as JsonObject ?? t;
            var tool = new JsonObject { ["name"] = fn["name"]?.DeepClone() };
            if (fn["description"] != null) tool["description"] = fn["description"]!.DeepClone();
            tool["input_schema"] = fn["parameters"]?.DeepClone() ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
            output.Add(tool);
        }
        return output;
    }

    public static (string System, JsonArray Messages) Wire(IReadOnlyList<JsonObject> messages)
    {
        var system = new List<string>();
        var turns = new List<(string Role, List<JsonObject> Blocks)>();
        var pending = new Queue<string>();
        var started = false;
        void Add(string role, params JsonObject[] blocks)
        {
            if (blocks.Length == 0) return;
            if (turns.Count > 0 && turns[^1].Role == role) turns[^1].Blocks.AddRange(blocks);
            else turns.Add((role, blocks.ToList()));
        }
        JsonObject TextBlock(string t) => new() { ["type"] = "text", ["text"] = t };
        void Flush()
        {
            while (pending.Count > 0) Add("user", new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = pending.Dequeue(), ["content"] = "(no result)" });
        }
        foreach (var m in messages)
        {
            var role = Role(m);
            var text = Text(m["content"]);
            if (role == "system" && !started)
            {
                if (text.Length > 0) system.Add(text);
                continue;
            }
            started = true;
            if (role == "tool")
            {
                if (pending.Count > 0)
                {
                    var result = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = pending.Dequeue(), ["content"] = text.Length > 0 ? text : "(empty)" };
                    if (text.StartsWith("error:", StringComparison.Ordinal)) result["is_error"] = true;
                    Add("user", result);
                }
                else Add("user", TextBlock(OrphanText(m, text)));
                continue;
            }
            Flush();
            if (role == "assistant")
            {
                var calls = Calls(m);
                var blocks = new List<JsonObject>();
                if (calls.Count > 0 && calls.All(c => c.Id.Length > 0))
                {
                    if (text.Length > 0) blocks.Add(TextBlock(text));
                    foreach (var c in calls)
                    {
                        blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = Args(c.Arguments) });
                        pending.Enqueue(c.Id);
                    }
                }
                else
                {
                    var said = calls.Count > 0 ? Py.Strip(text + "\n" + Described(calls)) : text;
                    if (said.Length > 0) blocks.Add(TextBlock(said));
                }
                Add("assistant", blocks.ToArray());
                continue;
            }
            if (role == "system")
            {
                if (text.Length > 0) Add("user", TextBlock("(system note) " + text));
                continue;
            }
            var parts = new List<JsonObject>();
            foreach (var img in Images(m))
                parts.Add(new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = MediaType(img), ["data"] = img } });
            if (text.Length > 0) parts.Add(TextBlock(text));
            Add("user", parts.ToArray());
        }
        Flush();
        if (turns.Count > 0 && turns[0].Role != "user") turns.Insert(0, ("user", [TextBlock("(start)")]));
        var wire = new JsonArray();
        foreach (var (role, blocks) in turns)
        {
            var ordered = role == "user" ? blocks.Where(b => (string?)b["type"] == "tool_result").Concat(blocks.Where(b => (string?)b["type"] != "tool_result")) : blocks;
            wire.Add(new JsonObject { ["role"] = role, ["content"] = new JsonArray(ordered.Select(b => (JsonNode)b).ToArray()) });
        }
        return (string.Join("\n\n", system), wire);
    }

    protected override JsonObject Read(JsonNode? body)
    {
        if (body?["content"] is not JsonArray blocks) throw new LlmError(Label + " sent no message");
        var texts = new List<string>();
        var calls = new JsonArray();
        foreach (var b in blocks.OfType<JsonObject>())
        {
            var type = b["type"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            if (type == "text") texts.Add(Text(b["text"]));
            else if (type == "tool_use")
                calls.Add(new JsonObject { ["id"] = b["id"]?.DeepClone(), ["function"] = new JsonObject { ["name"] = b["name"]?.DeepClone() ?? "", ["arguments"] = b["input"]?.DeepClone() ?? new JsonObject() } });
        }
        var reply = new JsonObject { ["role"] = "assistant", ["content"] = Unthink(string.Join("\n", texts.Where(t => t.Length > 0))) };
        if (calls.Count > 0) reply["tool_calls"] = calls;
        return reply;
    }

    protected override bool Truncated(JsonObject body) => body["stop_reason"] is JsonValue v && v.TryGetValue<string>(out var s) && s == "max_tokens";

    protected override (long Prompt, long Output) Usage(JsonObject body) =>
        (Count(body["usage"]?["input_tokens"]) + Count(body["usage"]?["cache_read_input_tokens"]) + Count(body["usage"]?["cache_creation_input_tokens"]), Count(body["usage"]?["output_tokens"]));
}
