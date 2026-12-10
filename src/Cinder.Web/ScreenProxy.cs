using System.Net.WebSockets;
using System.Text;
using Cinder.Core;
using Microsoft.AspNetCore.Http;

namespace Cinder.Web;

public sealed class ScreenProxy
{
    public const string Part = "/screen/s";
    public const int MaxSockets = 3;
    public const string HideId = "cs-hide";
    public const string HideCss = ".toggle-handle,.stream-strip{display:none!important}";

    static readonly HttpClient Upstream = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    static readonly string[] Skipped = ["connection", "transfer-encoding", "keep-alive", "content-length", "content-encoding", "content-security-policy", "set-cookie"];

    readonly Dash dash;
    readonly ScreenStream stream;
    readonly string origin;

    public ScreenProxy(Dash dash, ScreenStream stream)
    {
        this.dash = dash;
        this.stream = stream;
        origin = "http://127.0.0.1:" + stream.Port;
    }

    public string[] Prefixes => dash.Base.Length > 0 ? [Part, dash.Base + Part] : [Part];

    string? Rest(string path)
    {
        foreach (var p in Prefixes)
        {
            if (path == p) return "";
            if (path.StartsWith(p + "/", StringComparison.Ordinal)) return path[p.Length..];
        }
        return null;
    }

    static Task Refuse(HttpContext http, int status, string text)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers["Cache-Control"] = "no-store";
        return http.Response.WriteAsync(Py.JsonDumps(new Row { ["error"] = text }));
    }

    public static bool Allowed(string rest) => !rest.StartsWith("/api/", StringComparison.Ordinal) || rest is "/api/websockets" or "/api/turn";

    public static string Inject(string html)
    {
        var tag = "<style id=\"" + HideId + "\">" + HideCss + "</style>";
        var at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return at >= 0 ? html.Insert(at, tag) : tag + html;
    }

    static string HostOf(string host)
    {
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            return end > 0 ? host[..(end + 1)] : host;
        }
        var colon = host.LastIndexOf(':');
        return colon > 0 ? host[..colon] : host;
    }

    static bool SameSite(string originHeader, string host)
    {
        if (originHeader.Length == 0) return true;
        if (!Uri.TryCreate(originHeader, UriKind.Absolute, out var u)) return false;
        return string.Equals(u.IdnHost, HostOf(host).Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> Handle(HttpContext http)
    {
        var rest = Rest(http.Request.Path.Value ?? "/");
        if (rest == null) return false;
        var key = http.Request.Headers["X-Cinder-Key"].ToString();
        if (!dash.KeyOk(key))
        {
            await Refuse(http, 401, "unauthorized");
            return true;
        }
        var req = Router.Request("GET", "/", http.Request.Headers.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString())));
        if (!Owners.AdminOk(req))
        {
            await Refuse(http, 403, "owner only");
            return true;
        }
        if (rest == "")
        {
            http.Response.StatusCode = 308;
            http.Response.Headers.Location = http.Request.Path.Value + "/" + http.Request.QueryString.Value;
            return true;
        }
        if (!RemoteControl.IsActive)
        {
            await Refuse(http, 409, "control isn't running");
            return true;
        }
        if (!stream.Up)
        {
            await Refuse(http, 503, "the stream isn't up");
            return true;
        }
        if (!Allowed(rest))
        {
            await Refuse(http, 404, "not found");
            return true;
        }
        var method = http.Request.Method;
        if (http.WebSockets.IsWebSocketRequest)
        {
            if (method != "GET") await Refuse(http, 405, "get only");
            else await Socket(http, rest);
            return true;
        }
        if (method is not ("GET" or "HEAD"))
        {
            await Refuse(http, 405, "get only");
            return true;
        }
        await Page(http, rest, method == "HEAD");
        return true;
    }

    async Task Page(HttpContext http, string rest, bool head)
    {
        var url = origin + rest + http.Request.QueryString.Value;
        using var ask = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
        ask.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        foreach (var name in new[] { "Accept", "If-None-Match", "If-Modified-Since", "Range" })
            if (http.Request.Headers.TryGetValue(name, out var v)) ask.Headers.TryAddWithoutValidation(name, v.ToString());
        HttpResponseMessage resp;
        try
        {
            resp = await Upstream.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted);
        }
        catch (Exception err) when (err is HttpRequestException or TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
        {
            await Refuse(http, 502, "the stream isn't answering");
            return;
        }
        using (resp)
        {
            http.Response.StatusCode = (int)resp.StatusCode;
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            {
                if (Skipped.Contains(h.Key.ToLowerInvariant())) continue;
                http.Response.Headers[h.Key] = h.Value.ToArray();
            }
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            var isIndex = rest is "/" or "/index.html";
            if (isIndex) http.Response.Headers["Cache-Control"] = "no-store";
            if (head) return;
            if (isIndex && resp.IsSuccessStatusCode)
            {
                var html = Inject(await resp.Content.ReadAsStringAsync(http.RequestAborted));
                var bytes = Encoding.UTF8.GetBytes(html);
                http.Response.ContentLength = bytes.Length;
                http.Response.ContentType = "text/html; charset=utf-8";
                await http.Response.Body.WriteAsync(bytes, http.RequestAborted);
                return;
            }
            if (resp.Content.Headers.ContentLength is { } len) http.Response.ContentLength = len;
            await resp.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
        }
    }

    async Task Socket(HttpContext http, string rest)
    {
        if (!SameSite(http.Request.Headers.Origin.ToString(), http.Request.Host.Value ?? ""))
        {
            await Refuse(http, 403, "cross site");
            return;
        }
        if (stream.Open >= MaxSockets)
        {
            await Refuse(http, 429, "too many viewers");
            return;
        }
        var token = stream.Track(out var release);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, http.RequestAborted);
            var ct = linked.Token;
            using var up = new ClientWebSocket();
            up.Options.SetRequestHeader("Origin", origin);
            foreach (var p in http.WebSockets.WebSocketRequestedProtocols) up.Options.AddSubProtocol(p);
            try
            {
                await up.ConnectAsync(new Uri("ws://127.0.0.1:" + stream.Port + rest + http.Request.QueryString.Value), ct);
            }
            catch (Exception err) when (err is WebSocketException or HttpRequestException or OperationCanceledException)
            {
                if (!http.Response.HasStarted) await Refuse(http, 502, "the stream isn't answering");
                return;
            }
            using var down = await http.WebSockets.AcceptWebSocketAsync(up.SubProtocol);
            var a = Pump(down, up, ct);
            var b = Pump(up, down, ct);
            await Task.WhenAny(a, b);
            linked.Cancel();
            await Task.WhenAll(Quiet(a), Quiet(b));
            await Close(down);
            await Close(up);
        }
        finally
        {
            release();
        }
    }

    static async Task Quiet(Task t)
    {
        try
        {
            await t;
        }
        catch (Exception err) when (err is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
    }

    static async Task Close(WebSocket socket)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception err) when (err is WebSocketException or TimeoutException or ObjectDisposedException)
        {
        }
    }

    static async Task Pump(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            var got = await from.ReceiveAsync(buffer, ct);
            if (got.MessageType == WebSocketMessageType.Close) return;
            await to.SendAsync(buffer.AsMemory(0, got.Count), got.MessageType, got.EndOfMessage, ct);
        }
    }
}
