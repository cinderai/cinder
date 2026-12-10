using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public static class WebWatch
{
    public const int Cap = Sharing.MaxFrame * 4 / 3 + 2048;
    public const string QuietPath = "/watch/api/frame";
    static readonly PyRegex b64 = Py.Re(@"^[A-Za-z0-9+/]*={0,2}$");

    public static (string Html, string Css, string Js) PageParts() => (WebUi.Read("watch.html"), WebUi.Read("watch.css"), WebUi.Read("watch.js"));

    public static string SelftestPart() => WebUi.Read("watch-selftest.html");

    public static string UserOf(Req request)
    {
        var user = Sharing.Norm(request.Headers.GetValueOrDefault("Remote-User"));
        if (user.Length == 0) throw new Fail(403, "log in through the gate first");
        return user;
    }

    public static byte[] ReadCapped(Req request, int cap)
    {
        if (request.Body.Length > cap) throw new Fail(413, "too big");
        return request.Body;
    }

    public static byte[] B64(string text)
    {
        if (text.Length % 4 != 0 || b64.Match(text) == null) throw new ValueError("bad base64");
        return Convert.FromBase64String(text);
    }

    public static Fail Fail(WatchError err) => new(err.Status, err.Text);

    public static Watch Mount(Dash dash, Router app, IReadOnlyList<string> prefixes, Watch? live = null, string? owner = null)
    {
        live ??= Sharing.Live;
        if (live.Memory == null) live.Attach(dash.Memory);
        var quiet = dash.Quiet;
        dash.Quiet = req => req.Path.EndsWith(QuietPath, StringComparison.Ordinal) || quiet?.Invoke(req) == true;
        new WatchPublic(dash, live, owner).Mount(app, prefixes);
        new WatchAdmin(dash, live).Mount(app, prefixes);
        return live;
    }
}

public sealed class WatchPublic(Dash dash, Watch live, string? owner = null) : IOpenUsers
{
    public bool OpenUsers => true;

    public bool Owner(Req request) => Sharing.Norm(request.Headers.GetValueOrDefault("Remote-User")) == (!string.IsNullOrEmpty(owner) ? owner : Owners.OwnerName());

    public string Who(Req request)
    {
        var user = WebWatch.UserOf(request);
        if (!live.May(user, Owner(request))) throw new Fail(403, "you're not on the watch list, ask the owner to add you");
        return user;
    }

    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/watch", Page, this, "page");
            app.Get(prefix + "/watch/", Page, this, "page");
            app.Get(prefix + "/watch/selftest", Selftest, this, "selftest");
            app.Get(prefix + "/watch/api/me", Me, this, "me");
            app.Get(prefix + "/watch/api/mine", Mine, this, "mine");
            app.Get(prefix + "/watch/api/session", Session, this, "session");
            app.Post(prefix + "/watch/api/start", Start, this, "start");
            app.Post(prefix + WebWatch.QuietPath, Frame, this, "frame");
            app.Post(prefix + "/watch/api/stop", Stop, this, "stop");
        }
    }

    public Task<Reply> Page(Req request)
    {
        try
        {
            WebWatch.UserOf(request);
        }
        catch (Fail err)
        {
            return Task.FromResult(Reply.Text(Py.F("<!doctype html><title>Cinder watch</title><p>%s</p>", WebUi.Escape(err.PyStr)), err.Status, "text/html; charset=utf-8"));
        }
        var nonce = dash.Platform.Secrets.TokenUrlSafe(18);
        request.Items["nonce"] = nonce;
        var token = dash.Mint();
        var (body, css, js) = WebWatch.PageParts();
        var @base = WebUi.Escape(dash.Base + "/watch");
        body = body.Replace("__CSS__", css).Replace("__JS__", js).Replace("__NONCE__", nonce).Replace("__BASE__", @base).Replace("__CSRF__", token);
        var reply = Reply.Text(body, 200, "text/html; charset=utf-8");
        dash.SetCookie(request, reply, token);
        return Task.FromResult(reply);
    }

    public Task<Reply> Selftest(Req request)
    {
        Who(request);
        var nonce = dash.Platform.Secrets.TokenUrlSafe(18);
        request.Items["nonce"] = nonce;
        var token = dash.Mint();
        var @base = WebUi.Escape(dash.Base + "/watch");
        var body = WebWatch.SelftestPart().Replace("__NONCE__", nonce).Replace("__BASE__", @base).Replace("__CSRF__", token);
        var reply = Reply.Text(body, 200, "text/html; charset=utf-8");
        dash.SetCookie(request, reply, token);
        return Task.FromResult(reply);
    }

    public Task<Reply> Me(Req request)
    {
        var user = WebWatch.UserOf(request);
        var allowed = live.May(user, Owner(request));
        return Task.FromResult(dash.Answer(new Row
        {
            ["user"] = user, ["allowed"] = allowed, ["on"] = live.On(), ["vision"] = live.Vision != null,
            ["idle"] = live.Idle, ["limit_minutes"] = Py.Round(live.Hard / 60),
            ["frame_gap"] = Sharing.FrameGap, ["max_side"] = 768L, ["quality"] = 0.6, ["max_bytes"] = (long)Sharing.MaxFrame,
        }));
    }

    public Task<Reply> Session(Req request)
    {
        WebWatch.UserOf(request);
        var token = dash.Mint();
        var reply = dash.Answer(new Row { ["csrf"] = token });
        dash.SetCookie(request, reply, token);
        return Task.FromResult(reply);
    }

    public Task<Reply> Mine(Req request)
    {
        var user = Who(request);
        try
        {
            return Task.FromResult(dash.Answer(live.Mine(request.Query.GetValueOrDefault("sid", ""), user)));
        }
        catch (WatchError err)
        {
            throw WebWatch.Fail(err);
        }
    }

    public Task<Reply> Start(Req request)
    {
        var user = Who(request);
        var data = dash.Body(request);
        WatchSession s;
        string token;
        try
        {
            var kind = Dash.Get(data, "kind");
            (s, token) = live.Start(user, Py.Truthy(kind) ? Py.Str(kind) : "", Dash.Get(data, "consent"), Owner(request));
        }
        catch (WatchError err)
        {
            throw WebWatch.Fail(err);
        }
        return Task.FromResult(dash.Answer(new Row { ["sid"] = s.Sid, ["token"] = token, ["kind"] = s.Kind }));
    }

    public Task<Reply> Frame(Req request)
    {
        var user = Who(request);
        var raw = WebWatch.ReadCapped(request, WebWatch.Cap);
        JsonObject data;
        byte[] image;
        try
        {
            var text = new System.Text.UTF8Encoding(false, true).GetString(raw);
            data = Py.JsonLoads(text) as JsonObject ?? throw new ValueError("not an object");
            var frame = Dash.Get(data, "frame");
            image = WebWatch.B64(Py.Truthy(frame) ? Py.Str(frame) : "");
        }
        catch (Exception e) when (e is ValueError or FormatException or System.Text.DecoderFallbackException)
        {
            throw new Fail(400, "bad frame");
        }
        WatchSession s;
        try
        {
            var sid = Dash.Get(data, "sid");
            s = live.Accept(Py.Truthy(sid) ? Py.Str(sid) : "", user, request.Header("X-Watch-Token", ""), image);
        }
        catch (WatchError err)
        {
            throw WebWatch.Fail(err);
        }
        return Task.FromResult(dash.Answer(new Row { ["ok"] = true, ["frames"] = s.Count, ["seeing"] = s.Lines.Count > 0 ? s.Lines.Last().Text : "" }));
    }

    public Task<Reply> Stop(Req request)
    {
        var user = WebWatch.UserOf(request);
        var data = dash.Body(request);
        WatchSession s;
        try
        {
            var sid = Dash.Get(data, "sid");
            s = live.Find(Py.Truthy(sid) ? Py.Str(sid) : "", user);
        }
        catch (WatchError)
        {
            return Task.FromResult(dash.Answer(new Row { ["ok"] = true, ["stopped"] = 0L }));
        }
        live.Drop(s.Sid);
        return Task.FromResult(dash.Answer(new Row { ["ok"] = true, ["stopped"] = 1L }));
    }
}

