using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record LlmSettings(string Name, string Kind, string BaseUrl, Hidden ApiKey, string Model)
{
    public bool Remote => Kind != "ollama";

    public string Label => Remote ? Model + " (" + Name + ")" : Model;
}

public static class Providers
{
    public static readonly IReadOnlyDictionary<string, string> Bases = new Dictionary<string, string>
    {
        ["openai"] = "https://api.openai.com/v1",
        ["deepseek"] = "https://api.deepseek.com",
        ["openrouter"] = "https://openrouter.ai/api/v1",
        ["groq"] = "https://api.groq.com/openai/v1",
        ["together"] = "https://api.together.xyz/v1",
        ["mistral"] = "https://api.mistral.ai/v1",
        ["gemini"] = "https://generativelanguage.googleapis.com/v1beta/openai",
        ["anthropic"] = "https://api.anthropic.com",
    };

    public static string? Kind(string name) => name switch
    {
        "" or "ollama" => "ollama",
        "anthropic" or "claude" => "anthropic",
        "openai" or "openai-compatible" or "openai_compatible" or "compatible" or "custom" => "openai",
        _ when Bases.ContainsKey(name) => "openai",
        _ => null,
    };

    public static LlmSettings Read(IReadOnlyDictionary<string, string> env, string prefix, string fallbackName, string ollamaUrl, string model, LlmSettings? like = null)
    {
        string Get(string key) => env.TryGetValue(key, out var v) ? Py.Strip(Py.Strip(v), "\"'") : "";
        var name = Py.Lower(Get(prefix + "_PROVIDER"));
        if (name.Length == 0) name = fallbackName;
        var kind = Kind(name) ?? "";
        var same = like != null && like.Name == name;
        var url = Get(prefix + "_BASE_URL");
        if (url.Length == 0) url = kind == "ollama" ? ollamaUrl : same ? like!.BaseUrl : Bases.TryGetValue(name, out var b) ? b : "";
        url = url.TrimEnd('/');
        var key = Get(prefix + "_API_KEY");
        if (key.Length == 0 && same && like!.BaseUrl == url) key = like.ApiKey.Value;
        return new LlmSettings(name, kind, url, new Hidden(key), model);
    }

    public static string? Problem(LlmSettings s, string prefix, string modelKey) => Problems(s, prefix, modelKey).FirstOrDefault();

    public static IEnumerable<string> Problems(LlmSettings s, string prefix, string modelKey)
    {
        if (s.Kind.Length == 0)
        {
            yield return Py.F("%s_PROVIDER %s isn't known, use ollama, openai, anthropic or one of %s", prefix, s.Name, string.Join(", ", Bases.Keys));
            yield break;
        }
        if (!s.Remote) yield break;
        if (s.BaseUrl.Length == 0) yield return Py.F("set %s_BASE_URL, %s_PROVIDER is %s", prefix, prefix, s.Name);
        else if (!s.BaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !s.BaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            yield return Py.F("%s_BASE_URL has to start with http:// or https://", prefix);
        if (s.Model.Length == 0) yield return Py.F("set %s, %s_PROVIDER is %s", modelKey, prefix, s.Name);
        if (s.ApiKey.Value.Length == 0 && (s.Kind == "anthropic" || Bases.ContainsKey(s.Name))) yield return Py.F("set %s_API_KEY, %s_PROVIDER is %s", prefix, prefix, s.Name);
    }

    public static RemoteLlm Remote(LlmSettings s, string name = "llm", HttpClient? http = null, IClock? clock = null) => s.Kind switch
    {
        "anthropic" => new AnthropicClient(s.BaseUrl, s.ApiKey.Value, s.Model, http, clock, name, s.Name),
        "openai" => new OpenAiClient(s.BaseUrl, s.ApiKey.Value, s.Model, http, clock, name, s.Name),
        _ => throw new ValueError(Py.F("%s isn't a hosted provider", s.Name)),
    };

    public static IChatModel Chat(Config config, string model, bool warm)
    {
        if (config.Llm.Remote)
        {
            var hosted = Remote(config.Llm);
            hosted.Temperature = config.Temperature;
            return hosted;
        }
        return new OllamaClient(config.Llm.BaseUrl, model, keepAlive: config.KeepAlive.Length > 0 ? config.KeepAlive : warm ? "24h" : "30m", numCtx: config.NumCtx)
        {
            Temperature = config.Temperature,
            TopP = config.TopP,
            RepeatPenalty = config.RepeatPenalty,
        };
    }

    public static IDeepSeek Helper(Config config)
    {
        if (!config.HelperSet) return new DeepSeekClient(config.DeepseekApiKey, config.Helper.BaseUrl, config.Helper.Model);
        var s = config.Helper;
        return new LlmHelper(s.Remote ? Remote(s, "helper") : new OllamaClient(s.BaseUrl, s.Model, keepAlive: "10m"));
    }

    public static IFilterModel Filter(Config config) =>
        config.FilterLlm.Remote ? new LlmFilterModel(model => Remote(config.FilterLlm with { Model = model }, "filter")) : new OllamaFilterModel(config.FilterLlm.BaseUrl);
}

public sealed class LlmHelper(ILlmClient llm) : IDeepSeek
{
    public ILlmClient Llm { get; } = llm;

    public async Task<string> Ask(string question, string system = "Answer briefly. Plain text, no markdown headers.", CancellationToken ct = default)
    {
        var message = await Llm.Chat([new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = question }], think: false, ct: ct);
        var content = PyJson.ToPlain(message["content"]);
        return Py.Strip(Py.Truthy(content) ? Py.Str(content) : "");
    }

    public Task Close() => Llm is IChatModel c ? c.Close() : Task.CompletedTask;
}

public sealed class LlmFilterModel(Func<string, ILlmClient> make) : IFilterModel
{
    readonly ConcurrentDictionary<string, ILlmClient> clients = new();

    public async Task<FilterAi?> Classify(string model, string text, CancellationToken ct)
    {
        var llm = clients.GetOrAdd(model, make);
        var reply = await llm.Chat(
            [new JsonObject { ["role"] = "system", ["content"] = OllamaFilterModel.Rules }, new JsonObject { ["role"] = "user", ["content"] = Py.Head(text, 600) }],
            think: false, maxTokens: 40, temperature: 0, ct: ct);
        return OllamaFilterModel.Parse(PyJson.ToPlain(reply["content"]) as string);
    }
}
