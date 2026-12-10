
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using Cinder.Core;

namespace Cinder.Fakes;

public sealed record Sent(string Method, string Url, string? Body, int? Size, Dictionary<string, string> Headers);

public sealed class FakeHttp : HttpMessageHandler
{
    public readonly List<Sent> Requests = new();
    public readonly Queue<(int Status, byte[] Body, string Kind)> Answers = new();
    public (int Status, byte[] Body, string Kind) Fallback = (200, "{}"u8.ToArray(), "application/json");
    public Exception? Fail;

    public FakeHttp Answer(int status, string body, string kind = "application/json") => Answer(status, Encoding.UTF8.GetBytes(body), kind);

    public FakeHttp Answer(int status, byte[] body, string kind = "application/json")
    {
        Answers.Enqueue((status, body, kind));
        return this;
    }

    public HttpClient Client() => new(this) { Timeout = Timeout.InfiniteTimeSpan };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>();
        foreach (var h in request.Headers) headers[h.Key] = string.Join(", ", h.Value);
        byte[]? data = null;
        if (request.Content != null)
        {
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(", ", h.Value);
            data = await request.Content.ReadAsByteArrayAsync(ct);
        }
        var isText = data != null && request.Content?.Headers.ContentType?.MediaType == "application/json";
        Requests.Add(new Sent(request.Method.Method, request.RequestUri!.ToString(), isText ? Encoding.UTF8.GetString(data!) : null, data?.Length, headers));
        if (Fail != null) throw Fail;
        var (status, body, kind) = Answers.Count > 0 ? Answers.Dequeue() : Fallback;
        var res = new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new ByteArrayContent(body), RequestMessage = request };
        res.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(kind);
        return res;
    }
}

public sealed class FakeWebSession(Dictionary<string, (int Status, Dictionary<string, string> Headers, byte[] Data)> routes) : IWebSession
{
    public readonly List<string> Hits = new();

    public Task<WebResponse> Get(string url, double timeout, CancellationToken ct = default)
    {
        Hits.Add(url);
        if (!routes.TryGetValue(url, out var route)) throw new PyError("KeyError", url);
        var headers = new Dictionary<string, string>(route.Headers, StringComparer.OrdinalIgnoreCase);
        return Task.FromResult(new WebResponse(route.Status, headers, Chunks(route.Data)));
    }

    static async IAsyncEnumerable<byte[]> Chunks(byte[] data, [EnumeratorCancellation] CancellationToken ct = default)
    {
        for (var i = 0; i < data.Length; i += 65536)
        {
            await Task.CompletedTask;
            yield return data[i..Math.Min(data.Length, i + 65536)];
        }
    }
}
