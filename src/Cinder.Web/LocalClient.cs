using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class Answered(Reply reply, byte[] body)
{
    public Reply Reply { get; } = reply;
    public int Status => Reply.Status;
    public byte[] Body { get; } = body;
    public string Text => Py.DecodeUtf8Replace(Body);
    public string ContentType => Py.Lower(Py.Strip(Py.Partition(Reply.ContentType, ";").head));
    public JsonNode? Json => PyJson.Loads(Text);
    public JsonObject Obj => (JsonObject)Json!;
    public string? Header(string name) => name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ? Reply.ContentType : Reply.Header(name);
    public List<string> Headers(string name) => name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
        ? [Reply.ContentType]
        : Reply.Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).ToList();
}

public sealed class LocalClient(Router app)
{
    bool started;

    public Router App { get; } = app;
    public Dictionary<string, string> Cookies { get; } = new();
    public bool KeepCookies { get; set; }
    public bool RunStartup { get; set; } = true;

    public async Task Start()
    {
        if (started) return;
        started = true;
        if (!RunStartup) return;
        foreach (var hook in App.OnStartup) await hook();
    }

    public async Task Close()
    {
        foreach (var hook in App.OnShutdown) await hook();
        foreach (var hook in App.OnCleanup) await hook();
    }

    public async Task<Answered> Request(string method, string path, IEnumerable<KeyValuePair<string, string>>? headers = null, byte[]? body = null, int streamBytes = 0, CancellationToken ct = default)
    {
        await Start();
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in headers ?? []) h[kv.Key] = kv.Value;
        if (KeepCookies && Cookies.Count > 0 && !h.ContainsKey("Cookie"))
            h["Cookie"] = string.Join("; ", Cookies.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
        var req = Router.Request(method, path, h, body);
        var reply = await App.Handle(req);
        foreach (var c in reply.Headers.Where(x => x.Name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)))
        {
            var first = Py.Partition(c.Value, ";").head;
            var (k, _, v) = Py.Partition(first, "=");
            Cookies[k] = v;
        }
        var data = reply.Body;
        if (reply.Stream != null)
        {
            using var ms = new LimitStream(streamBytes);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ms.Full = cts.Cancel;
            try
            {
                await reply.Stream(ms, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            data = ms.ToArray();
        }
        if (method == "HEAD") data = [];
        return new Answered(reply, data);
    }

    public Task<Answered> Get(string path, IEnumerable<KeyValuePair<string, string>>? headers = null) => Request("GET", path, headers);

    public Task<Answered> Post(string path, object? json, IEnumerable<KeyValuePair<string, string>>? headers = null)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "application/json" };
        foreach (var kv in headers ?? []) h[kv.Key] = kv.Value;
        var body = json is byte[] raw ? raw : Encoding.UTF8.GetBytes(Py.JsonDumps(json is JsonNode n ? PyJson.ToPlain(n) : json));
        return Request("POST", path, h, body);
    }

    sealed class LimitStream(int limit) : MemoryStream
    {
        public Action? Full { get; set; }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            await base.WriteAsync(buffer, offset, count, ct);
            if (limit > 0 && Length >= limit) Full?.Invoke();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            await base.WriteAsync(buffer, ct);
            if (limit > 0 && Length >= limit) Full?.Invoke();
        }
    }
}
