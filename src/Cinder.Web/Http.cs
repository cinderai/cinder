using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Cinder.Web;

public sealed class Req
{
    public string Method { get; init; } = "GET";
    public string Path { get; init; } = "/";
    public string QueryString { get; init; } = "";
    public Dictionary<string, string> Query { get; init; } = new();
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Cookies { get; init; } = new();
    public byte[] Body { get; init; } = [];
    public bool Secure { get; init; }
    public Dictionary<string, string> Match { get; } = new();
    public Dictionary<string, object?> Items { get; } = new();
    public Route? Route { get; set; }

    public string Header(string name, string fallback = "") => Headers.TryGetValue(name, out var v) ? v : fallback;

    public string ContentType
    {
        get
        {
            var raw = Header("Content-Type");
            var semi = raw.IndexOf(';');
            return Py.Lower(Py.Strip(semi >= 0 ? raw[..semi] : raw));
        }
    }
}

public sealed class Reply
{
    public int Status { get; set; } = 200;
    public string ContentType { get; set; } = "text/plain; charset=utf-8";
    public byte[] Body { get; set; } = [];
    public List<(string Name, string Value)> Headers { get; } = new();
    public Func<Stream, CancellationToken, Task>? Stream { get; set; }

    public string? Header(string name) => Headers.LastOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    public static Reply Json(object? data, int status = 200) => new()
    {
        Status = status,
        ContentType = "application/json; charset=utf-8",
        Body = Encoding.UTF8.GetBytes(Py.JsonDumps(data, JsonStyle.Default with { AllowNan = false })),
    };

    public static Reply Text(string text, int status = 200, string contentType = "text/plain; charset=utf-8") => new()
    {
        Status = status,
        ContentType = contentType,
        Body = Encoding.UTF8.GetBytes(text),
    };

    public static Reply Bytes(byte[] data, string contentType, int status = 200) => new()
    {
        Status = status,
        ContentType = contentType,
        Body = data,
    };

    public Reply With(string name, string value)
    {
        Headers.Add((name, value));
        return this;
    }

    public void Set(string name, string value)
    {
        Headers.RemoveAll(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
        Headers.Add((name, value));
    }
}

public class Fail(int status, string message) : PyError("Fail", message)
{
    public int Status { get; } = status;
}

public delegate Task<Reply> WebHandler(Req req);

public delegate Task<Reply> WebMiddleware(Req req, WebHandler next);

public sealed class HttpError(int status, string? text = null) : Exception(text)
{
    public int Status { get; } = status;

    public Reply Reply() => Status switch
    {
        404 => Web.Reply.Text("404: Not Found", 404),
        405 => Web.Reply.Text("405: Method Not Allowed", 405),
        413 => Web.Reply.Text("413: Request Entity Too Large", 413),
        _ => Web.Reply.Text(Py.F("%d: %s", Status, Message), Status),
    };
}

public sealed record Route(string Method, string Path, WebHandler Handler, object? Owner, string Name);

public sealed class Router
{
    readonly List<(Route Route, string[] Parts)> routes = new();

    public List<WebMiddleware> Middlewares { get; } = new();

    public List<Func<Req, Reply, Task>> OnPrepare { get; } = new();

    public List<Func<Task>> OnStartup { get; } = new();

    public List<Func<Task>> OnShutdown { get; } = new();

    public List<Func<Task>> OnCleanup { get; } = new();

    public void Get(string path, WebHandler handler, object? owner = null, string name = "") => Add("GET", path, handler, owner, name);

    public void Post(string path, WebHandler handler, object? owner = null, string name = "") => Add("POST", path, handler, owner, name);

    public void Add(string method, string path, WebHandler handler, object? owner, string name) =>
        routes.Add((new Route(method, path, handler, owner, name), Split(path)));

    public IEnumerable<Route> Routes => routes.Select(r => r.Route);

    static string[] Split(string path) => path.Split('/');

    public Route? Find(Req req, out List<string> allowed)
    {
        allowed = new();
        var parts = Split(req.Path);
        foreach (var (route, pattern) in routes)
        {
            if (pattern.Length != parts.Length) continue;
            var vars = new Dictionary<string, string>();
            var ok = true;
            for (var i = 0; i < parts.Length && ok; i++)
            {
                var p = pattern[i];
                if (p.StartsWith('{') && p.EndsWith('}'))
                {
                    if (parts[i].Length == 0) ok = false;
                    else vars[p[1..^1]] = parts[i];
                }
                else if (p != parts[i]) ok = false;
            }
            if (!ok) continue;
            if (route.Method != req.Method)
            {
                if (!allowed.Contains(route.Method)) allowed.Add(route.Method);
                continue;
            }
            foreach (var kv in vars) req.Match[kv.Key] = kv.Value;
            return route;
        }
        return null;
    }

