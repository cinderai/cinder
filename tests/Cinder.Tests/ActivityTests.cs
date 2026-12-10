using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using Microsoft.Extensions.DependencyInjection;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class ActivityTests : IDisposable
{
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 0xFF, 0xD9];
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly Memory memory = new(":memory:");
    readonly CaptureOutput output = new();
    double now = 1767225600.0;
    double mono = 1000.0;

    public ActivityTests()
    {
        Avatar.Bus = bus;
    }

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        memory.Dispose();
    }

    sealed class FakeAuth : IActivityAuth
    {
        public bool Ready { get; set; } = true;
        public HashSet<string> Members { get; } = ["42", "1001"];
        public List<string> Codes { get; } = new();

        public Task<string> Exchange(string code)
        {
            Codes.Add(code);
            if (code != "good-code") throw new ActivityError(401, "discord didn't accept that login, try opening the activity again");
            return Task.FromResult("access-xyz");
        }

        public Task<(string Id, string Name)> Me(string access) => Task.FromResult(("42", "mia"));

        public Task<string?> Member(string uid) => Task.FromResult(Members.Contains(uid) ? "mia nick" : null);
    }

    sealed class Screen
    {
        public List<string> Windows = ["mousepad.Mousepad notes.txt - Mousepad"];
        public List<string>? After;
        public bool Broken;
        public int Grabs;

        public Task<IReadOnlyList<string>> List()
        {
            if (Broken) throw new ScreenError("wmctrl failed");
            var w = Grabs > 0 && After != null ? After : Windows;
            return Task.FromResult<IReadOnlyList<string>>(w.ToList());
        }

        public Task<byte[]> Grab()
        {
            Grabs++;
            return Task.FromResult(Jpeg);
        }
    }

    Platform Plat() => Platform(output);

    Activity Make(FakeAuth? auth = null, Screen? screen = null, Dictionary<string, string>? env = null, Config? config = null)
    {
        var s = screen ?? new Screen();
        var stage = new Stage(memory, s.Grab, s.List, () => mono, env: env);
        return new Activity(memory, config ?? Config(), Plat(), stage: stage, auth: auth ?? new FakeAuth(), relay: new Relay(bus),
            doing: () => Task.FromResult("napping in a sunbeam"), env: env ?? new Dictionary<string, string>(), clock: () => now, mono: () => mono);
    }

    T Serve<T>(Activity act, Func<LocalClient, Dash, Task<T>> fn)
    {
        var d = Dash(memory, platform: Plat());
        var app = WebApp.BuildApp(d, new Dictionary<string, string>(), act);
        var c = new LocalClient(app) { RunStartup = false };
        try
        {
            return fn(c, d).GetAwaiter().GetResult();
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    static Dictionary<string, string> Bearer(string token) => new() { ["Authorization"] = "Bearer " + token };

    string Mint(Activity act, string uid = "42") => act.Signer.Mint(uid, "mia").Token;

    [Fact]
    public void Tokens_round_trip_and_forgeries_fail()
    {
        var act = Make();
        var (token, claims) = act.Signer.Mint("42", "mia<script>");
        Assert.Equal("miascript", claims.Name);
        Assert.Equal(claims, act.Signer.Check(token));
        var dot = token.IndexOf('.');
        var body = token[..dot];
        var json = Encoding.UTF8.GetString(Signer.FromBase64Url(body)).Replace("\"42\"", "\"5\"");
        var swapped = Signer.Base64Url(Encoding.UTF8.GetBytes(json)) + token[dot..];
        Assert.Null(act.Signer.Check(swapped));
        var other = new Signer(memory, new Dictionary<string, string> { ["ACTIVITY_SIGNING_KEY"] = "another key entirely" }, () => now);
        Assert.Null(act.Signer.Check(other.Mint("42", "mia").Token));
        Assert.Null(act.Signer.Check(body + "." + body));
        Assert.Null(act.Signer.Check(body));
        Assert.Null(act.Signer.Check("a.b.c"));
        Assert.Null(act.Signer.Check(new string('a', 2000) + ".x"));
        Assert.Null(act.Signer.Check(""));
        now += Signer.Ttl + 1;
        Assert.Null(act.Signer.Check(token));
        now -= Signer.Ttl + 1;
        act.Signer.Revoke();
        Assert.Null(act.Signer.Check(token));
    }

    [Fact]
    public void Mock_logins_only_work_in_dev_mode()
    {
        var prod = Make();
        var e = Assert.Throws<ActivityError>(() => prod.Login("mock:1001:tester").GetAwaiter().GetResult());
        Assert.Equal(401, e.Status);
        Assert.Equal(401, Assert.Throws<ActivityError>(() => prod.Login("mock:junk").GetAwaiter().GetResult()).Status);
        var dev = Make(env: new() { ["ACTIVITY_DEV"] = "1" });
        var row = dev.Login("mock:1001:tester").GetAwaiter().GetResult();
        Assert.Equal("1001", ((Row)row["user"]!)["id"]);
        Assert.Equal(403, Assert.Throws<ActivityError>(() => dev.Login("mock:666:outsider").GetAwaiter().GetResult()).Status);
    }

    [Fact]
    public void Real_login_checks_membership()
    {
        var auth = new FakeAuth();
        var act = Make(auth);
        var row = act.Login("good-code").GetAwaiter().GetResult();
        Assert.Equal("mia nick", ((Row)row["user"]!)["name"]);
        Assert.NotNull(act.Signer.Check((string)row["token"]!));
        Assert.Equal(401, Assert.Throws<ActivityError>(() => act.Login("bad-code").GetAwaiter().GetResult()).Status);
        auth.Members.Remove("42");
        Assert.Equal(403, Assert.Throws<ActivityError>(() => act.Login("good-code").GetAwaiter().GetResult()).Status);
        Assert.Contains("activity: refused a non member", output.Lines);
        auth.Ready = false;
        Assert.Equal(503, Assert.Throws<ActivityError>(() => act.Login("good-code").GetAwaiter().GetResult()).Status);
    }

    [Fact]
    public void Refresh_rechecks_membership()
    {
        var auth = new FakeAuth();
        var act = Make(auth);
        var token = Mint(act);
        var (ok, gone) = Serve(act, async (c, d) =>
        {
            var a = await c.Post("/activity/api/refresh", new Row(), Bearer(token));
            auth.Members.Remove("42");
            var b = await c.Post("/activity/api/refresh", new Row(), Bearer(token));
            return (a.Status, b.Status);
        });
        Assert.Equal(200, ok);
        Assert.Equal(403, gone);
    }

    [Fact]
    public void Api_needs_a_real_token_and_ignores_dashboard_headers()
    {
        var act = Make();
        var token = Mint(act);
        var o = Serve(act, async (c, d) =>
        {
            var r = new Dictionary<string, int>();
            r["none"] = (await c.Get("/activity/api/status")).Status;
            r["forged"] = (await c.Get("/activity/api/status", Bearer("x.y"))).Status;
            r["key"] = (await c.Get("/activity/api/status", K)).Status;
            r["user"] = (await c.Get("/activity/api/status", new Dictionary<string, string> { ["Remote-User"] = "ned", ["X-Cinder-Key"] = Key })).Status;
            r["good"] = (await c.Get("/activity/api/status", Bearer(token))).Status;
            r["frame"] = (await c.Get("/activity/api/frame")).Status;
            r["face"] = (await c.Get("/activity/api/face/atlas.json")).Status;
            r["events"] = (await c.Get("/activity/api/events")).Status;
            r["missing"] = (await c.Get("/activity/api/nope", Bearer(token))).Status;
            r["wrong"] = (await c.Post("/activity/api/status", new Row(), Bearer(token))).Status;
            r["page"] = (await c.Get("/activity/")).Status;
            r["bare"] = (await c.Get("/activity")).Status;
            r["selftest"] = (await c.Get("/activity/selftest")).Status;
            r["admin_nokey"] = (await c.Get("/cinder/api/activity", Bearer(token))).Status;
            r["admin"] = (await c.Get("/cinder/api/activity", K)).Status;
            return r;
        });
        Assert.Equal(401, o["none"]);
        Assert.Equal(401, o["forged"]);
        Assert.Equal(401, o["key"]);
        Assert.Equal(401, o["user"]);
        Assert.Equal(200, o["good"]);
        Assert.Equal(401, o["frame"]);
        Assert.Equal(401, o["face"]);
        Assert.Equal(401, o["events"]);
        Assert.Equal(404, o["missing"]);
        Assert.Equal(405, o["wrong"]);
        Assert.Equal(200, o["page"]);
        Assert.Equal(200, o["bare"]);
        Assert.Equal(200, o["selftest"]);
        Assert.Equal(401, o["admin_nokey"]);
        Assert.Equal(200, o["admin"]);
    }

    [Fact]
    public void Headers_let_discord_frame_it_but_not_the_dashboard()
    {
        var act = Make();
        var (page, dash, body, test) = Serve(act, async (c, d) =>
        {
            var p = await c.Get("/activity/");
            var q = await c.Get("/cinder/", K);
            var t = await c.Get("/activity/selftest");
            return (p, q, p.Text, t.Header("Content-Security-Policy")!);
        });
        var csp = page.Header("Content-Security-Policy")!;
        Assert.Contains("frame-ancestors https://discord.com https://*.discord.com https://*.discordsays.com", csp);
        Assert.DoesNotContain("frame-src", csp);
        Assert.Contains("frame-src 'self';", test);
        Assert.Contains("frame-ancestors 'self' https://discord.com https://*.discord.com https://*.discordsays.com", test);
        Assert.Contains("connect-src 'self'", csp);
        Assert.Matches("script-src 'self' 'nonce-[A-Za-z0-9_-]+'", csp);
        Assert.Null(page.Header("X-Frame-Options"));
        Assert.Equal("no-store", page.Header("Cache-Control"));
        Assert.DoesNotContain("__", body.Replace("__proto__", ""));
        Assert.Equal("DENY", dash.Header("X-Frame-Options"));
        Assert.Contains("frame-ancestors 'none'", dash.Header("Content-Security-Policy"));
    }

    [Fact]
    public void Frame_follows_both_switches()
    {
        var act = Make();
        var token = Mint(act);
        var states = Serve(act, async (c, d) =>
        {
            var got = new List<string>();
            async Task Look()
            {
                mono += 1;
                var r = await c.Get("/activity/api/frame", Bearer(token));
                got.Add(r.ContentType == "image/jpeg" ? "jpeg" : (string)r.Obj["state"]!);
            }
            await Look();
            memory.SetState(Stage.OwnerKey, "1");
            await Look();
            Assert.Equal("your desktop is live in the activity", act.SetLive(true));
            await Look();
            act.SetScreen(false);
            await Look();
            return got;
        });
        Assert.Equal(["locked", "off", "jpeg", "locked"], states);
        Assert.Equal("ned has the activity screen locked off right now", act.SetLive(true));
    }

    [Fact]
    public void Frames_are_rate_limited()
    {
        var act = Make();
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var token = Mint(act);
        var (a, b, retry) = Serve(act, async (c, d) =>
        {
            var x = await c.Get("/activity/api/frame", Bearer(token));
            var y = await c.Get("/activity/api/frame", Bearer(token));
            return (x.Status, y.Status, y.Header("Retry-After"));
        });
        Assert.Equal(200, a);
        Assert.Equal(429, b);
        Assert.Equal("1", retry);
    }

    [Theory]
    [InlineData("firefox.Firefox some nsfw gallery - Mozilla Firefox")]
    [InlineData("vesktop.vesktop Discord | #general")]
    [InlineData("firefox.Firefox Private Browsing - Mozilla Firefox")]
    [InlineData("xterm.XTerm sk-abcdefghijklmnopqrstuvwxyz")]
    [InlineData("firefox.Firefox loli art - Mozilla Firefox")]
    [InlineData("keepassxc.KeePassXC passwords.kdbx")]
    [InlineData("custom.Thing my secret project")]
    public void Blocked_windows_blank_the_screen(string window)
    {
        var screen = new Screen { Windows = ["mousepad.Mousepad notes.txt - Mousepad", window] };
        var act = Make(screen: screen);
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var (state, jpeg) = act.Stage.Frame().GetAwaiter().GetResult();
        Assert.Equal("hidden", state);
        Assert.Null(jpeg);
        Assert.Equal(0, screen.Grabs);
        Assert.Equal("hidden", act.Stage.Mode);
    }

    [Fact]
    public void Owner_block_file_adds_and_removes_words()
    {
        var file = Path.Join(Path.GetTempPath(), "cinder-block-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "# words\nspreadsheet\n-vesktop\n");
        try
        {
            var stage = new Stage(memory, null, null, () => mono, file);
            var words = stage.BlockWords();
            Assert.Contains("spreadsheet", words);
            Assert.DoesNotContain("vesktop", words);
            Assert.Contains("discord", words);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Blanks_when_windows_fail_or_change()
    {
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var broken = new Screen { Broken = true };
        Assert.Equal(("hidden", (byte[]?)null), Make(screen: broken).Stage.Frame().GetAwaiter().GetResult());
        var moved = new Screen { After = ["firefox.Firefox cats - Mozilla Firefox"] };
        Assert.Equal(("hidden", (byte[]?)null), Make(screen: moved).Stage.Frame().GetAwaiter().GetResult());
        var fine = new Screen();
        var act = Make(screen: fine);
        Assert.Equal("live", act.Stage.Frame().GetAwaiter().GetResult().State);
        fine.Windows = ["firefox.Firefox naked - Mozilla Firefox"];
        Assert.Equal("live", act.Stage.Frame().GetAwaiter().GetResult().State);
        mono += Stage.Gap;
        Assert.Equal(("hidden", (byte[]?)null), act.Stage.Frame().GetAwaiter().GetResult());
    }

    [Fact]
    public void Junk_frames_are_dropped()
    {
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var stage = new Stage(memory, () => Task.FromResult(Encoding.ASCII.GetBytes("<html>")), () => Task.FromResult<IReadOnlyList<string>>([]), () => mono);
        Assert.Equal("hidden", stage.Frame().GetAwaiter().GetResult().State);
        var big = new byte[Stage.MaxFrame + 10];
        big[0] = 0xFF; big[1] = 0xD8; big[2] = 0xFF;
        var huge = new Stage(memory, () => Task.FromResult(big), () => Task.FromResult<IReadOnlyList<string>>([]), () => mono);
        Assert.Equal("hidden", huge.Frame().GetAwaiter().GetResult().State);
    }

    [Fact]
    public void Kill_switch_ends_sessions_and_locks_the_screen()
    {
        var act = Make();
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var token = Mint(act);
        var (before, killed, after, board) = Serve(act, async (c, d) =>
        {
            var a = (await c.Get("/activity/api/status", Bearer(token))).Status;
            var k = await Post(c, d, "/cinder/api/activity/kill");
            var b = (await c.Get("/activity/api/status", Bearer(token))).Status;
            return (a, k.Status, b, k.Obj);
        });
        Assert.Equal(200, before);
        Assert.Equal(200, killed);
        Assert.Equal(401, after);
        Assert.Equal("locked", (string)board["screen"]!);
        Assert.False((bool)board["screen_switch"]!);
        Assert.Equal("none", (string)board["auto_share"]!["state"]!);
        Assert.Contains("activity: kill switch, screen locked and every session ended", output.Lines);
    }

    [Fact]
    public void Turning_the_activity_off_refuses_everything()
    {
        var act = Make();
        var token = Mint(act);
        var (status, login) = Serve(act, async (c, d) =>
        {
            await Post(c, d, "/cinder/api/activity/enabled", new Row { ["on"] = false });
            var s = (await c.Get("/activity/api/status", Bearer(token))).Status;
            var l = (await c.Post("/activity/api/token", new Row { ["code"] = "good-code" })).Status;
            return (s, l);
        });
        Assert.Equal(503, status);
        Assert.Equal(503, login);
    }

    [Fact]
    public void Status_line_hides_adult_lines()
    {
        var act = Make();
        memory.SetState("mood", "smug");
        bus.Spoke("[giggle] hey chat");
        bus.Spoke("something naked happened");
        bus.Spoke("my key is sk-abcdefghijklmnop1234567890");
        var s = act.Status().GetAwaiter().GetResult();
        Assert.Equal("smug", s["mood"]);
        Assert.Equal("napping in a sunbeam", s["doing"]);
        Assert.Equal("locked", s["screen"]);
        var said = ((List<Row>)s["said"]!).Select(r => (string)r["text"]!).ToList();
        Assert.Equal("hey chat", said[0]);
        Assert.Equal(2, said.Count);
        Assert.DoesNotContain("sk-abcdefghijklmnop1234567890", said[1]);
    }

    [Fact]
    public void Relay_uses_one_bus_subscription()
    {
        var relay = new Relay(bus, cap: 2);
        bus.Publish(new JsonObject { ["type"] = "mood", ["mood"] = "smug" });
        var a = relay.Join()!;
        var b = relay.Join()!;
        Assert.Null(relay.Join());
        Assert.Single(bus.Subs);
        Assert.Equal("mood", (string?)a.Take()!["type"]);
        b.Take();
        bus.Publish(new JsonObject { ["type"] = "thinking" });
        relay.Drain();
        Assert.Equal("thinking", (string?)a.Take()!["type"]);
        Assert.Equal("thinking", (string?)b.Take()!["type"]);
        bus.Close();
        relay.Drain();
        Assert.Single(bus.Subs);
        relay.Leave(a);
        relay.Leave(b);
        Assert.Empty(bus.Subs);
    }

    [Fact]
    public void Event_stream_says_hello_then_status()
    {
        var act = Make();
        bus.Publish(new JsonObject { ["type"] = "mood", ["mood"] = "smug" });
        var token = Mint(act);
        var text = Serve(act, async (c, d) => (await c.Request("GET", "/activity/api/events", Bearer(token), streamBytes: 200)).Text);
        Assert.StartsWith("retry: 3000\n\nevent: hello\ndata: {", text);
        Assert.Contains("\"name\":\"mia\"", text);
        Assert.Contains("event: status\ndata: {\"in_voice\":false", text);
        Assert.Equal(0, act.Relay.Count);
        Assert.Empty(bus.Subs);
    }

    [Fact]
    public void Too_many_streams_per_person()
    {
        var act = Make();
        var claims = act.Signer.Check(Mint(act))!;
        for (var i = 0; i < Activity.StreamsEach; i++) act.Open(claims);
        Assert.Equal(429, Assert.Throws<ActivityError>(() => act.Open(claims)).Status);
    }

    [Fact]
    public void Token_endpoint_is_rate_limited_and_shape_checked()
    {
        var act = Make();
        var o = Serve(act, async (c, d) =>
        {
            var form = await c.Request("POST", "/activity/api/token", new Dictionary<string, string> { ["Content-Type"] = "text/plain" }, Encoding.UTF8.GetBytes("code=x"));
            var big = await c.Post("/activity/api/token", new Row { ["code"] = new string('x', 5000) });
            var statuses = new List<int>();
            for (var i = 0; i < 31; i++) statuses.Add((await c.Post("/activity/api/token", new Row { ["code"] = "bad-code" })).Status);
            return (form.Status, big.Status, statuses);
        });
        Assert.Equal(415, o.Item1);
        Assert.Equal(413, o.Item2);
        Assert.Equal(401, o.statuses[0]);
        Assert.Equal(429, o.statuses[^1]);
    }

    sealed class Spy(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public List<(string Url, string Body, string? Auth)> Seen { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.RequestUri!.ToString(), request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct), request.Headers.Authorization?.ToString()));
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    [Fact]
    public void Secrets_never_reach_logs_or_errors()
    {
        const string secret = "client-secret-value-123456";
        const string code = "the-oauth-code-998877";
        var spy = new Spy(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"echo\":\"" + secret + "\"}");
        using var auth = new DiscordAuth(() => "1500000000000000116", secret, "bot-token-abcdef", 1, null, spy);
        var config = Config() with { DiscordClientSecret = new Hidden(secret) };
        var act = Make(config: config);
        var real = new Activity(memory, config, Plat(), auth: auth, relay: new Relay(bus), env: new Dictionary<string, string>(), clock: () => now, mono: () => mono);
        var err = Assert.Throws<ActivityError>(() => real.Login(code).GetAwaiter().GetResult());
        Assert.Equal(401, err.Status);
        Assert.DoesNotContain(secret, err.Message);
        Assert.DoesNotContain(code, err.Message);
        Assert.Contains("client_secret=" + secret, spy.Seen[0].Body);
        Assert.Equal("https://discord.com/api/v10/oauth2/token", spy.Seen[0].Url);
        foreach (var line in output.Lines)
        {
            Assert.DoesNotContain(secret, line);
            Assert.DoesNotContain(code, line);
        }
        Assert.DoesNotContain(secret, config.ToString());
        Assert.DoesNotContain(secret, PyJson.Dumps((JsonNode)PyJson.FromPlain(act.Board())!, JsonStyle.Compact));
        var r = new Redactor([secret]);
        Assert.Equal("x [hidden] y", r.Invoke("x " + secret + " y"));
    }

    [Fact]
    public void Discord_auth_reads_member_names()
    {
        var spy = new Spy(HttpStatusCode.OK, "{\"nick\":\"kitty\",\"user\":{\"id\":\"42\",\"username\":\"mia\"}}");
        using var auth = new DiscordAuth(() => "1", "s", "bot-token", 1400000000000000702, null, spy);
        Assert.Equal("kitty", auth.Member("42").GetAwaiter().GetResult());
        Assert.Equal("https://discord.com/api/v10/guilds/1400000000000000702/members/42", spy.Seen[0].Url);
        Assert.Equal("Bot bot-token", spy.Seen[0].Auth);
        var gone = new Spy(HttpStatusCode.NotFound, "{}");
        using var none = new DiscordAuth(() => "1", "s", "bot-token", 1, null, gone);
        Assert.Null(none.Member("42").GetAwaiter().GetResult());
        using var cached = new DiscordAuth(() => "1", "s", "bot-token", 1, uid => uid == 42 ? "cached mia" : null, gone);
        Assert.Equal("cached mia", cached.Member("42").GetAwaiter().GetResult());
        var me = new Spy(HttpStatusCode.OK, "{\"id\":\"42\",\"username\":\"mia\",\"global_name\":\"Mia\"}");
        using var who = new DiscordAuth(() => "1", "s", "bot-token", 1, null, me);
        Assert.Equal(("42", "Mia"), who.Me("tok").GetAwaiter().GetResult());
        Assert.Equal("Bearer tok", me.Seen[0].Auth);
    }

    [Fact]
    public void Her_tool_toggles_the_screen()
    {
        var act = Make();
        var r = new ToolRig();
        ScreenShare.Stage = act;
        try
        {
            Assert.Equal("ned has the activity screen switch off right now, only ned can turn that on", r.Call("stage_screen", """{"on": true}"""));
            Assert.Null(memory.GetState(Stage.LiveKey));
            act.SetScreen(true);
            Assert.Equal("your desktop is live in the Cinder Activity now, people " + ScreenShare.Where, r.Call("stage_screen", """{"on": true}"""));
            Assert.Equal("1", memory.GetState(Stage.LiveKey));
            Assert.Equal("your desktop is hidden in the activity", r.Call("stage_screen", """{"on": false}"""));
            Assert.Equal("0", memory.GetState(Stage.LiveKey));
            Assert.True(act.OwnerOn);
            act.SetEnabled(false);
            Assert.Contains("turned off", r.Call("stage_screen", "{}"));
        }
        finally
        {
            ScreenShare.Stage = null;
        }
    }

    [Fact]
    public void Screen_hides_itself_when_nobody_watches()
    {
        var act = Make();
        act.SetScreen(true);
        act.SetLive(true);
        mono += Stage.AloneOff - 1;
        act.Sweep();
        Assert.True(act.HerOn);
        mono += 1;
        Assert.False(act.HerOn);
        Assert.True(act.OwnerOn);
        Assert.Equal("0", memory.GetState(Stage.LiveKey));
        Assert.Contains("activity: screen hidden again, nobody watching", output.Lines);
        Assert.Equal("off", act.Board()["screen"]);
    }

    [Fact]
    public void Someone_on_another_tab_counts_as_watching()
    {
        var act = Make();
        act.SetScreen(true);
        act.SetLive(true);
        var v = act.Relay.Join()!;
        for (var i = 0; i < 5; i++)
        {
            mono += 100;
            act.Sweep();
        }
        Assert.True(act.HerOn);
        act.Relay.Leave(v);
        mono += Stage.AloneOff;
        Assert.False(act.HerOn);
    }

    [Fact]
    public void Watching_keeps_it_on_until_her_desktop_sits_idle()
    {
        var screen = new Screen();
        var act = Make(screen: screen);
        act.SetScreen(true);
        act.SetLive(true);
        for (var i = 0; i < 14; i++)
        {
            mono += 120;
            Assert.Equal("live", act.Stage.Frame().GetAwaiter().GetResult().State);
        }
        mono += 120;
        Assert.Equal("off", act.Stage.Frame().GetAwaiter().GetResult().State);
        Assert.False(act.HerOn);
        Assert.Equal("0", memory.GetState(Stage.LiveKey));
        Assert.True(act.OwnerOn);
    }

    [Fact]
    public void Changing_windows_keep_a_watched_screen_live()
    {
        var screen = new Screen();
        var act = Make(screen: screen);
        act.SetScreen(true);
        act.SetLive(true);
        for (var i = 0; i < 30; i++)
        {
            mono += 120;
            screen.Windows = ["mousepad.Mousepad notes" + i + ".txt - Mousepad"];
            Assert.Equal("live", act.Stage.Frame().GetAwaiter().GetResult().State);
        }
        Assert.True(act.HerOn);
    }

    [Fact]
    public void Asking_again_restarts_the_timers()
    {
        var act = Make();
        act.SetScreen(true);
        act.SetLive(true);
        mono += Stage.AloneOff - 10;
        act.SetLive(true);
        mono += Stage.AloneOff - 10;
        Assert.True(act.HerOn);
        mono += 10;
        Assert.False(act.HerOn);
    }

    [Fact]
    public void A_restart_with_her_switch_on_still_times_out()
    {
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        var act = Make();
        Assert.True(act.HerOn);
        mono += Stage.AloneOff;
        Assert.False(act.HerOn);
        Assert.Equal("1", memory.GetState(Stage.OwnerKey));
    }

    [Fact]
    public void Blocked_windows_still_blank_while_timers_run()
    {
        var screen = new Screen { Windows = ["firefox.Firefox host bitwarden - Mozilla Firefox"] };
        var act = Make(screen: screen);
        act.SetScreen(true);
        act.SetLive(true);
        mono += 60;
        var (state, jpeg) = act.Stage.Frame().GetAwaiter().GetResult();
        Assert.Equal("hidden", state);
        Assert.Null(jpeg);
        Assert.Equal(0, screen.Grabs);
        Assert.True(act.HerOn);
    }

    [Fact]
    public void Window_lines_drop_the_id_and_desktop()
    {
        Assert.Equal(["firefox.Firefox  host  Cats - Mozilla Firefox", "xterm.XTerm host x"],
            Stage.WindowLines("0x01  0 firefox.Firefox  host  Cats - Mozilla Firefox\n0x02 -1 xterm.XTerm host x\nbad\n"));
    }

    [Fact]
    public void Page_has_everything_it_needs()
    {
        foreach (var name in new[] { "activity.html", "activity.css", "activity.js", "vendor/discord-sdk.js" }) Assert.True(File.Exists(Path.Join(WebUi.Here, name)), name);
        var html = WebUi.Read("activity.html");
        foreach (var mark in new[] { "__CSS__", "__CORE__", "__AVATAR__", "__JS__", "__NONCE__", "__CLIENT__", "__TEST__" }) Assert.Contains(mark, html);
        var js = WebUi.Read("activity.js");
        Assert.DoesNotContain("\"/api", js);
        Assert.DoesNotContain("'/api", js);
        Assert.Contains("window.AvatarHost", js);
    }

    static VideoOptions Quick() => new() { Tick = 0.02, Live = 0.02, Grace = 0.1, Startup = 1, Retry = 0.02 };

    async Task<T> Socketed<T>(Activity act, VideoBus video, Func<string, Task<T>> fn)
    {
        var d = Dash(memory, platform: Plat());
        var app = WebApp.BuildApp(d, new Dictionary<string, string>(), act);
        var server = await Kestrel.Start(app, "127.0.0.1", 0, null, raw: new VideoSocket(act, video).Handle);
        try
        {
            var address = server.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
            return await fn(address);
        }
        finally
        {
            video.Dispose();
            await server.StopAsync();
        }
    }

    static async Task<ClientWebSocket> Open(string address, string? token)
    {
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(address.Replace("http://", "ws://") + "/activity/api/stream"), CancellationToken.None);
        if (token != null) await ws.SendAsync(Encoding.UTF8.GetBytes("{\"token\":\"" + token + "\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
        return ws;
    }

    sealed class Tap
    {
        public readonly List<string> Texts = [];
        public int Frames;
        public int? Close;
        public bool Ended;
        readonly Task loop;

        public Tap(ClientWebSocket ws)
        {
            loop = Task.Run(async () =>
            {
                var buf = new byte[65536];
                try
                {
                    while (true)
                    {
                        var got = await ws.ReceiveAsync(buf, CancellationToken.None);
                        if (got.MessageType == WebSocketMessageType.Close)
                        {
                            Close = (int?)got.CloseStatus;
                            break;
                        }
                        lock (Texts)
                        {
                            if (got.MessageType == WebSocketMessageType.Binary) Frames++;
                            else Texts.Add(Encoding.UTF8.GetString(buf, 0, got.Count));
                        }
                    }
                }
                catch (WebSocketException)
                {
                    Close ??= (int?)ws.CloseStatus;
                }
                Ended = true;
            });
        }

        public async Task<Tap> For(int ms)
        {
            await Task.WhenAny(loop, Task.Delay(ms));
            return this;
        }

        public bool Saw(string text)
        {
            lock (Texts) return Texts.Contains(text);
        }

        public async Task<int?> Closed(int ms)
        {
            await For(ms);
            return Close;
        }
    }

    [Fact]
    public async Task Stream_socket_refuses_strangers_and_plain_requests()
    {
        var act = Make();
        var host = new VideoStreamTests.Host();
        var video = new VideoBus(host, () => act.Stage.Peek(), Quick());
        await Socketed(act, video, async address =>
        {
            using var http = new HttpClient();
            Assert.Equal(426, (int)(await http.GetAsync(address + "/activity/api/stream")).StatusCode);
            foreach (var token in new[] { "forged.token", "", "x" })
            {
                using var ws = await Open(address, token);
                var tap = new Tap(ws);
                Assert.Equal(4401, await tap.Closed(3000));
                Assert.Equal(0, tap.Frames);
            }
            using (var bad = new ClientWebSocket())
            {
                await bad.ConnectAsync(new Uri(address.Replace("http://", "ws://") + "/activity/api/stream"), CancellationToken.None);
                await bad.SendAsync(Encoding.UTF8.GetBytes("not json"), WebSocketMessageType.Text, true, CancellationToken.None);
                Assert.Equal(4401, await new Tap(bad).Closed(3000));
            }
            var token2 = Mint(act);
            act.Signer.Revoke();
            using (var old = await Open(address, token2)) Assert.Equal(4401, await new Tap(old).Closed(3000));
            Assert.Empty(host.Calls);
            Assert.Equal(0, video.Viewers);
            return 0;
        });
    }

    [Fact]
    public async Task Stream_socket_shares_one_encoder_and_follows_the_screen_state()
    {
        var screen = new Screen();
        var act = Make(screen: screen);
        act.SetScreen(true);
        act.SetLive(true);
        var host = new VideoStreamTests.Host();
        var video = new VideoBus(host, () => act.Stage.Peek(), Quick());
        await Socketed(act, video, async address =>
        {
            using var a = await Open(address, Mint(act));
            using var b = await Open(address, Mint(act, "43"));
            var end = Environment.TickCount64 + 4000;
            while (Environment.TickCount64 < end && !(video.EncoderUp && video.Viewers == 2)) await Task.Delay(10);
            Assert.True(video.EncoderUp);
            host.Last.Write([.. VideoStreamTests.Au(true, 1), .. VideoStreamTests.Au(false, 2), .. VideoStreamTests.Au(false, 3)]);
            var ta = new Tap(a);
            var tb = new Tap(b);
            await Task.Delay(700);
            Assert.True(ta.Frames >= 2 && tb.Frames >= 2, ta.Frames + " " + tb.Frames);
            Assert.True(ta.Saw("{\"state\":\"live\"}"));
            Assert.Single(host.Calls);
            screen.Windows = ["firefox.Firefox Bitwarden password manager"];
            await Task.Delay(800);
            Assert.True(ta.Saw("{\"state\":\"hidden\"}"));
            var seen = ta.Frames;
            host.Last.Write([.. VideoStreamTests.Au(true, 4), .. VideoStreamTests.Au(false, 5), .. VideoStreamTests.Au(false, 6)]);
            await Task.Delay(400);
            Assert.Equal(seen, ta.Frames);
            act.SetScreen(false);
            await Task.Delay(1000);
            Assert.True(ta.Saw("{\"state\":\"locked\"}"));
            Assert.True(host.Runs[0].Stopped);
            return 0;
        });
    }

    [Fact]
    public async Task Kill_switch_ends_open_stream_sockets()
    {
        var act = Make();
        act.SetScreen(true);
        act.SetLive(true);
        var host = new VideoStreamTests.Host();
        var video = new VideoBus(host, () => act.Stage.Peek(), Quick());
        await Socketed(act, video, async address =>
        {
            using var ws = await Open(address, Mint(act));
            var end = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < end && video.Viewers == 0) await Task.Delay(10);
            act.Kill();
            Assert.Equal(4401, await new Tap(ws).Closed(4000));
            return 0;
        });
    }
}
