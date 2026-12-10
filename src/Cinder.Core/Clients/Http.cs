using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class Http
{
    public static HttpClient Session() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    public static HttpContent Json(object? payload)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(Py.JsonDumps(payload)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    public static string MediaType(HttpResponseMessage res) => Py.Lower(res.Content.Headers.ContentType?.MediaType ?? "");

    public static async Task<JsonNode?> ReadJson(HttpResponseMessage res, string url, CancellationToken ct)
    {
        var kind = MediaType(res);
        if (kind != "application/json" && !(kind.StartsWith("application/", StringComparison.Ordinal) && kind.EndsWith("+json", StringComparison.Ordinal)))
            throw new ClientError(Py.F("%d, message=%r, url=%r", (int)res.StatusCode, "Attempt to decode JSON with unexpected mimetype: " + kind, url));
        var data = await res.Content.ReadAsByteArrayAsync(ct);
        var text = Py.Strip(Py.DecodeUtf8Replace(data));
        return text.Length == 0 ? null : Py.JsonLoads(text);
    }

    public static string Unreachable(HttpRequestException err, string url)
    {
        if (err is ClientError) return err.Message;
        Uri? uri = null;
        try { uri = new Uri(url); } catch (UriFormatException) { }
        var why = err.InnerException is SocketException s ? s.Message : err.InnerException?.Message ?? err.Message;
        return uri == null ? why : Py.F("Cannot connect to host %s:%d ssl:default [%s]", uri.Host, uri.Port, why);
    }
}

public sealed class ClientError(string message) : HttpRequestException(message);

public static class Errs
{
    public static string Repr(Exception err) => err is PyError p ? p.PyRepr : err.GetType().Name + "(" + Py.Repr(err.Message) + ")";

    public static string Str(Exception err) => err is PyError p ? p.PyStr : err.Message;

    public static string StrOrName(Exception err)
    {
        var text = Str(err);
        return text.Length > 0 ? text : err is PyError p ? p.PyName : err.GetType().Name;
    }

    public static bool Cancel(Exception err) => err is OperationCanceledException or PyCancelled;
}