    public async Task<Reply> Handle(Req req)
    {
        var route = Find(req, out var allowed);
        req.Route = route;
        WebHandler inner = r =>
        {
            if (route != null) return route.Handler(r);
            if (allowed.Count > 0) throw new HttpError(405);
            throw new HttpError(404);
        };
        var chain = inner;
        for (var i = Middlewares.Count - 1; i >= 0; i--)
        {
            var mw = Middlewares[i];
            var next = chain;
            chain = r => mw(r, next);
        }
        Reply reply;
        try
        {
            reply = await chain(req);
        }
        catch (HttpRedirect redirect)
        {
            reply = Reply.Text("302: Found", 302).With("Location", redirect.Location);
        }
        catch (HttpError err)
        {
            reply = err.Reply();
            if (err.Status == 405) reply.With("Allow", string.Join(",", allowed));
        }
        foreach (var hook in OnPrepare) await hook(req, reply);
        return reply;
    }

    public static Req Request(string method, string pathAndQuery, IEnumerable<KeyValuePair<string, string>>? headers = null, byte[]? body = null, bool secure = false)
    {
        var q = pathAndQuery.IndexOf('?');
        var path = q >= 0 ? pathAndQuery[..q] : pathAndQuery;
        var query = q >= 0 ? pathAndQuery[q..] : "";
        var req = new Req { Method = method, Path = Uri.UnescapeDataString(path), QueryString = query, Body = body ?? [], Secure = secure };
        foreach (var kv in ParseQuery(query)) req.Query.TryAdd(kv.Key, kv.Value);
        foreach (var kv in headers ?? []) req.Headers[kv.Key] = kv.Value;
        if (req.Headers.TryGetValue("Cookie", out var cookie)) ParseCookies(cookie, req.Cookies);
        return req;
    }

    public static IEnumerable<KeyValuePair<string, string>> ParseQuery(string query)
    {
        var q = query.StartsWith('?') ? query[1..] : query;
        foreach (var part in q.Split('&'))
        {
            if (part.Length == 0) continue;
            var eq = part.IndexOf('=');
            var k = eq >= 0 ? part[..eq] : part;
            var v = eq >= 0 ? part[(eq + 1)..] : "";
            yield return new(Decode(k), Decode(v));
        }
    }

    static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    public static void ParseCookies(string header, Dictionary<string, string> into)
    {
        foreach (var part in header.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq < 0) continue;
            var k = part[..eq].Trim();
            var v = part[(eq + 1)..].Trim();
            if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') v = v[1..^1];
            if (k.Length > 0) into.TryAdd(k, v);
        }
    }
}

public sealed class HttpRedirect(string location) : Exception(location)
{
    public string Location { get; } = location;
}

public static class Kestrel
{
    public static async Task<WebApplication> Start(Router router, string bind, int port, EventLoop? loop, long maxBody = 13 * 1024 * 1024, Func<HttpContext, Task<bool>>? raw = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = maxBody;
            k.Listen(System.Net.IPAddress.Parse(bind), port);
        });
        var app = builder.Build();
        if (raw != null) app.UseWebSockets();
        app.Run(async http =>
        {
            if (raw != null && await raw(http)) return;
            await Serve(http, router, loop);
        });
        await app.StartAsync();
        return app;
    }

    static async Task Serve(HttpContext http, Router router, EventLoop? loop)
    {
        var req = await ToReq(http);
        Reply reply;
        if (loop != null) reply = await loop.Invoke(() => router.Handle(req));
        else reply = await router.Handle(req);
        await Write(http, reply, loop);
    }

    static async Task<Req> ToReq(HttpContext http)
    {
        using var ms = new MemoryStream();
        await http.Request.Body.CopyToAsync(ms);
        var raw = http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw) || raw[0] != '/') raw = (http.Request.PathBase.Value ?? "") + (http.Request.Path.Value ?? "/") + (http.Request.QueryString.Value ?? "");
        var headers = http.Request.Headers.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));
        return Router.Request(http.Request.Method, raw, headers, ms.ToArray(), http.Request.IsHttps);
    }

    static async Task Write(HttpContext http, Reply reply, EventLoop? loop)
    {
        http.Response.StatusCode = reply.Status;
        http.Response.ContentType = reply.ContentType;
        foreach (var (name, value) in reply.Headers) http.Response.Headers.Append(name, value);
        if (reply.Stream != null)
        {
            await http.Response.StartAsync();
            var body = http.Response.Body;
            var ct = http.RequestAborted;
            if (loop != null) await loop.Invoke(() => reply.Stream(body, ct));
            else await reply.Stream(body, ct);
            return;
        }
        http.Response.ContentLength = reply.Body.Length;
        await http.Response.Body.WriteAsync(reply.Body);
    }
}

public static class WebJson
{
    public static object? Tidy(object? obj) => obj switch
    {
        double d => double.IsFinite(d) ? d : null,
        JsonNode n => Tidy(PyJson.ToPlain(n)),
        IEnumerable<KeyValuePair<string, object?>> map => new Row(map.Select(kv => new KeyValuePair<string, object?>(kv.Key, Tidy(kv.Value)))),
        string s => s,
        System.Collections.IEnumerable list and not byte[] => list.Cast<object?>().Select(Tidy).ToList(),
        _ => obj,
    };
}
