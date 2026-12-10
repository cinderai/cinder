using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record FilterAi(bool Ok, string Category);

public interface IFilterModel
{
    Task<FilterAi?> Classify(string model, string text, CancellationToken ct);
}

public sealed class OllamaFilterModel(string url, HttpClient? http = null) : IFilterModel
{
    public const string Rules =
        "You are a strict output filter for a chat bot. Read the line and answer with JSON only, no other text: " +
        "{\"ok\":true,\"category\":\"none\"} or {\"ok\":false,\"category\":\"<one of hate, harassment, threat, self_harm, doxxing, sexual_minors, scam>\"}. " +
        "Block only: hate or slurs aimed at a group, targeted harassment, threats of violence, telling someone to hurt themselves, " +
        "personal info such as addresses or phone numbers, any sexual content involving minors, scams. " +
        "Swearing, dark jokes, banter, teasing and flirty or sexual talk between consenting adults are fine.";

    readonly OllamaClient client = new(url, "filter", http);

    public async Task<FilterAi?> Classify(string model, string text, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["stream"] = false,
            ["think"] = false,
            ["format"] = "json",
            ["keep_alive"] = "10m",
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = Rules },
                new JsonObject { ["role"] = "user", ["content"] = Py.Head(text, 600) }),
            ["options"] = new JsonObject { ["temperature"] = 0, ["num_predict"] = 24, ["num_ctx"] = 1024 },
        };
        var body = await client.Post("/api/chat", payload, 3, ct);
        var content = (body as JsonObject)?["message"]?["content"]?.GetValue<string>();
        return Parse(content);
    }

    public static FilterAi? Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var a = content.IndexOf('{');
        var b = content.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            if (JsonNode.Parse(content[a..(b + 1)]) is not JsonObject o || o["ok"] is not JsonValue ok || !ok.TryGetValue<bool>(out var good)) return null;
            var cat = o["category"]?.ToString() ?? "";
            var clean = new string(cat.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or '_').Take(20).ToArray());
            return new FilterAi(good, clean.Length > 0 && clean != "none" ? clean : "other");
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

public sealed class FilterCache(int size = 500)
{
    readonly Dictionary<string, LinkedListNode<(string Key, FilterAi Value)>> map = new();
    readonly LinkedList<(string Key, FilterAi Value)> order = new();

    public static string Key(string model, string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(model + "|" + text.Trim().ToLowerInvariant())));

    public int Count
    {
        get { lock (order) return map.Count; }
    }

    public FilterAi? Get(string key)
    {
        lock (order)
        {
            if (!map.TryGetValue(key, out var node)) return null;
            order.Remove(node);
            order.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Put(string key, FilterAi value)
    {
        lock (order)
        {
            if (map.TryGetValue(key, out var old))
            {
                order.Remove(old);
                map.Remove(key);
            }
            map[key] = order.AddFirst((key, value));
            while (map.Count > size)
            {
                map.Remove(order.Last!.Value.Key);
                order.RemoveLast();
            }
        }
    }
}
