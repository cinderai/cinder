using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class Face
{
    public static readonly Dictionary<string, string> Types = new() { [".png"] = "image/png", [".json"] = "application/json" };
    public const long MaxFile = 16 * 1024 * 1024;
    public const int MaxSubs = 8;
    public static readonly string[] Tests = ["speak", "emotion", "react", "idle", "thinking", "listening", "mood"];
    static readonly HashSet<string> OpenNames = ["page", "events", "asset"];

    (string, long)? seen;
    HashSet<string> allowed = ["atlas.json"];

    public Face(Dash dash, AvatarBus? bus = null, IReadOnlyDictionary<string, string>? env = null, double beat = 15)
    {
        Dash = dash;
        Bus = bus ?? Avatar.Bus;
        Env = env ?? dash.Platform.Env.Values;
        Beat = beat;
    }

    public Dash Dash { get; }
    public AvatarBus Bus { get; }
    public IReadOnlyDictionary<string, string> Env { get; }
    public double Beat { get; }
    public Memory Memory => Dash.Memory;

    string E(string key) => Py.Strip(Env.GetValueOrDefault(key) ?? "");

    public static (string Html, string Css, string Core, string Menu, string Js) PageParts() =>
        (WebUi.Read("avatar.html"), WebUi.Read("avatar.css"), WebUi.Read("avatar-core.js"), WebUi.Read("avatar-menu.js"), WebUi.Read("avatar.js"));

    public string Folder()
    {
        var given = E("AVATAR_DIR");
        if (given.Length > 0) return given;
        var local = System.IO.Path.Join(Dash.Data, "avatar");
        return Directory.Exists(local) ? local : "/srv/cinder/avatar";
    }

    public string Token()
    {
        var fixedToken = E("WEB_AVATAR_TOKEN");
        if (fixedToken.Length > 0) return fixedToken;
        var held = Memory.GetState("avatar_token");
        if (string.IsNullOrEmpty(held)) held = RenewToken();
        return held;
    }

    public string RenewToken()
    {
        var held = Dash.Platform.Secrets.TokenUrlSafe(48);
        Memory.SetState("avatar_token", held);
        return held;
    }

    public bool TokenOk(string? given)
    {
        if (string.IsNullOrEmpty(given)) return false;
        string want;
        try
        {
            want = Token();
        }
        catch (Exception)
        {
            return false;
        }
        return want.Length > 0 && CryptographicOperations.FixedTimeEquals(Py.Utf8(given), Py.Utf8(want));
    }

    public bool Open(Route? route) => route != null && ReferenceEquals(route.Owner, this) && OpenNames.Contains(route.Name);

    public async Task<Reply> Gate(Req req, WebHandler handler)
    {
        var matched = req.Route;
        if (Open(matched) && req.Query.ContainsKey("token"))
        {
            if (req.Method == "GET" && TokenOk(req.Query.GetValueOrDefault("token", ""))) return await matched!.Handler(req);
            return Reply.Json(new Row { ["error"] = "unauthorized" }, 401);
        }
        return await handler(req);
    }

    public Task Headers(Req req, Reply reply)
    {
        if (!Open(req.Route)) return Task.CompletedTask;
        var csp = reply.Header("Content-Security-Policy") ?? "";
        if (csp.Length > 0) reply.Set("Content-Security-Policy", csp.Replace("frame-ancestors 'none'", "frame-ancestors 'self'"));
        reply.Set("X-Frame-Options", "SAMEORIGIN");
        reply.Set("X-Content-Type-Options", "nosniff");
        return Task.CompletedTask;
    }

    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/avatar", Page, this, "page");
            app.Get(prefix + "/avatar/events", Events, this, "events");
            app.Get(prefix + "/avatar/assets/{name}", Asset, this, "asset");
            app.Get(prefix + "/api/avatar", Info, this, "info");
            app.Post(prefix + "/api/avatar/token", Renew, this, "renew");
            app.Post(prefix + "/api/avatar/test", Test, this, "test");
        }
        app.Middlewares.Insert(0, Gate);
        app.OnPrepare.Add(Headers);
        app.OnShutdown.Add(Close);
    }

    public Task Close()
    {
        Bus.Close();
        return Task.CompletedTask;
    }

    public Task<Reply> Page(Req req)
    {
        var nonce = Dash.Platform.Secrets.TokenUrlSafe(18);
        req.Items["nonce"] = nonce;
        var (body, css, core, menu, js) = PageParts();
        body = body.Replace("__SCENE__", SceneRoutes.Script()).Replace("__CSS__", css).Replace("__CORE__", core).Replace("__MENU__", menu).Replace("__JS__", js).Replace("__NONCE__", nonce);
        return Task.FromResult(Reply.Text(body, 200, "text/html; charset=utf-8"));
    }

    public HashSet<string> Whitelist(string folder)
    {
        var path = System.IO.Path.Join(folder, "atlas.json");
        (string, long) stamp;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return ["atlas.json"];
            stamp = (path, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ["atlas.json"];
        }
        if (stamp != seen)
        {
            try
            {
                allowed = ["atlas.json", .. Avatar.Files(PyJson.ToPlain(PyJson.Loads(File.ReadAllText(path))))];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PyError)
            {
                allowed = ["atlas.json"];
            }
            seen = stamp;
        }
        return allowed;
    }

    public Task<Reply> Asset(Req req)
    {
        var name = req.Match.GetValueOrDefault("name") ?? "";
        if (SceneRoutes.PlateReply(name) is { } plate) return Task.FromResult(plate);
        var folder = Folder();
        if (!Whitelist(folder).Contains(name) || name.Contains('/') || name.Contains('\\') || name.StartsWith('.')) throw new HttpError(404);
        var ext = System.IO.Path.GetExtension(name);
        var kind = Types.GetValueOrDefault(Py.Lower(ext));
        var root = System.IO.Path.GetFullPath(folder);
        var path = System.IO.Path.GetFullPath(System.IO.Path.Join(folder, name));
        var file = new FileInfo(path);
        if (file.LinkTarget != null) path = file.ResolveLinkTarget(true)!.FullName;
        if (kind == null || System.IO.Path.GetDirectoryName(path) != root.TrimEnd('/') || !File.Exists(path) || new FileInfo(path).Length > MaxFile) throw new HttpError(404);
        var reply = Reply.Bytes(File.ReadAllBytes(path), kind);
        reply.Set("X-Content-Type-Options", "nosniff");
        return Task.FromResult(reply);
    }

    public Task<Reply> Events(Req req)
    {
        if (Bus.Subs.Count >= MaxSubs) return Task.FromResult(Reply.Json(new Row { ["error"] = "too many viewers" }, 429));
        var reply = new Reply { ContentType = "text/event-stream" };
        reply.With("X-Accel-Buffering", "no");
        reply.Stream = (stream, ct) => Pump(stream, ct);
        return Task.FromResult(reply);
    }

    public async Task Pump(Stream stream, CancellationToken ct)
    {
        var sub = Bus.Subscribe();
        try
        {
            await stream.WriteAsync("retry: 2000\n\n"u8.ToArray(), ct);
            await stream.FlushAsync(ct);
            while (!sub.Dead || !sub.Empty)
            {
                Row? ev;
                if (!sub.TryTake(out ev))
                {
                    bool got;
                    try
                    {
                        got = await Dash.Platform.Clock.WaitFor(async c => await sub.Q.Reader.WaitToReadAsync(c), Beat, ct);
                    }
                    catch (PyTimeoutError)
                    {
                        await stream.WriteAsync(": beat\n\n"u8.ToArray(), ct);
                        await stream.FlushAsync(ct);
                        continue;
                    }
                    if (!got || !sub.TryTake(out ev)) continue;
                }
                if (ev == null) break;
                await stream.WriteAsync(Avatar.Sse(ev), ct);
                await stream.FlushAsync(ct);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            Bus.Drop(sub);
        }
    }

    public string LanUrl()
    {
        var config = Dash.Config;
        var host = E("AVATAR_LAN_HOST") is { Length: > 0 } h ? h : config.WebBind ?? "";
        if (host is "" or "0.0.0.0" or "::" or "127.0.0.1" or "localhost") host = "198.51.100.140";
        return Py.F("http://%s:%s%s/avatar?token=%s&transparent=1", host, config.WebPort, Dash.Base, Token());
    }

    public Task<Reply> Info(Req req)
    {
        var folder = Folder();
        return Task.FromResult(Dash.Answer(new Row
        {
            ["url"] = LanUrl(),
            ["preview"] = Dash.Base + "/avatar",
            ["fixed"] = E("WEB_AVATAR_TOKEN").Length > 0,
            ["dir"] = folder,
            ["problems"] = Avatar.Check(folder),
            ["viewers"] = (long)Bus.Subs.Count,
            ["mood"] = Bus.Mood,
            ["emotions"] = Avatar.Emotions.ToList(),
            ["moods"] = Avatar.Moods.ToList(),
        }));
    }

    public Task<Reply> Renew(Req req)
    {
        if (E("WEB_AVATAR_TOKEN").Length > 0) return Task.FromResult(Dash.Answer(new Row { ["error"] = "the token is fixed by WEB_AVATAR_TOKEN" }, 400));
        RenewToken();
        Bus.Close();
        return Task.FromResult(Dash.Answer(new Row { ["url"] = LanUrl() }));
    }

    public Task<Reply> Test(Req req)
    {
        var data = Dash.Body(req);
        var kind = Dash.Get(data, "kind");
        if (kind is not string k || !Tests.Contains(k)) return Task.FromResult(Dash.Answer(new Row { ["error"] = "kind must be one of " + string.Join(", ", Tests) }, 400));
        JsonObject ev;
        if (k == "speak")
        {
            var text = Py.Head(Py.Str(Dash.Get(data, "text") is { } t && Py.Truthy(t) ? t : "hey chat, this is me testing my face"), 300);
            var emotion = Dash.Get(data, "emotion") is string e && Avatar.Emotions.Contains(e) ? e : Avatar.Feel(text, Bus.Mood).Face;
            var n = Avatar.PlainLen(text);
            ev = new JsonObject
            {
                ["type"] = "speak",
                ["text_len"] = n,
                ["emotion"] = emotion,
                ["env"] = PyJson.FromPlain(Avatar.Guess(n)),
                ["start_ms"] = Avatar.NowMs() + 300,
            };
            var tag = Avatar.Feel(text).Tag;
            if (!string.IsNullOrEmpty(tag)) ev["tag"] = tag;
        }
        else
        {
            ev = new JsonObject
            {
                ["type"] = k,
                ["emotion"] = data["emotion"]?.DeepClone(),
                ["emoji"] = data["emoji"]?.DeepClone(),
                ["mood"] = data["mood"]?.DeepClone(),
                ["who"] = "ned",
            };
        }
        if (Avatar.Clean(ev) == null) return Task.FromResult(Dash.Answer(new Row { ["error"] = Py.F("bad %s", k) }, 400));
        var sent = Bus.Publish(ev);
        return Task.FromResult(Dash.Answer(new Row { ["sent"] = sent, ["viewers"] = (long)Bus.Subs.Count }));
    }

    public static Face Mount(Dash dash, Router app, IReadOnlyList<string> prefixes, AvatarBus? bus = null, IReadOnlyDictionary<string, string>? env = null, double beat = 15)
    {
        var face = new Face(dash, bus, env, beat);
        face.Mount(app, prefixes);
        return face;
    }
}
