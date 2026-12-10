using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class SiteTests : IDisposable
{
    const string Host = "cinder.example.com";
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly Memory memory = new(":memory:");
    readonly CaptureOutput output = new();
    double now = 1767225600.0;
    double mono = 1000.0;

    public SiteTests()
    {
        Avatar.Bus = bus;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Join(dir.FullName, "Cinder.sln"))) dir = dir.Parent;
        SiteRoutes.Ui = Path.Join(dir!.FullName, "ui", "site");
    }

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        memory.Dispose();
    }

    sealed class FakeSite : ISiteAuth
    {
        public bool Ready { get; set; } = true;
        public string ClientId => "1500000000000000116";
        public Dictionary<string, SiteMember> Members { get; } = new() { ["42"] = new SiteMember("mia nick", ["777"]) };
        public List<string?> Verifiers { get; } = new();
        public int Checks;

        public Task<string> Exchange(string code, string? verifier)
        {
            Verifiers.Add(verifier);
            if (code != "good-code") throw new ActivityError(401, "discord didn't accept that login, try again");
            return Task.FromResult("access");
        }

        public Task<DiscordUser> Me(string access) => Task.FromResult(new DiscordUser("42", "mia_x", "Mia"));

        public Task<SiteMember?> Member(string uid)
        {
            Checks++;
            return Task.FromResult(Members.GetValueOrDefault(uid));
        }

        public Task<JsonNode?> Bot(string path) => Task.FromResult<JsonNode?>(null);
    }

    sealed class World(SiteTests t, Site site, Dash dash, LocalClient client, FakeSite auth, Watch watch)
    {
        public Site Site => site;
        public Dash Dash => dash;
        public LocalClient C => client;
        public FakeSite Auth => auth;
        public Watch Watch => watch;

        public Dictionary<string, string> H(Dictionary<string, string>? more = null)
        {
            var h = new Dictionary<string, string> { ["Host"] = Host, ["X-Real-IP"] = "203.0.113.9" };
            foreach (var kv in more ?? []) h[kv.Key] = kv.Value;
            return h;
        }

        public string State(Answered login) => Router.ParseQuery(new Uri(login.Header("Location")!).Query).First(kv => kv.Key == "state").Value;

        public async Task<Answered> LogIn(string next = "")
        {
            var login = await client.Get("/auth/login" + next, H());
            Assert.Equal(302, login.Status);
            return await client.Get("/auth/callback?code=good-code&state=" + State(login), H());
        }

        public string Csrf() => site.Csrf(site.Check(client.Cookies[Site.Session])!);

        public Task<Answered> Form(string path, string body, Dictionary<string, string>? more = null)
        {
            var h = H(new() { ["Content-Type"] = "application/x-www-form-urlencoded", ["Sec-Fetch-Site"] = "same-origin" });
            foreach (var kv in more ?? []) h[kv.Key] = kv.Value;
            return client.Request("POST", path, h, Encoding.UTF8.GetBytes(body));
        }

        public Task<Answered> Api(string path, object body, string? csrf = null) =>
            client.Post(path, body, H(new() { ["X-Cinder-Ask"] = "1", ["Sec-Fetch-Site"] = "same-origin", ["X-Cinder-Csrf"] = csrf ?? Csrf() }));
    }

    T Run<T>(Func<World, Task<T>> fn, Dictionary<string, string>? env = null, FakeSite? auth = null)
    {
        auth ??= new FakeSite();
        env ??= new Dictionary<string, string>();
        var plat = Platform(output);
        var d = Dash(memory, platform: plat);
        var act = new Activity(memory, Config(), plat, d.Client, doing: () => Task.FromResult("napping on the radiator"), env: env, clock: () => now, mono: () => mono);
        var watch = new Watch(() => now, output: output);
        watch.Attach(memory);
        var site = new Site(memory, Config(), plat, act, auth, env, () => now, () => mono, watch, d.Client);
        var app = WebApp.BuildApp(d, env, act, site);
        var c = new LocalClient(app) { RunStartup = false, KeepCookies = true };
        try
        {
            return fn(new World(this, site, d, c, auth, watch)).GetAwaiter().GetResult();
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Landing_is_on_the_site_host_only_and_the_dashboard_is_closed_there()
    {
        Run(async w =>
        {
            var page = await w.C.Get("/", w.H());
            Assert.Equal(200, page.Status);
            Assert.Contains("hey, i'm Cinder", page.Text);
            Assert.Contains("Log in with Discord", page.Text);
            Assert.DoesNotContain("Join her server", page.Text);
            var csp = page.Header("Content-Security-Policy")!;
            Assert.Contains("form-action 'self'", csp);
            Assert.Contains("frame-ancestors 'none'", csp);
            Assert.DoesNotContain("unsafe", csp);
            Assert.Equal("no-store", page.Header("Cache-Control"));
            Assert.Equal(401, (await w.C.Get("/", new Dictionary<string, string> { ["Host"] = "198.51.100.140:8097" })).Status);
            Assert.Equal(404, (await w.C.Get("/api/status", w.H(K))).Status);
            Assert.Equal(404, (await w.C.Get("/cinder/api/status", w.H(K))).Status);
            Assert.Equal(404, (await w.C.Get("/cinder/api/site", w.H(K))).Status);
            Assert.Equal(200, (await w.C.Get("/cinder/api/site", K)).Status);
            Assert.Equal(200, (await w.C.Get("/api/status", K)).Status);
            Assert.Equal(200, (await w.C.Get("/", new Dictionary<string, string> { ["Host"] = "CINDER.example.com:443" })).Status);
            var css = await w.C.Get("/site/site.css", w.H());
            Assert.Equal(200, css.Status);
            Assert.StartsWith("text/css", css.Header("Content-Type"));
            Assert.Equal("public, max-age=3600", css.Header("Cache-Control"));
            Assert.Equal("no-store", (await w.C.Get("/site/nope.css", w.H())).Header("Cache-Control"));
            Assert.Equal(404, (await w.C.Get("/site/page.html", w.H())).Status);
            Assert.Equal(404, (await w.C.Get("/site/..%2Fpage.html", w.H())).Status);
            Assert.Equal(404, (await w.C.Get("/face/..%2Fcinder.env", w.H())).Status);
            Assert.Equal(401, (await w.C.Get("/activity/api/status", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Invite_button_needs_a_real_discord_invite()
    {
        Run(async w =>
        {
            Assert.Contains("https://discord.gg/abcDEF12", (await w.C.Get("/", w.H())).Text);
            return 0;
        }, new() { ["DISCORD_INVITE_URL"] = "https://discord.gg/abcDEF12" });
        Run(async w =>
        {
            var text = (await w.C.Get("/", w.H())).Text;
            Assert.DoesNotContain("evil", text);
            Assert.DoesNotContain("Join her server", text);
            return 0;
        }, new() { ["DISCORD_INVITE_URL"] = "https://evil.example/discord.gg/x" });
    }

    [Fact]
    public void Login_sends_you_to_discord_with_state_in_a_lax_cookie()
    {
        Run(async w =>
        {
            var login = await w.C.Get("/auth/login", w.H());
            Assert.Equal(302, login.Status);
            var to = login.Header("Location")!;
            Assert.StartsWith("https://discord.com/oauth2/authorize?", to);
            Assert.Contains("scope=identify&", to);
            Assert.Contains("redirect_uri=https%3A%2F%2Fcinder.example.com%2Fauth%2Fcallback", to);
            Assert.DoesNotContain("code_challenge", to);
            var cookie = login.Headers("Set-Cookie").Single();
            Assert.StartsWith(Site.Pending + "=", cookie);
            Assert.Contains("HttpOnly", cookie);
            Assert.Contains("Secure", cookie);
            Assert.Contains("SameSite=Lax", cookie);
            Assert.Contains("Path=/", cookie);
            Assert.True(w.State(login).Length >= 16);
            return 0;
        });
    }

    [Fact]
    public void Pkce_sends_a_challenge_that_matches_the_verifier()
    {
        Run(async w =>
        {
            var login = await w.C.Get("/auth/login", w.H());
            var q = Router.ParseQuery(new Uri(login.Header("Location")!).Query).ToDictionary(kv => kv.Key, kv => kv.Value);
            Assert.Equal("S256", q["code_challenge_method"]);
            var back = await w.C.Get("/auth/callback?code=good-code&state=" + q["state"], w.H());
            Assert.Equal(303, back.Status);
            var verifier = w.Auth.Verifiers.Single()!;
            Assert.Equal(q["code_challenge"], Signer.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
            return 0;
        }, new() { ["SITE_PKCE"] = "1" });
    }

    [Fact]
    public void Callback_checks_state_and_refuses_replays()
    {
        Run(async w =>
        {
            var login = await w.C.Get("/auth/login", w.H());
            var state = w.State(login);
            Assert.Equal(400, (await w.C.Get("/auth/callback?code=good-code&state=" + new string('x', 32), w.H())).Status);
            var pending = w.C.Cookies[Site.Pending];
            w.C.Cookies.Remove(Site.Pending);
            Assert.Equal(400, (await w.C.Get("/auth/callback?code=good-code&state=" + state, w.H())).Status);
            w.C.Cookies[Site.Pending] = pending[..^2] + "AA";
            Assert.Equal(400, (await w.C.Get("/auth/callback?code=good-code&state=" + state, w.H())).Status);
            w.C.Cookies[Site.Pending] = pending;
            Assert.Equal(401, (await w.C.Get("/auth/callback?code=bad&state=" + state, w.H())).Status);
            Assert.Equal(400, (await w.C.Get("/auth/callback?code=good-code&state=" + state, w.H())).Status);
            Assert.False(w.C.Cookies.ContainsKey(Site.Session));
            var late = await w.C.Get("/auth/login", w.H());
            now += Site.LoginTtl + 1;
            Assert.Equal(400, (await w.C.Get("/auth/callback?code=good-code&state=" + w.State(late), w.H())).Status);
            Assert.Equal(400, (await w.C.Get("/auth/callback?error=access_denied&state=x", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Member_gets_a_12h_session_and_their_page()
    {
        Run(async w =>
        {
            var back = await w.LogIn();
            Assert.Equal(303, back.Status);
            Assert.Equal("/me", back.Header("Location"));
            var cookie = back.Headers("Set-Cookie").Single(c => c.StartsWith(Site.Session + "="));
            Assert.Contains("Max-Age=43200", cookie);
            Assert.Contains("HttpOnly", cookie);
            Assert.Contains("Secure", cookie);
            Assert.Contains("SameSite=Lax", cookie);
            Assert.Equal("", w.C.Cookies[Site.Pending]);
            var me = await w.C.Get("/me", w.H());
            Assert.Equal(200, me.Status);
            Assert.Contains("hi mia nick", me.Text);
            Assert.Contains("napping on the radiator", me.Text);
            Assert.Contains("not verified", me.Text);
            Assert.Contains("You can share your screen or camera", me.Text);
            Assert.Contains("site: mia nick logged in", output.Lines);
            Assert.DoesNotContain(output.Lines, l => l.Contains(w.C.Cookies[Site.Session]));
            now += Site.Ttl + 1;
            Assert.Equal(303, (await w.C.Get("/me", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Non_members_get_the_join_page_and_no_session()
    {
        var auth = new FakeSite();
        auth.Members.Clear();
        Run(async w =>
        {
            var back = await w.LogIn();
            Assert.Equal(403, back.Status);
            Assert.Contains("Join the server first", back.Text);
            Assert.Contains("https://discord.com/invite/wallnut", back.Text);
            Assert.False(w.C.Cookies.ContainsKey(Site.Session));
            Assert.Contains("site: refused a non member", output.Lines);
            return 0;
        }, new() { ["DISCORD_INVITE_URL"] = "https://discord.com/invite/wallnut" }, auth);
    }

    [Fact]
    public void Leaving_the_server_closes_the_page_after_the_cache()
    {
        Run(async w =>
        {
            await w.LogIn();
            w.Auth.Members.Clear();
            Assert.Equal(200, (await w.C.Get("/me", w.H())).Status);
            mono += Site.MemberTtl + 1;
            var gone = await w.C.Get("/me", w.H());
            Assert.Equal(403, gone.Status);
            Assert.Equal("", w.C.Cookies[Site.Session]);
            return 0;
        });
    }

    [Fact]
    public void Forged_or_revoked_sessions_fail()
    {
        Run(async w =>
        {
            await w.LogIn();
            var good = w.C.Cookies[Site.Session];
            Assert.NotNull(w.Site.Check(good));
            var dot = good.IndexOf('.');
            var json = Encoding.UTF8.GetString(Signer.FromBase64Url(good[..dot])).Replace("\"42\"", "\"5\"");
            Assert.Null(w.Site.Check(Signer.Base64Url(Encoding.UTF8.GetBytes(json)) + good[dot..]));
            Assert.Null(w.Site.Check(w.Site.Activity.Signer.Mint("42", "mia").Token));
            Assert.Null(w.Site.Check(w.Site.Signer.Pack("oauth", JsonNode.Parse(Encoding.UTF8.GetString(Signer.FromBase64Url(good[..dot])))!.AsObject())));
            Assert.Null(new SiteSigner(memory, "another key", () => now).Open("session", good));
            Assert.Null(w.Site.Check(good[..dot]));
            Assert.Null(w.Site.Check(good + "." + good));
            Assert.Null(w.Site.Check(new string('a', 3000)));
            w.C.Cookies[Site.Session] = good[..^3] + "abc";
            Assert.Equal(303, (await w.C.Get("/me", w.H())).Status);
            w.C.Cookies[Site.Session] = good;
            Assert.Equal(200, (await w.C.Get("/me", w.H())).Status);
            w.Site.Kill();
            Assert.Null(w.Site.Check(good));
            Assert.Equal(303, (await w.C.Get("/me", w.H())).Status);
            Assert.Contains("site: kill switch, every site session ended", output.Lines);
            return 0;
        });
    }

    [Fact]
    public void Owner_switch_turns_logins_off()
    {
        Run(async w =>
        {
            await w.LogIn();
            var good = w.C.Cookies[Site.Session];
            w.Site.SetEnabled(false);
            Assert.Null(w.Site.Check(good));
            Assert.Equal(503, (await w.C.Get("/auth/login", w.H())).Status);
            Assert.Contains("switched off", (await w.C.Get("/", w.H())).Text);
            w.Site.SetEnabled(true);
            Assert.Null(w.Site.Check(good));
            Assert.Equal(303, (await w.LogIn()).Status);
            return 0;
        });
    }

    [Fact]
    public void Logout_needs_csrf_and_kills_the_old_cookie()
    {
        Run(async w =>
        {
            await w.LogIn();
            var old = w.C.Cookies[Site.Session];
            var csrf = w.Csrf();
            Assert.Equal(403, (await w.Form("/auth/logout", "csrf=nope")).Status);
            Assert.Equal(403, (await w.Form("/auth/logout", "csrf=" + csrf, new() { ["Sec-Fetch-Site"] = "cross-site" })).Status);
            Assert.Equal(403, (await w.Form("/auth/logout", "csrf=" + csrf, new() { ["Sec-Fetch-Site"] = "", ["Origin"] = "https://evil.example" })).Status);
            Assert.Equal(405, (await w.C.Get("/auth/logout", w.H())).Status);
            Assert.Equal(200, (await w.C.Get("/me", w.H())).Status);
            now += 1;
            var bye = await w.Form("/auth/logout", "csrf=" + csrf, new() { ["Origin"] = "null" });
            Assert.Equal(303, bye.Status);
            Assert.Equal("/", bye.Header("Location"));
            Assert.Contains("Max-Age=0", bye.Headers("Set-Cookie").Single());
            w.C.Cookies[Site.Session] = old;
            Assert.Null(w.Site.Check(old));
            Assert.Equal(303, (await w.C.Get("/me", w.H())).Status);
            now += 1;
            await w.LogIn();
            Assert.Equal(200, (await w.C.Get("/me", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Next_only_goes_to_known_pages()
    {
        Run(async w =>
        {
            Assert.Equal("/me", (await w.LogIn("?next=https://evil.example")).Header("Location"));
            Assert.Equal("/me", (await w.LogIn("?next=//evil.example")).Header("Location"));
            Assert.Equal("/watch", (await w.LogIn("?next=/watch")).Header("Location"));
            return 0;
        });
    }

    [Fact]
    public void Logins_are_rate_limited_per_ip()
    {
        Run(async w =>
        {
            for (var i = 0; i < 20; i++) Assert.Equal(302, (await w.C.Get("/auth/login", w.H())).Status);
            var slow = await w.C.Get("/auth/login", w.H());
            Assert.Equal(429, slow.Status);
            Assert.NotNull(slow.Header("Retry-After"));
            Assert.Equal(302, (await w.C.Get("/auth/login", w.H(new() { ["X-Real-IP"] = "198.51.100.1" }))).Status);
            mono += 61;
            Assert.Equal(302, (await w.C.Get("/auth/login", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Choices_use_the_bots_own_consent_rules()
    {
        Run(async w =>
        {
            await w.LogIn();
            var csrf = w.Csrf();
            Assert.Equal(409, (await w.Form("/me/change", "action=optin&csrf=" + csrf)).Status);
            Assert.False(memory.HasAnswered(42));
            memory.SetOptin(42, false);
            Assert.Equal(200, (await w.Form("/me/change", "action=optin&csrf=" + csrf)).Status);
            Assert.True(memory.IsOptedIn(42));
            memory.LogMessage(3, 42, "mia", "hi there");
            Assert.Equal(400, (await w.Form("/me/change", "action=forget&csrf=" + csrf)).Status);
            var done = await w.Form("/me/change", "action=forget&sure=1&csrf=" + csrf);
            Assert.Equal(200, done.Status);
            Assert.Contains("1 of your messages", done.Text);
            Assert.False(memory.IsOptedIn(42));
            Assert.Equal(200, (await w.Form("/me/change", "action=dm_off&csrf=" + csrf)).Status);
            Assert.Equal("1", memory.GetState("nodm:42"));
            Assert.Equal(400, (await w.Form("/me/change", "action=wipe&csrf=" + csrf)).Status);
            Assert.Equal(403, (await w.Form("/me/change", "action=dm_on&csrf=x")).Status);
            Assert.Equal(415, (await w.C.Post("/me/change", new Row { ["action"] = "dm_on", ["csrf"] = csrf }, w.H(new() { ["Sec-Fetch-Site"] = "same-origin" }))).Status);
            return 0;
        });
    }

    [Fact]
    public void Watch_uses_the_discord_session_and_the_list()
    {
        Run(async w =>
        {
            Assert.Equal(403, (await w.C.Get("/watch/api/me", w.H())).Status);
            Assert.Equal(303, (await w.C.Get("/watch", w.H())).Status);
            w.Watch.SetOpen(false);
            await w.LogIn();
            var page = await w.C.Get("/watch", w.H());
            Assert.Equal(200, page.Status);
            Assert.Contains("data-base=\"/watch\"", page.Text);
            Assert.Contains("data-csrf=\"" + w.Csrf() + "\"", page.Text);
            Assert.Contains("'nonce-", page.Header("Content-Security-Policy"));
            Assert.Contains("camera=(self)", page.Header("Permissions-Policy"));
            var me = await w.C.Get("/watch/api/me", w.H());
            Assert.Equal(200, me.Status);
            Assert.False((bool)me.Obj["allowed"]!);
            var start = new Row { ["kind"] = "screen", ["consent"] = true };
            Assert.Equal(403, (await w.Api("/watch/api/start", start)).Status);
            w.Watch.Edit("42@discord", true);
            Assert.Equal(403, (await w.Api("/watch/api/start", start, "wrong")).Status);
            var ok = await w.Api("/watch/api/start", start);
            Assert.Equal(200, ok.Status);
            var s = w.Watch.Sessions.Values.Single();
            Assert.Equal("mia_x@discord", s.User);
            Assert.Equal(200, (await w.C.Get("/watch/api/mine?sid=" + s.Sid, w.H())).Status);
            Assert.Equal(400, (await w.C.Post("/watch/api/frame", new Row { ["sid"] = s.Sid, ["frame"] = "!!" },
                w.H(new() { ["X-Cinder-Ask"] = "1", ["Sec-Fetch-Site"] = "same-origin", ["X-Cinder-Csrf"] = w.Csrf(), ["X-Watch-Token"] = (string)ok.Obj["token"]! }))).Status);
            Assert.Equal(1L, (long)(await w.Api("/watch/api/stop", new Row { ["sid"] = s.Sid })).Obj["stopped"]!);
            Assert.Empty(w.Watch.Sessions);
            Assert.Equal(200, (await w.C.Get("/watch/api/session", w.H())).Status);
            return 0;
        });
    }

    static readonly Row Go = new() { ["kind"] = "screen", ["consent"] = true };

    [Fact]
    public void Any_member_can_share_when_open()
    {
        Run(async w =>
        {
            Assert.True(w.Watch.Open());
            await w.LogIn();
            Assert.True((bool)(await w.C.Get("/watch/api/me", w.H())).Obj["allowed"]!);
            Assert.Contains("/watch", (await w.C.Get("/me", w.H())).Text);
            Assert.Contains("You can share your screen or camera", (await w.C.Get("/me", w.H())).Text);
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            Assert.Equal("mia_x@discord", w.Watch.Sessions.Values.Single().User);
            return 0;
        });
    }

    [Fact]
    public void Non_member_cannot_share_even_when_open()
    {
        var auth = new FakeSite();
        auth.Members.Clear();
        Run(async w =>
        {
            var back = await w.LogIn();
            Assert.False(w.C.Cookies.ContainsKey(Site.Session) && w.C.Cookies[Site.Session] != "");
            Assert.Equal(403, (await w.C.Get("/watch/api/me", w.H())).Status);
            Assert.Equal(403, (await w.C.Post("/watch/api/start", Go, w.H(new() { ["X-Cinder-Ask"] = "1", ["Sec-Fetch-Site"] = "same-origin" }))).Status);
            Assert.Empty(w.Watch.Sessions);
            return back.Status;
        }, auth: auth);
    }

    [Fact]
    public void Removed_member_loses_sharing_at_the_recheck()
    {
        Run(async w =>
        {
            await w.LogIn();
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            w.Auth.Members.Clear();
            mono += Site.MemberTtl + 1;
            Assert.Equal(403, (await w.C.Get("/watch/api/me", w.H())).Status);
            return 0;
        });
    }

    [Fact]
    public void Blocked_member_is_refused_and_their_session_ends()
    {
        Run(async w =>
        {
            await w.LogIn();
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            w.Watch.Block("42@discord", true);
            Assert.Empty(w.Watch.Sessions);
            Assert.Equal(403, (await w.Api("/watch/api/start", Go)).Status);
            Assert.False((bool)(await w.C.Get("/watch/api/me", w.H())).Obj["allowed"]!);
            w.Watch.Edit("42@discord", true);
            Assert.Equal(403, (await w.Api("/watch/api/start", Go)).Status);
            w.Watch.Block("42@discord", false);
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            return 0;
        });
    }

    [Fact]
    public void Closed_falls_back_to_the_list()
    {
        Run(async w =>
        {
            w.Watch.SetOpen(false);
            await w.LogIn();
            Assert.Equal(403, (await w.Api("/watch/api/start", Go)).Status);
            w.Watch.Edit("42@discord", true);
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            w.Watch.SetOpen(true);
            w.Watch.Edit("42@discord", false);
            Assert.Empty(w.Watch.Sessions);
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            return 0;
        });
    }

    [Fact]
    public void Caps_and_the_kill_switch_stay()
    {
        Run(async w =>
        {
            await w.LogIn();
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            Assert.Equal(200, (await w.Api("/watch/api/start", Go)).Status);
            Assert.Single(w.Watch.Sessions);
            Assert.Equal(400, (await w.Api("/watch/api/start", new Row { ["kind"] = "screen", ["consent"] = false })).Status);
            w.Watch.Start("a@discord", "screen", true, true);
            w.Watch.Start("b@discord", "camera", true, true);
            Assert.Equal(3, w.Watch.Sessions.Count);
            Assert.Equal(429, Assert.Throws<WatchError>(() => w.Watch.Start("c@discord", "camera", true, true)).Status);
            Assert.Equal(200, (await w.Api("/watch/api/start", new Row { ["kind"] = "camera", ["consent"] = true })).Status);
            Assert.Equal(3, w.Watch.Sessions.Count);
            w.Site.Kill();
            Assert.Empty(w.Watch.Sessions);
            return 0;
        });
    }

    [Fact]
    public async Task Discord_site_auth_reads_members_and_sends_the_verifier()
    {
        var http = new FakeHttp()
            .Answer(200, """{"access_token":"tok"}""")
            .Answer(200, """{"id":"42","username":"mia_x","global_name":null}""")
            .Answer(200, """{"nick":null,"roles":["5","6"],"user":{"username":"mia_x","global_name":"Mia"}}""")
            .Answer(404, """{"message":"Unknown Member"}""")
            .Answer(400, """{"error":"invalid_grant"}""");
        using var auth = new DiscordSite(() => "123", "secret", "bot", 1, "https://cinder.example.com/auth/callback", http);
        Assert.Equal("tok", await auth.Exchange("c", "v"));
        Assert.Equal(new DiscordUser("42", "mia_x", "mia_x"), await auth.Me("tok"));
        var m = await auth.Member("42");
        Assert.Equal("Mia", m!.Name);
        Assert.Equal(["5", "6"], m.Roles);
        Assert.Null(await auth.Member("43"));
        await Assert.ThrowsAsync<ActivityError>(() => auth.Exchange("c", null));
        Assert.Equal("https://discord.com/api/v10/oauth2/token", http.Requests[0].Url);
        Assert.Equal("Bot bot", http.Requests[2].Headers["Authorization"]);
    }

    [Fact]
    public void Bio_link_is_added_once_and_fits()
    {
        Assert.Equal("cozy cat\npronouns: she/her\n" + BioLink.Line, SiteBio.Compose("cozy cat", "she/her", "whatever", true));
        Assert.Equal("from portal", SiteBio.Compose(null, "she/her", "from portal\n" + BioLink.Line, false));
        Assert.Equal("from portal\n" + BioLink.Line, SiteBio.Compose("", null, "from portal\n" + BioLink.Line, true));
        Assert.Equal(BioLink.Fallback + "\n" + BioLink.Line, SiteBio.Compose(null, null, "", true));
        Assert.Throws<ValueError>(() => SiteBio.Compose(new string('a', 390), null, "", true));
        Assert.Equal("x", BioLink.Add("x", null));
        Assert.Equal("x\n" + BioLink.Line, BioLink.Add("x", BioLink.Line));
        var profile = new Profile(memory, Platform(output));
        Assert.Equal("hi\npronouns: she/her", profile.BioWithPronouns("hi", "she/her"));
        memory.SetState(BioLink.Key, BioLink.Line);
        Assert.Equal("hi\npronouns: she/her\n" + BioLink.Line, profile.BioWithPronouns("hi", "she/her"));
    }

    [Fact]
    public async Task Set_bio_link_patches_the_app_and_never_prints_the_token()
    {
        using var db = new SqlDb(":memory:");
        db.Exec("CREATE TABLE gate_state (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        db.Exec("INSERT INTO gate_state(key, value) VALUES ('bio', 'sleepy cat')");
        var http = new FakeHttp().Answer(200, """{"description":"old text"}""").Answer(200, "{}");
        var bio = new SiteBio(db, "SECRET-TOKEN", output, http);
        Assert.Equal(0, await bio.Run(true, true));
        Assert.Single(http.Requests);
        http.Answers.Clear();
        http.Answer(200, """{"description":"old text"}""").Answer(200, "{}");
        var keep = Path.Join(Path.GetTempPath(), "bio-keep-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Assert.Equal(0, await bio.Run(true, false, keep));
            Assert.Equal("old text", File.ReadAllText(keep));
        }
        finally
        {
            File.Delete(keep);
        }
        var patch = http.Requests.Last();
        Assert.Equal("PATCH", patch.Method);
        Assert.Equal("https://discord.com/api/v10/applications/@me", patch.Url);
        Assert.Equal("sleepy cat\n" + BioLink.Line, JsonNode.Parse(patch.Body!)!["description"]!.GetValue<string>());
        Assert.Equal(BioLink.Line, db.Row("SELECT value FROM gate_state WHERE key='bio_link'")!.Str("value"));
        Assert.DoesNotContain(output.Lines, l => l.Contains("SECRET-TOKEN"));
    }
}
