using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class ActivityRoutes
{
    public const string Prefix = "/activity";
    public const int BodyCap = 4096;
    public const double Tick = 2.0;
    public const double Beat = 15.0;
    public const string Ancestors = "https://discord.com https://*.discord.com https://*.discordsays.com";
    static readonly string[] pageFiles = ["activity.html", "activity.css", "avatar-core.js", "avatar.js", "activity.js"];

    static readonly System.Text.RegularExpressions.Regex SocketHost = new(@"^[A-Za-z0-9.-]+(:\d{1,5})?$");

    readonly Func<string> folder;
    (string, long)? seen;
    HashSet<string> allowed = ["atlas.json"];

    public ActivityRoutes(Activity act, Func<string> folder, Platform platform)
    {
        Act = act;
        this.folder = folder;
        Platform = platform;
    }

    public Activity Act { get; }
    public Platform Platform { get; }

    public static bool Ours(string path) => path == Prefix || path.StartsWith(Prefix + "/", StringComparison.Ordinal);

    static bool Guarded(string path) => path.StartsWith(Prefix + "/api/", StringComparison.Ordinal) && path != Prefix + "/api/token";

    static Reply Problem(int status, string text, double wait = 0)
    {
        var reply = Reply.Json(new Row { ["error"] = text }, status);
        if (wait > 0) reply.Set("Retry-After", ((long)Math.Ceiling(wait)).ToString());
        return reply;
    }

    public void Mount(Router app)
    {
        app.Get(Prefix, Page, this, "page");
        app.Get(Prefix + "/", Page, this, "page");
        app.Get(Prefix + "/selftest", Selftest, this, "selftest");
        app.Get(Prefix + "/sdk.js", Sdk, this, "sdk");
        app.Post(Prefix + "/api/token", Token, this, "token");
        app.Post(Prefix + "/api/refresh", Refresh, this, "refresh");
        app.Get(Prefix + "/api/status", Status, this, "status");
        app.Get(Prefix + "/api/events", Events, this, "events");
        app.Get(Prefix + "/api/frame", Frame, this, "frame");
        app.Get(Prefix + "/api/face/{name}", Asset, this, "asset");
        app.Post(Prefix + "/api/touch", Poke, this, "touch");
        app.Get(Prefix + "/api/roblox", Asks, this, "asks");
        app.Post(Prefix + "/api/roblox/answer", AskAnswer, this, "ask_answer");
        app.Middlewares.Insert(0, Gate);
        app.OnPrepare.Add(Headers);
        app.OnCleanup.Add(Close);
    }

    public Task Close()
    {
        Act.Relay.Close();
        Act.Video?.Dispose();
        if (Act.Auth is IDisposable d) d.Dispose();
        return Task.CompletedTask;
    }

    public async Task<Reply> Gate(Req req, WebHandler next)
    {
        if (!Ours(req.Path)) return await next(req);
        var route = req.Route;
        if (route == null || !ReferenceEquals(route.Owner, this))
        {
            var methods = route == null && new[] { "GET", "POST" }.Any(m => m != req.Method && Probe(req, m));
            return Problem(methods ? 405 : 404, methods ? "method not allowed" : "not here");
        }
        try
        {
            if (Guarded(req.Path))
            {
                var claims = Act.Check(req.Header("Authorization"));
                req.Items["claims"] = claims;
                Act.Touch(claims);
            }
            return await route.Handler(req);
        }
        catch (ActivityError err)
        {
            return Problem(err.Status, err.Message, err.Wait);
        }
        catch (Fail err)
        {
            return Problem(err.Status, err.Message);
        }
    }

    bool Probe(Req req, string method)
    {
        var probe = Router.Request(method, req.Path);
        return Routes?.Find(probe, out _) is { } r && ReferenceEquals(r.Owner, this);
    }

    Router? Routes { get; set; }

    public Task Headers(Req req, Reply reply)
    {
        if (!Ours(req.Path)) return Task.CompletedTask;
        var nonce = req.Items.GetValueOrDefault("nonce") as string;
        var script = !string.IsNullOrEmpty(nonce) ? Py.F("'self' 'nonce-%s'", nonce) : "'self'";
        var style = !string.IsNullOrEmpty(nonce) ? Py.F("'nonce-%s'", nonce) : "'none'";
        var selftest = req.Path == Prefix + "/selftest";
        var host = req.Header("Host");
        var sockets = host.Length > 0 && host.Length < 120 && SocketHost.IsMatch(host) ? Py.F(" wss://%s ws://%s", host, host) : "";
        reply.Set("Content-Security-Policy", Py.F(
            "default-src 'none'; script-src %s; style-src %s; img-src 'self' data: blob:; connect-src 'self'%s; %s" +
            "base-uri 'none'; form-action 'none'; object-src 'none'; frame-ancestors %s%s", script, style, sockets,
            selftest ? "frame-src 'self'; " : "", selftest ? "'self' " : "", Ancestors));
        reply.Headers.RemoveAll(h => h.Name.Equals("X-Frame-Options", StringComparison.OrdinalIgnoreCase));
        reply.Set("X-Content-Type-Options", "nosniff");
        reply.Set("Referrer-Policy", "no-referrer");
        reply.Set("Cache-Control", "no-store");
        return Task.CompletedTask;
    }

    Reply Render(Req req, bool test)
    {
        var nonce = Platform.Secrets.TokenUrlSafe(18);
        req.Items["nonce"] = nonce;
        var parts = pageFiles.Select(WebUi.Read).ToArray();
        var body = parts[0].Replace("__SCENE__", SceneRoutes.Script()).Replace("__CSS__", parts[1]).Replace("__CORE__", parts[2]).Replace("__AVATAR__", parts[3]).Replace("__JS__", parts[4])
            .Replace("__NONCE__", nonce).Replace("__CLIENT__", WebUi.Escape(Act.ClientId()))
            .Replace("__TEST__", test ? "1" : "0").Replace("__DEV__", Act.Dev ? "1" : "0");
        return Reply.Text(body, 200, "text/html; charset=utf-8");
    }

    public Task<Reply> Page(Req req) => Task.FromResult(Render(req, false));

    public Task<Reply> Selftest(Req req) => Task.FromResult(Render(req, true));

    public Task<Reply> Sdk(Req req)
    {
        var path = System.IO.Path.Join(WebUi.Here, "vendor", "discord-sdk.js");
        if (!File.Exists(path)) throw new Fail(404, "sdk not built");
        return Task.FromResult(Reply.Bytes(File.ReadAllBytes(path), "text/javascript; charset=utf-8"));
    }

    static JsonObject Body(Req req)
    {
        if (req.ContentType != "application/json") throw new Fail(415, "send json");
        if (req.Body.Length > BodyCap) throw new Fail(413, "too big");
        try
        {
            return JsonNode.Parse(req.Body.Length == 0 ? "{}"u8.ToArray() : req.Body) as JsonObject ?? throw new Fail(400, "bad json");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new Fail(400, "bad json");
        }
    }

    static Claims Who(Req req) => (Claims)req.Items["claims"]!;

    public Task<Reply> Poke(Req req)
    {
        var data = Body(req);
        var a = data["a"] is JsonValue av && av.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;
        var claims = Who(req);
        var why = Touches.Poke(claims.Name, data["part"] is JsonValue pv && pv.TryGetValue<string>(out var p) ? p : null, data["kind"] is JsonValue kv && kv.TryGetValue<string>(out var k) ? k : null, a, Act.Relay.Bus, "uid:" + claims.Uid);
        return Task.FromResult(why switch
        {
            null => Reply.Json(new Row { ["ok"] = true }),
            "off" => Problem(403, "off"),
            "slow" => Problem(429, "slow down", 1),
            _ => Problem(400, "not a part you can touch"),
        });
    }

    public async Task<Reply> Asks(Req req)
    {
        var claims = Who(req);
        if (!Act.IsOwner(claims)) return Problem(403, Identity.Now.Fill("only ned can see that"));
        return Reply.Json(new Row { ["asks"] = await Act.Asks(claims) });
    }

    public async Task<Reply> AskAnswer(Req req)
    {
        var data = Body(req);
        var claims = Who(req);
        if (!Act.IsOwner(claims)) return Problem(403, Identity.Now.Fill("only ned can answer that"));
        string Text(string k) => data[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var said = await Act.Answer(claims, Text("id"), Text("decision"));
        return Reply.Json(new Row { ["ok"] = true, ["text"] = said, ["asks"] = await Act.Asks(claims) });
    }

    public async Task<Reply> Token(Req req)
    {
        var data = Body(req);
        var code = data["code"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        return Reply.Json(await Act.Login(code));
    }

    public async Task<Reply> Refresh(Req req)
    {
        Body(req);
        return Reply.Json(await Act.Refresh(Who(req)));
    }

    public async Task<Reply> Status(Req req)
    {
        var row = new Row(await Act.Status()) { ["now"] = (long)Math.Floor(Platform.Clock.Time() * 1000) };
        return Reply.Json(row);
    }

    public async Task<Reply> Frame(Req req)
    {
        var (state, jpeg) = await Act.Frame(Who(req));
        if (jpeg == null) return Reply.Json(new Row { ["state"] = state });
        return Reply.Bytes(jpeg, "image/jpeg").With("X-Stage", "live");
    }

    HashSet<string> Whitelist(string dir)
    {
        var path = System.IO.Path.Join(dir, "atlas.json");
        var info = new FileInfo(path);
        if (!info.Exists) return ["atlas.json"];
        var stamp = (path, info.LastWriteTimeUtc.Ticks);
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
        var dir = folder();
        if (name.Contains('/') || name.Contains('\\') || name.StartsWith('.') || !Whitelist(dir).Contains(name)) throw new Fail(404, "not here");
        var kind = Face.Types.GetValueOrDefault(System.IO.Path.GetExtension(name).ToLowerInvariant());
        var root = System.IO.Path.GetFullPath(dir).TrimEnd('/');
        var path = System.IO.Path.GetFullPath(System.IO.Path.Join(dir, name));
        var file = new FileInfo(path);
        if (file.LinkTarget != null) path = file.ResolveLinkTarget(true)!.FullName;
        if (kind == null || System.IO.Path.GetDirectoryName(path) != root || !File.Exists(path) || new FileInfo(path).Length > Face.MaxFile) throw new Fail(404, "not here");
        return Task.FromResult(Reply.Bytes(File.ReadAllBytes(path), kind));
    }

    static byte[] Named(string kind, object data) => Encoding.UTF8.GetBytes("event: " + kind + "\ndata: " + PyJson.Dumps((JsonNode)PyJson.FromPlain(data)!, JsonStyle.Compact) + "\n\n");

    public Task<Reply> Events(Req req)
    {
        var claims = Who(req);
        var v = Act.Open(claims);
        var reply = new Reply { ContentType = "text/event-stream" };
        reply.With("X-Accel-Buffering", "no");
        reply.Stream = (stream, ct) => Pump(stream, claims, v, ct);
        return Task.FromResult(reply);
    }

    public async Task Pump(Stream stream, Claims claims, AvatarSub v, CancellationToken ct)
    {
        var clock = Platform.Clock;
        try
        {
            await Write(stream, "retry: 3000\n\n"u8.ToArray(), ct);
            await Write(stream, Named("hello", new Row { ["now"] = (long)Math.Floor(clock.Time() * 1000), ["exp"] = claims.Exp, ["name"] = claims.Name }), ct);
            string? last = null;
            string? lastAsk = null;
            var quiet = clock.Monotonic();
            while (!v.Dead && Act.StillGood(claims) && !ct.IsCancellationRequested)
            {
                if (Act.IsOwner(claims))
                {
                    var asks = await Act.Asks(claims);
                    var key = string.Join(",", asks.Select(a => a["id"]));
                    if (key != lastAsk)
                    {
                        await Write(stream, Named("asks", new Row { ["asks"] = asks }), ct);
                        lastAsk = key;
                        quiet = clock.Monotonic();
                    }
                }
                var snap = await Act.Status();
                var text = PyJson.Dumps((JsonNode)PyJson.FromPlain(snap)!, JsonStyle.Compact);
                if (text != last)
                {
                    await Write(stream, Named("status", snap), ct);
                    last = text;
                }
                Act.Relay.Drain();
                if (!v.Empty)
                {
                    var ev = v.Take();
                    if (ev == null) break;
                    await Write(stream, Avatar.Sse(ev), ct);
                    quiet = clock.Monotonic();
                    continue;
                }
                var tap = Act.Relay.Tap;
                try
                {
                    if (tap == null) await clock.Sleep(Tick, ct);
                    else await clock.WaitFor(async c => await tap.Q.Reader.WaitToReadAsync(c), Tick, ct);
                }
                catch (PyTimeoutError)
                {
                }
                if (v.Empty && clock.Monotonic() - quiet >= Beat)
                {
                    await Write(stream, ": beat\n\n"u8.ToArray(), ct);
                    quiet = clock.Monotonic();
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            Act.Close(claims, v);
        }
    }

    static async Task Write(Stream stream, byte[] data, CancellationToken ct)
    {
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }

    public static ActivityRoutes Mount(Router app, Activity act, Func<string> folder, Platform platform)
    {
        var routes = new ActivityRoutes(act, folder, platform) { Routes = app };
        routes.Mount(app);
        return routes;
    }
}

public sealed class ActivityAdmin(Dash dash, Activity act)
{
    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/api/activity", Board, this, "board");
            app.Post(prefix + "/api/activity/live", Live, this, "live");
            app.Post(prefix + "/api/activity/screen", Screen, this, "screen");
            app.Post(prefix + "/api/activity/enabled", Enabled, this, "enabled");
            app.Post(prefix + "/api/activity/kill", Kill, this, "kill");
        }
    }

    public Task<Reply> Board(Req req) => Task.FromResult(dash.Answer(act.Board()));

    public Task<Reply> Live(Req req)
    {
        var said = act.SetLive(Dash.Flag(dash.Body(req), "on"));
        var row = act.Board();
        row["said"] = said;
        return Task.FromResult(dash.Answer(row));
    }

    public Task<Reply> Screen(Req req)
    {
        act.SetScreen(Dash.Flag(dash.Body(req), "on"));
        return Task.FromResult(dash.Answer(act.Board()));
    }

    public Task<Reply> Enabled(Req req)
    {
        act.SetEnabled(Dash.Flag(dash.Body(req), "on"));
        return Task.FromResult(dash.Answer(act.Board()));
    }

    public Task<Reply> Kill(Req req)
    {
        dash.Body(req);
        act.Kill();
        return Task.FromResult(dash.Answer(act.Board()));
    }
}