public sealed class WatchAdmin(Dash dash, Watch live)
{
    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/api/watch", Board, this, "board");
            app.Post(prefix + "/api/watch/stop_all", StopAll, this, "stop_all");
            app.Post(prefix + "/api/watch/toggle", Toggle, this, "toggle");
            app.Post(prefix + "/api/watch/allow", Allow, this, "allow");
            app.Post(prefix + "/api/watch/open", Open, this, "open");
            app.Post(prefix + "/api/watch/block", Block, this, "block");
        }
    }

    public Task<Reply> Board(Req request)
    {
        var board = live.Board();
        board["eyes"] = Eyes.Current?.Status() is { } eyes ? PyJson.ToPlain(eyes) : new Row { ["active"] = false };
        return Task.FromResult(dash.Answer(board));
    }

    public Task<Reply> StopAll(Req request)
    {
        dash.Body(request);
        return Task.FromResult(dash.Answer(new Row { ["ok"] = true, ["stopped"] = (long)live.StopAll() }));
    }

    public Task<Reply> Toggle(Req request)
    {
        var data = dash.Body(request);
        live.SetOn(Dash.Flag(data, "on"));
        return Task.FromResult(dash.Answer(live.Board()));
    }

    public Task<Reply> Open(Req request)
    {
        var data = dash.Body(request);
        live.SetOpen(Dash.Flag(data, "open"));
        return Task.FromResult(dash.Answer(live.Board()));
    }

    public Task<Reply> Block(Req request)
    {
        var data = dash.Body(request);
        var action = Dash.Get(data, "action");
        if (action is not ("add" or "remove")) throw new Fail(400, "action must be add or remove");
        try
        {
            live.Block(Dash.Get(data, "name"), action is "add");
        }
        catch (WatchError err)
        {
            throw WebWatch.Fail(err);
        }
        return Task.FromResult(dash.Answer(live.Board()));
    }

    public Task<Reply> Allow(Req request)
    {
        var data = dash.Body(request);
        var action = Dash.Get(data, "action");
        if (action is not ("add" or "remove")) throw new Fail(400, "action must be add or remove");
        try
        {
            live.Edit(Dash.Get(data, "name"), action is "add");
        }
        catch (WatchError err)
        {
            throw WebWatch.Fail(err);
        }
        return Task.FromResult(dash.Answer(live.Board()));
    }
}
