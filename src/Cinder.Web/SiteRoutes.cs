using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed partial class SiteRoutes
{
    public const int BodyCap = 4096;
    static readonly HashSet<string> assets = ["site.css"];
    static readonly Dictionary<string, string> kinds = new() { [".css"] = "text/css; charset=utf-8" };

    readonly Router inner = new();
    readonly ActivityRoutes faces;
    static string? ui;

    public SiteRoutes(Site site, Func<string> folder)
    {
        Site = site;
        faces = new ActivityRoutes(site.Activity, folder, site.Platform);
        inner.Get("/", Landing);
        inner.Get("/robots.txt", Robots);
        inner.Get("/site/{name}", Asset);
        inner.Get("/face/{name}", Face);
        inner.Get("/auth/login", Login);
        inner.Get("/auth/callback", Callback);
        inner.Post("/auth/logout", Logout);
        inner.Get("/me", Me);
        inner.Post("/me/change", Change);
        inner.Get("/watch", WatchPage);
        inner.Get("/watch/", WatchPage);
        inner.Get("/watch/api/me", WatchMe);
        inner.Get("/watch/api/session", WatchSession);
        inner.Get("/watch/api/mine", WatchMine);
        inner.Post("/watch/api/start", WatchStart);
        inner.Post(WebWatch.QuietPath, WatchFrame);
        inner.Post("/watch/api/stop", WatchStop);
    }

    public Site Site { get; }

    public static string Ui
    {
        get => ui ?? System.IO.Path.Join(WebUi.Here, "site");
        set => ui = value;
    }

    static string Read(string name) => File.ReadAllText(System.IO.Path.Join(Ui, name));

    public bool OnHost(Req req)
    {
        var host = req.Header("Host");
        var colon = host.LastIndexOf(':');
        if (colon > 0 && !host.EndsWith(']')) host = host[..colon];
        return host.Equals(Site.Settings.Host, StringComparison.OrdinalIgnoreCase);
    }

    static string Ip(Req req) => req.Header("X-Real-IP") is { Length: > 0 and < 64 } ip ? ip : "?";

    static bool Api(Req req) => req.Path.StartsWith("/watch/api/", StringComparison.Ordinal) || req.Items.ContainsKey("api");

    public void Mount(Router app)
    {
        app.Middlewares.Insert(0, Gate);
        app.OnPrepare.Add(Headers);
        app.OnCleanup.Add(() =>
        {
            if (Site.Auth is IDisposable d) d.Dispose();
            return Task.CompletedTask;
        });
    }

    public async Task<Reply> Gate(Req req, WebHandler next)
    {
        if (!OnHost(req) || ActivityRoutes.Ours(req.Path)) return await next(req);
        req.Items["site"] = true;
        try
        {
            var route = inner.Find(req, out var allowed);
            if (route == null) throw new ActivityError(allowed.Count > 0 ? 405 : 404, allowed.Count > 0 ? "that page doesn't take that" : "nothing lives here");
            Site.Hit("ip:" + Ip(req), 300, 60);
            return await route.Handler(req);
        }
        catch (ActivityError err)
        {
            return Problem(req, err.Status, err.Message, err.Wait);
        }
        catch (Fail err)
        {
            return Problem(req, err.Status, err.PyStr);
        }
        catch (WatchError err)
        {
            return Problem(req, err.Status, err.Text);
        }
        catch (Exception err)
        {
            Site.Platform.Out.Print(Py.F("site: %s broke: %s", req.Path.Length > 40 ? req.Path[..40] : req.Path, err.GetType().Name));
            return Problem(req, 500, "something broke on her side, try again");
        }
    }

    Reply Problem(Req req, int status, string text, double wait = 0)
    {
        var reply = Api(req) ? Reply.Json(new Row { ["error"] = text }, status) : Html(Note("Hmm", Py.F("<p>%s</p><p><a class=\"btn\" href=\"/\">Back home</a></p>", WebUi.Escape(text))), status);
        if (wait > 0) reply.Set("Retry-After", ((long)Math.Ceiling(wait)).ToString());
        return reply;
    }

    public Task Headers(Req req, Reply reply)
    {
        if (!req.Items.ContainsKey("site")) return Task.CompletedTask;
        var nonce = req.Items.GetValueOrDefault("nonce") as string;
        var inline = !string.IsNullOrEmpty(nonce) ? Py.F(" 'nonce-%s'", nonce) : "";
        reply.Set("Content-Security-Policy", Py.F(
            "default-src 'none'; script-src 'self'%s; style-src 'self'%s; img-src 'self' data: blob:; media-src 'self' blob:; connect-src 'self'; " +
            "base-uri 'none'; form-action 'self'; frame-ancestors 'none'; object-src 'none'", inline, inline));
        reply.Set("X-Frame-Options", "DENY");
        reply.Set("X-Content-Type-Options", "nosniff");
        reply.Set("Referrer-Policy", "no-referrer");
        reply.Set("Cross-Origin-Opener-Policy", "same-origin");
        reply.Set("Cross-Origin-Resource-Policy", "same-origin");
        reply.Set("Permissions-Policy", "camera=(self), display-capture=(self), microphone=(), geolocation=(), payment=(), usb=()");
        reply.Set("Strict-Transport-Security", "max-age=31536000");
        var still = reply.Status == 200 && (req.Path.StartsWith("/site/", StringComparison.Ordinal) || req.Path.StartsWith("/face/", StringComparison.Ordinal));
        reply.Set("Cache-Control", !still ? "no-store" : req.Path.StartsWith("/face/", StringComparison.Ordinal) ? "public, max-age=86400" : "public, max-age=3600");
        if (req.Path != "/") reply.Set("X-Robots-Tag", "noindex, nofollow, noarchive");
        return Task.CompletedTask;
    }

    static Reply Html(string body, int status = 200) => Reply.Text(body, status, "text/html; charset=utf-8");

    static Reply Go(string to) => Reply.Text("", 303).With("Location", to);

    static string CookieLine(string name, string value, int age) => Py.F("%s=%s; Path=/; Max-Age=%d; HttpOnly; Secure; SameSite=Lax", name, value, age);

    string Note(string title, string main, SiteClaims? who = null) => Shell(title, "note", Py.F("<section class=\"card narrow\"><h1>%s</h1>%s</section>", WebUi.Escape(title), main), who);

    string Shell(string title, string kind, string main, SiteClaims? who)
    {
        string nav;
        if (who != null) nav = "<a href=\"/me\">Your page</a>";
        else if (Site.Enabled && Site.Auth.Ready) nav = "<a href=\"/auth/login\">Log in</a>";
        else nav = "";
        return Read("page.html").Replace("__TITLE__", WebUi.Escape(title)).Replace("__KIND__", kind).Replace("__NAV__", nav).Replace("__MAIN__", main);
    }

    SiteClaims? Who(Req req) => Site.Check(req.Cookies.GetValueOrDefault(Site.Session));

    async Task<(SiteClaims Claims, SiteMember Member)?> Member(Req req)
    {
        var c = Who(req);
        if (c == null) return null;
        Site.Hit("user:" + c.Uid, 600, 60);
        var m = await Site.Member(c.Uid);
        return m == null ? null : (c, m);
    }

    string Invite(string label = "Join her server") => Site.Settings.Invite.Length > 0
        ? Py.F("<a class=\"btn ghost\" href=\"%s\" rel=\"noopener noreferrer\" target=\"_blank\">%s</a>", WebUi.Escape(Site.Settings.Invite), label)
        : "";

    public Task<Reply> Landing(Req req)
    {
        var who = Who(req);
        string login;
        if (who != null) login = "<a class=\"btn\" href=\"/me\">Open your page</a>";
        else if (!Site.Enabled) login = "<p class=\"dim\">Logins are switched off right now.</p>";
        else if (!Site.Auth.Ready) login = "<p class=\"dim\">Logins open soon.</p>";
        else login = "<a class=\"btn\" href=\"/auth/login\">Log in with Discord</a>";
        var main = Read("landing.html").Replace("__LOGIN__", login).Replace("__INVITE__", Invite());
        var reply = Html(Shell("Cinder", "landing", main, who));
        return Task.FromResult(reply);
    }

    public Task<Reply> Robots(Req req) => Task.FromResult(Reply.Text("User-agent: *\nAllow: /$\nDisallow: /\n"));

    public Task<Reply> Asset(Req req)
    {
        var name = req.Match.GetValueOrDefault("name") ?? "";
        if (!assets.Contains(name)) throw new ActivityError(404, "nothing lives here");
        var path = System.IO.Path.Join(Ui, name);
        if (!File.Exists(path)) throw new ActivityError(404, "nothing lives here");
        return Task.FromResult(Reply.Bytes(File.ReadAllBytes(path), kinds[System.IO.Path.GetExtension(name)]));
    }

    public async Task<Reply> Face(Req req)
    {
        try
        {
            return await faces.Asset(req);
        }
        catch (Fail)
        {
            throw new ActivityError(404, "nothing lives here");
        }
    }

    public Task<Reply> Login(Req req)
    {
        var (url, cookie) = Site.Start(req, req.Query.GetValueOrDefault("next"));
        return Task.FromResult(Reply.Text("", 302).With("Location", url).With("Set-Cookie", CookieLine(Site.Pending, cookie, Site.LoginTtl)));
    }

    public async Task<Reply> Callback(Req req)
    {
        var (claims, next, name) = await Site.Callback(req);
        if (claims == null)
        {
            var main = Py.F("<p>Hey %s, you're logged in with Discord, but you're not in her server yet. Join first, then log in again.</p><p class=\"row\">%s<a class=\"btn\" href=\"/auth/login\">Try again</a></p>",
                WebUi.Escape(name), Invite());
            return Html(Note("Join the server first", main), 403).With("Set-Cookie", CookieLine(Site.Pending, "", 0));
        }
        Site.Memory.Usage.Add(Use.Web);
        return Go(next).With("Set-Cookie", CookieLine(Site.Pending, "", 0)).With("Set-Cookie", CookieLine(Site.Session, Site.Token(claims), Site.Ttl));
    }

    bool SameSite(Req req)
    {
        var fetch = req.Header("Sec-Fetch-Site");
        var origin = req.Header("Origin");
        if (fetch.Length > 0) return fetch == "same-origin";
        return origin.Length > 0 && origin.Equals(Site.Settings.Origin, StringComparison.OrdinalIgnoreCase);
    }

    Dictionary<string, string> Form(Req req)
    {
        if (req.Body.Length > BodyCap) throw new ActivityError(413, "that's too big");
        if (req.ContentType != "application/x-www-form-urlencoded") throw new ActivityError(415, "send the form");
        var form = new Dictionary<string, string>();
        foreach (var kv in Router.ParseQuery(Encoding.UTF8.GetString(req.Body))) form.TryAdd(kv.Key, kv.Value);
        return form;
    }

    SiteClaims Posted(Req req, Dictionary<string, string> form)
    {
        var c = Who(req) ?? throw new ActivityError(401, "your login ran out, log in again");
        if (!SameSite(req) || !Site.CsrfOk(c, form.GetValueOrDefault("csrf"))) throw new ActivityError(403, "that form is stale, reload the page and try again");
        return c;
    }

    public Task<Reply> Logout(Req req)
    {
        var c = Posted(req, Form(req));
        Site.Logout(c);
        return Task.FromResult(Go("/").With("Set-Cookie", CookieLine(Site.Session, "", 0)));
    }

    Reply Gone(SiteClaims? c) => Html(Note("Join the server first", Py.F("<p>You're not in her server right now, so your page is closed. Join (or rejoin), then log in again.</p><p class=\"row\">%s</p>", Invite())), 403)
        .With("Set-Cookie", CookieLine(Site.Session, "", 0));

    static string Yes(bool on, string yes, string no) => on ? Py.F("<span class=\"pill on\">%s</span>", yes) : Py.F("<span class=\"pill\">%s</span>", no);

    string Button(string csrf, string action, string label, bool danger = false, string? sure = null) =>
        Py.F("<form method=\"post\" action=\"/me/change\"><input type=\"hidden\" name=\"csrf\" value=\"%s\"><input type=\"hidden\" name=\"action\" value=\"%s\">%s<button class=\"btn%s\">%s</button></form>",
            csrf, action, sure == null ? "" : Py.F("<label class=\"check\"><input type=\"checkbox\" name=\"sure\" value=\"1\" required> %s</label>", sure), danger ? " danger" : " ghost", label);

    public async Task<Reply> Me(Req req)
    {
        var c = Who(req);
        if (c == null) return Go("/auth/login?next=/me");
        Site.Hit("user:" + c.Uid, 600, 60);
        var m = await Site.Member(c.Uid);
        if (m == null) return Gone(c);
        var st = Site.Standing(c, m);
        var csrf = Site.Csrf(c);
        var status = await Site.Activity.Status();
        var doing = status.Get("doing") as string ?? "";
        var mood = status.Get("mood") as string;
        var voice = status.Get("in_voice") is true;
        var her = new StringBuilder();
        her.Append(doing.Length > 0 ? Py.F("<p class=\"doing\">%s</p>", WebUi.Escape(doing)) : "<p class=\"doing dim\">no idea what she's up to, she's quiet right now</p>");
        her.Append("<p class=\"row\">");
        if (mood != null) her.Append(Py.F("<span class=\"pill\">mood: %s</span>", WebUi.Escape(mood)));
        her.Append(voice ? "<span class=\"pill on\">in voice</span>" : "<span class=\"pill\">not in voice</span>");
        her.Append("</p>");
        var answered = st.Get("answered") is true;
        var learning = st.Get("learning") is true;
        var dms = st.Get("dms") is true;
        var choices = new StringBuilder();
        if (!answered) choices.Append("<p>You haven't answered her Verify question yet. Hit <b>Verify</b> in the server's start channel first, then your choices show up here.</p>");
        else if (learning) choices.Append(Button(csrf, "optout", "Stop learning from me", true, "Yes, opt me out. This also deletes my stored messages."));
        else choices.Append(Button(csrf, "optin", "Let her learn from me"));
        choices.Append(dms ? Button(csrf, "dm_off", "Don't DM me") : Button(csrf, "dm_on", "She may DM me"));
        var watch = st.Get("watch") is true
            ? "<p>You can share your screen or camera with her.</p><p><a class=\"btn\" href=\"/watch\">Share your screen or camera</a></p>"
            : Py.F(Identity.Now.Fill("<p>Sharing isn't available for you right now. If ned says yes, send him this line to get on the list:</p><p><code>%s</code></p>"), WebUi.Escape(Site.ListName(c.Uid)));
        var main = Read("me.html")
            .Replace("__NAME__", WebUi.Escape(c.Name))
            .Replace("__HER__", her.ToString())
            .Replace("__STANDING__", string.Join("", Yes(answered, "verified", "not verified"), Yes(st.Get("crew") is true, "crew", "no crew role"), Yes(learning, "she learns from you", "she doesn't learn from you"), Yes(dms, "dms allowed", "no dms")))
            .Replace("__CHOICES__", choices.ToString())
            .Replace("__WATCH__", watch)
            .Replace("__FORGET__", Button(csrf, "forget", "Forget me", true, "Yes, delete my messages and her notes about me, and opt me out."))
            .Replace("__CSRF__", csrf);
        return Html(Shell("Your page", "me", main, c));
    }

    public async Task<Reply> Change(Req req)
    {
        var form = Form(req);
        var c = Posted(req, form);
        if (await Site.Member(c.Uid) == null) return Gone(c);
        var said = Site.Change(c, form.GetValueOrDefault("action") ?? "", form.GetValueOrDefault("sure") == "1");
        return Html(Note("Done", Py.F("<p>%s</p><p><a class=\"btn\" href=\"/me\">Back to your page</a></p>", WebUi.Escape(said)), c));
    }

    async Task<(SiteClaims Claims, SiteMember Member)> Watcher(Req req, bool listed = true)
    {
        var who = await Member(req) ?? throw new ActivityError(403, "log in with Discord first");
        if (Site.Live.Blocked(Site.ListName(who.Claims.Uid)) && !Site.Owner(who.Claims))
        {
            Site.Live.StopUser(Site.WatchName(who.Claims));
            if (listed) throw new ActivityError(403, "sharing isn't available for you right now");
        }
        if (listed && !Site.MayWatch(who.Claims)) throw new ActivityError(403, Site.Live.Open() ? "sharing isn't available for you right now" : "sharing is closed right now, ask the owner to add you to the list");
        return who;
    }

    void Ask(Req req, SiteClaims c)
    {
        if (!SameSite(req)) throw new ActivityError(403, "cross site");
        if (req.Header("X-Cinder-Ask") != "1" || req.ContentType != "application/json") throw new ActivityError(403, "bad request shape");
        if (!Site.CsrfOk(c, req.Header("X-Cinder-Csrf"))) throw new ActivityError(403, "csrf token missing or wrong, reload the page");
    }

    static JsonObject Json(Req req, int cap = BodyCap)
    {
        if (req.Body.Length > cap) throw new ActivityError(413, "that's too big");
        try
        {
            return Py.JsonLoads(new UTF8Encoding(false, true).GetString(req.Body.Length == 0 ? "{}"u8.ToArray() : req.Body)) as JsonObject ?? throw new ActivityError(400, "bad json");
        }
        catch (Exception e) when (e is ValueError or DecoderFallbackException)
        {
            throw new ActivityError(400, "bad json");
        }
    }

    public async Task<Reply> WatchPage(Req req)
    {
        var c = Who(req);
        if (c == null) return Go("/auth/login?next=/watch");
        if (await Site.Member(c.Uid) == null) return Gone(c);
        var nonce = Site.Platform.Secrets.TokenUrlSafe(18);
        req.Items["nonce"] = nonce;
        var (body, css, js) = WebWatch.PageParts();
        body = body.Replace("__CSS__", css).Replace("__JS__", js).Replace("__NONCE__", nonce).Replace("__BASE__", "/watch").Replace("__CSRF__", Site.Csrf(c));
        return Html(body);
    }

    public async Task<Reply> WatchMe(Req req)
    {
        var (c, _) = await Watcher(req, false);
        var live = Site.Live;
        return Reply.Json(WebJson.Tidy(new Row
        {
            ["user"] = c.Name, ["allowed"] = Site.MayWatch(c), ["on"] = live.On(), ["open"] = live.Open(), ["vision"] = live.Vision != null,
            ["idle"] = live.Idle, ["limit_minutes"] = Py.Round(live.Hard / 60),
            ["frame_gap"] = Sharing.FrameGap, ["max_side"] = 768L, ["quality"] = 0.6, ["max_bytes"] = (long)Sharing.MaxFrame,
        }));
    }

    public async Task<Reply> WatchSession(Req req)
    {
        var (c, _) = await Watcher(req, false);
        return Reply.Json(new Row { ["csrf"] = Site.Csrf(c) });
    }

    public async Task<Reply> WatchMine(Req req)
    {
        var (c, _) = await Watcher(req);
        return Reply.Json(WebJson.Tidy(Site.Live.Mine(req.Query.GetValueOrDefault("sid", ""), Site.WatchName(c))));
    }

    public async Task<Reply> WatchStart(Req req)
    {
        var (c, _) = await Watcher(req);
        Ask(req, c);
        var data = Json(req);
        var kind = Dash.Get(data, "kind");
        var (s, token) = Site.Live.Start(Site.WatchName(c), Py.Truthy(kind) ? Py.Str(kind) : "", Dash.Get(data, "consent"), true, Site.ListName(c.Uid));
        Site.Platform.Out.Print(Py.F("site: %s started sharing their %s", c.Name, s.Kind));
        return Reply.Json(new Row { ["sid"] = s.Sid, ["token"] = token, ["kind"] = s.Kind });
    }

    public async Task<Reply> WatchFrame(Req req)
    {
        var (c, _) = await Watcher(req);
        Ask(req, c);
        var data = Json(req, WebWatch.Cap);
        byte[] image;
        try
        {
            var frame = Dash.Get(data, "frame");
            image = WebWatch.B64(Py.Truthy(frame) ? Py.Str(frame) : "");
        }
        catch (Exception e) when (e is ValueError or FormatException)
        {
            throw new ActivityError(400, "bad frame");
        }
        var sid = Dash.Get(data, "sid");
        var s = Site.Live.Accept(Py.Truthy(sid) ? Py.Str(sid) : "", Site.WatchName(c), req.Header("X-Watch-Token", ""), image);
        return Reply.Json(new Row { ["ok"] = true, ["frames"] = (long)s.Count, ["seeing"] = s.Lines.Count > 0 ? s.Lines.Last().Text : "" });
    }

    public async Task<Reply> WatchStop(Req req)
    {
        var (c, _) = await Watcher(req, false);
        Ask(req, c);
        var data = Json(req);
        var sid = Dash.Get(data, "sid");
        try
        {
            var s = Site.Live.Find(Py.Truthy(sid) ? Py.Str(sid) : "", Site.WatchName(c));
            Site.Live.Drop(s.Sid);
            return Reply.Json(new Row { ["ok"] = true, ["stopped"] = 1L });
        }
        catch (WatchError)
        {
            return Reply.Json(new Row { ["ok"] = true, ["stopped"] = 0L });
        }
    }

    public static SiteRoutes Mount(Router app, Site site, Func<string> folder)
    {
        var routes = new SiteRoutes(site, folder);
        routes.Mount(app);
        return routes;
    }
}

public sealed class SiteAdmin(Dash dash, Site site)
{
    public static Site Mount(Dash dash, Router app, IReadOnlyList<string> prefixes, Site site)
    {
        new SiteAdmin(dash, site).Mount(app, prefixes);
        return site;
    }

    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/api/site", Board, this, "board");
            app.Post(prefix + "/api/site/enabled", Enabled, this, "enabled");
            app.Post(prefix + "/api/site/kill", Kill, this, "kill");
        }
    }

    public Task<Reply> Board(Req req) => Task.FromResult(dash.Answer(site.Board()));

    public Task<Reply> Enabled(Req req)
    {
        site.SetEnabled(Dash.Flag(dash.Body(req), "on"));
        return Task.FromResult(dash.Answer(site.Board()));
    }

    public Task<Reply> Kill(Req req)
    {
        dash.Body(req);
        var row = site.Board();
        row["stopped"] = (long)site.Kill();
        return Task.FromResult(dash.Answer(row));
    }
}
