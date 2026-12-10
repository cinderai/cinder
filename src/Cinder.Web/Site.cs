using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cinder.Core;

namespace Cinder.Web;

public sealed record SiteMember(string Name, IReadOnlyList<string> Roles);

public sealed record DiscordUser(string Id, string Username, string Name);

public sealed record SiteClaims(string Uid, string User, string Name, string Sid, long Iat, long Exp, long Gen);

public sealed class SiteSettings
{
    static readonly Regex invite = new(@"^https://(?:discord\.gg|discord\.com/invite)/[A-Za-z0-9-]{2,32}$");

    public SiteSettings(IReadOnlyDictionary<string, string> env)
    {
        string E(string k) => (env.GetValueOrDefault(k) ?? "").Trim();
        Host = E("SITE_HOST") is { Length: > 0 } h ? h.ToLowerInvariant() : "cinder.example.com";
        Origin = "https://" + Host;
        Redirect = E("DISCORD_SITE_REDIRECT") is { Length: > 0 } r ? r : Origin + "/auth/callback";
        Invite = invite.IsMatch(E("DISCORD_INVITE_URL")) ? E("DISCORD_INVITE_URL") : "";
        Pkce = E("SITE_PKCE") == "1";
        Key = E("SITE_SIGNING_KEY");
    }

    public string Host { get; }
    public string Origin { get; }
    public string Redirect { get; }
    public string Invite { get; }
    public bool Pkce { get; }
    public string Key { get; }
}

public sealed class SiteSigner(Memory memory, string given, Func<double> clock)
{
    public const string KeyName = "site_key";
    public const string GenName = "site_gen";
    public const int MaxToken = 1500;

    byte[] Key()
    {
        if (given.Length > 0) return Encoding.UTF8.GetBytes(given);
        var held = memory.GetState(KeyName);
        if (string.IsNullOrEmpty(held))
        {
            held = Signer.Base64Url(RandomNumberGenerator.GetBytes(48));
            memory.SetState(KeyName, held);
        }
        return Encoding.UTF8.GetBytes(held);
    }

    public long Gen() => long.TryParse(memory.GetState(GenName), out var g) ? g : 0;

    public void Revoke() => memory.SetState(GenName, Gen() + 1);

    public string Mac(string purpose, string body) => Signer.Base64Url(HMACSHA256.HashData(Key(), Encoding.UTF8.GetBytes("cinder-site." + purpose + "." + body)));

    public string Pack(string purpose, JsonObject data)
    {
        var body = Signer.Base64Url(Encoding.UTF8.GetBytes(data.ToJsonString()));
        return body + "." + Mac(purpose, body);
    }

    public JsonObject? Open(string purpose, string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxToken || token.Count(c => c == '.') != 1) return null;
        var dot = token.IndexOf('.');
        var body = token[..dot];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token[(dot + 1)..]), Encoding.UTF8.GetBytes(Mac(purpose, body)))) return null;
        try
        {
            return JsonNode.Parse(Signer.FromBase64Url(body)) as JsonObject;
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public long Now() => (long)Math.Floor(clock() * 1000);
}

public interface ISiteAuth
{
    bool Ready { get; }

    string ClientId { get; }

    Task<string> Exchange(string code, string? verifier);

    Task<DiscordUser> Me(string access);

    Task<SiteMember?> Member(string uid);

    Task<JsonNode?> Bot(string path);
}

public sealed class DiscordSite(Func<string> clientId, string secret, string botToken, long guildId, string redirect, HttpMessageHandler? handler = null) : ISiteAuth, IDisposable
{
    readonly HttpClient http = new(handler ?? new HttpClientHandler(), true) { Timeout = TimeSpan.FromSeconds(10) };

    public bool Ready => clientId().Length > 0 && secret.Length > 0;

    public string ClientId => clientId();

    public void Dispose() => http.Dispose();

    static ActivityError Nope() => new(401, "discord didn't accept that login, try again");

    static ActivityError Down() => new(502, "couldn't reach discord, try again in a bit");

    async Task<(int Status, JsonNode? Data)> Send(HttpRequestMessage msg)
    {
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(msg);
        }
        catch (Exception)
        {
            throw Down();
        }
        using (res)
        {
            try
            {
                return ((int)res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync()));
            }
            catch (Exception)
            {
                return ((int)res.StatusCode, null);
            }
        }
    }

    public async Task<string> Exchange(string code, string? verifier)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId(),
            ["client_secret"] = secret,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirect,
        };
        if (!string.IsNullOrEmpty(verifier)) form["code_verifier"] = verifier;
        var (status, node) = await Send(new HttpRequestMessage(HttpMethod.Post, DiscordAuth.Api + "/oauth2/token") { Content = new FormUrlEncodedContent(form) });
        if (status != 200 || node is not JsonObject data) throw Nope();
        return data["access_token"]?.GetValue<string>() is { Length: > 0 } t ? t : throw Nope();
    }

    public async Task<DiscordUser> Me(string access)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, DiscordAuth.Api + "/users/@me");
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        var (status, node) = await Send(msg);
        var data = node as JsonObject;
        var id = data?["id"]?.GetValue<string>() ?? "";
        if (status != 200 || id.Length == 0 || !id.All(char.IsAsciiDigit)) throw new ActivityError(401, "discord didn't say who you are");
        var user = data!["username"]?.GetValue<string>() ?? "";
        var name = data["global_name"]?.GetValue<string>() is { Length: > 0 } g ? g : user;
        return new DiscordUser(id, user, name.Length > 0 ? name : "someone");
    }

    public async Task<SiteMember?> Member(string uid)
    {
        if (guildId == 0 || botToken.Length == 0) throw new ActivityError(503, "she isn't connected to her server right now");
        var msg = new HttpRequestMessage(HttpMethod.Get, Py.F("%s/guilds/%d/members/%s", DiscordAuth.Api, guildId, uid));
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);
        var (status, node) = await Send(msg);
        var data = node as JsonObject;
        if (status == 404) return null;
        if (status != 200 || data == null) throw new ActivityError(503, "couldn't check the member list right now");
        var user = data["user"] as JsonObject;
        var name = data["nick"]?.GetValue<string>() is { Length: > 0 } nick ? nick
            : user?["global_name"]?.GetValue<string>() is { Length: > 0 } g ? g
            : user?["username"]?.GetValue<string>() ?? "someone";
        var roles = (data["roles"] as JsonArray)?.Select(r => r?.GetValue<string>() ?? "").Where(r => r.Length > 0).ToList() ?? [];
        return new SiteMember(name, roles);
    }

    public async Task<JsonNode?> Bot(string path)
    {
        if (botToken.Length == 0) return null;
        var msg = new HttpRequestMessage(HttpMethod.Get, DiscordAuth.Api + path);
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);
        var (status, data) = await Send(msg);
        return status == 200 ? data : null;
    }
}

public sealed class Site
{
    public const string OnKey = "site_on";
    public const string Session = "__Host-cinder_s";
    public const string Pending = "__Host-cinder_o";
    public const int Ttl = 12 * 3600;
    public const int LoginTtl = 600;
    public const double MemberTtl = 600;
    public const int MaxCode = 200;
    public static readonly string[] Nexts = ["/me", "/watch"];
    static readonly Regex word = new(@"^[A-Za-z0-9_-]{16,128}$");

    readonly Func<double> clock;
    readonly Func<double> mono;
    readonly Dictionary<string, (SiteMember? Member, double At)> members = new();
    readonly Dictionary<string, double> used = new();

    public Site(Memory memory, Config config, Platform platform, Activity activity, ISiteAuth? auth = null, IReadOnlyDictionary<string, string>? env = null,
        Func<double>? clock = null, Func<double>? mono = null, Watch? watch = null, IBot? client = null)
    {
        Memory = memory;
        Config = config;
        Platform = platform;
        Activity = activity;
        Client = client ?? activity.Client;
        Settings = new SiteSettings(env ?? platform.Env.Values);
        this.clock = clock ?? platform.Clock.Time;
        this.mono = mono ?? platform.Clock.Monotonic;
        Signer = new SiteSigner(memory, Settings.Key, this.clock);
        Limits = new Window(this.mono);
        Auth = auth ?? new DiscordSite(activity.ClientId, config.DiscordClientSecret.Value, config.DiscordToken, config.AllowedGuildId, Settings.Redirect);
        Watch = watch;
    }

    public Memory Memory { get; }
    public Config Config { get; }
    public Platform Platform { get; }
    public Activity Activity { get; }
    public IBot? Client { get; }
    public SiteSettings Settings { get; }
    public SiteSigner Signer { get; }
    public Window Limits { get; }
    public ISiteAuth Auth { get; }
    public Watch? Watch { get; set; }
    public Watch Live => Watch ?? Sharing.Live;

    public bool Enabled => Memory.GetState(OnKey) != "0";

    public void Hit(string key, int n, double per, string msg = "slow down")
    {
        var wait = Limits.Take(key, n, per);
        if (wait > 0) throw new ActivityError(429, Py.F("%s, try again in %.0fs", msg, Math.Ceiling(wait))) { Wait = wait };
    }

    static string Ip(Req req) => req.Header("X-Real-IP") is { Length: > 0 and < 64 } ip ? ip : "?";

    public static string Next(string? next) => Nexts.Contains(next) ? next! : "/me";

    static string Challenge(string verifier) => Cinder.Web.Signer.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public (string Url, string Cookie) Start(Req req, string? next)
    {
        if (!Enabled) throw new ActivityError(503, "the site is switched off right now");
        if (!Auth.Ready) throw new ActivityError(503, "logins aren't set up yet");
        Hit("start:" + Ip(req), 20, 60, "too many logins");
        Hit("start", 200, 60, "too many logins right now");
        var state = Platform.Secrets.TokenUrlSafe(24);
        var verifier = Platform.Secrets.TokenUrlSafe(48);
        var cookie = Signer.Pack("oauth", new JsonObject
        {
            ["state"] = state,
            ["verifier"] = Settings.Pkce ? verifier : "",
            ["next"] = Next(next),
            ["exp"] = (long)clock() + LoginTtl,
        });
        var q = new List<string>
        {
            "response_type=code",
            "client_id=" + Uri.EscapeDataString(Auth.ClientId),
            "scope=identify",
            "state=" + Uri.EscapeDataString(state),
            "redirect_uri=" + Uri.EscapeDataString(Settings.Redirect),
            "prompt=none",
        };
        if (Settings.Pkce)
        {
            q.Add("code_challenge=" + Challenge(verifier));
            q.Add("code_challenge_method=S256");
        }
        return ("https://discord.com/oauth2/authorize?" + string.Join("&", q), cookie);
    }

    public async Task<(SiteClaims? Claims, string Next, string Name)> Callback(Req req)
    {
        if (!Enabled) throw new ActivityError(503, "the site is switched off right now");
        Hit("back:" + Ip(req), 20, 60, "too many logins");
        Hit("back", 200, 60, "too many logins right now");
        var pending = Signer.Open("oauth", req.Cookies.GetValueOrDefault(Pending));
        if (req.Query.GetValueOrDefault("error") is { Length: > 0 }) throw new ActivityError(400, "you cancelled the discord login, no worries");
        var state = req.Query.GetValueOrDefault("state") ?? "";
        var code = req.Query.GetValueOrDefault("code") ?? "";
        if (pending == null || !word.IsMatch(state)) throw new ActivityError(400, "that login link is stale, start again");
        var held = pending["state"]?.GetValue<string>() ?? "";
        var exp = pending["exp"]?.GetValue<long>() ?? 0;
        if (held.Length == 0 || exp < clock() || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(held), Encoding.UTF8.GetBytes(state)))
            throw new ActivityError(400, "that login link is stale, start again");
        foreach (var k in used.Where(kv => kv.Value < clock()).Select(kv => kv.Key).ToList()) used.Remove(k);
        if (used.ContainsKey(state)) throw new ActivityError(400, "that login link was already used, start again");
        used[state] = exp;
        if (code.Length == 0 || code.Length > MaxCode) throw new ActivityError(400, "discord didn't send a login code");
        var verifier = pending["verifier"]?.GetValue<string>();
        var me = await Auth.Me(await Auth.Exchange(code, string.IsNullOrEmpty(verifier) ? null : verifier));
        var next = Next(pending["next"]?.GetValue<string>());
        var member = await Member(me.Id, true);
        if (member == null)
        {
            Platform.Out.Print("site: refused a non member");
            return (null, next, Activity.TidyName(me.Name));
        }
        var claims = Mint(me, member.Name);
        Platform.Out.Print(Py.F("site: %s logged in", claims.Name));
        return (claims, next, claims.Name);
    }

    public SiteClaims Mint(DiscordUser me, string name)
    {
        var now = Signer.Now();
        var user = Sharing.Norm(me.Username);
        return new SiteClaims(me.Id, user.Length > 0 ? user : me.Id, Activity.TidyName(name), Platform.Secrets.TokenUrlSafe(12), now, now / 1000 + Ttl, Signer.Gen());
    }

    public string Token(SiteClaims c) => Signer.Pack("session", new JsonObject
    {
        ["v"] = 1,
        ["uid"] = c.Uid,
        ["user"] = c.User,
        ["name"] = c.Name,
        ["sid"] = c.Sid,
        ["iat"] = c.Iat,
        ["exp"] = c.Exp,
        ["gen"] = c.Gen,
    });

    public SiteClaims? Check(string? token)
    {
        if (!Enabled) return null;
        var o = Signer.Open("session", token);
        if (o == null) return null;
        try
        {
            if (o["v"]?.GetValue<long>() != 1) return null;
            var c = new SiteClaims(o["uid"]!.GetValue<string>(), o["user"]!.GetValue<string>(), o["name"]!.GetValue<string>(), o["sid"]!.GetValue<string>(),
                o["iat"]!.GetValue<long>(), o["exp"]!.GetValue<long>(), o["gen"]!.GetValue<long>());
            if (c.Uid.Length == 0 || !c.Uid.All(char.IsAsciiDigit) || c.Sid.Length == 0) return null;
            if (c.Exp <= clock() || c.Iat > Signer.Now() + 60000 || c.Gen != Signer.Gen()) return null;
            if (long.TryParse(Memory.GetState("site_out:" + c.Uid), out var since) && c.Iat <= since) return null;
            return c;
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or FormatException)
        {
            return null;
        }
    }

    public string Csrf(SiteClaims c) => Signer.Mac("csrf", c.Sid)[..32];

    public bool CsrfOk(SiteClaims c, string? sent) =>
        !string.IsNullOrEmpty(sent) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(Csrf(c)));

    public void Logout(SiteClaims c)
    {
        Memory.SetState("site_out:" + c.Uid, Signer.Now());
        members.Remove(c.Uid);
        Live.StopUser(WatchName(c));
        Platform.Out.Print(Py.F("site: %s logged out", c.Name));
    }

    public async Task<SiteMember?> Member(string uid, bool fresh = false)
    {
        var now = mono();
        if (!fresh && members.TryGetValue(uid, out var hit) && now - hit.At < MemberTtl) return hit.Member;
        var m = await Auth.Member(uid);
        members[uid] = (m, now);
        if (members.Count > 5000) members.Clear();
        return m;
    }

    public bool Owner(SiteClaims c) => Config.OwnerId != 0 && c.Uid == Py.Str(Config.OwnerId);

    public static string ListName(string uid) => uid + "@discord";

    public static string WatchName(SiteClaims c) => c.User + "@discord";

    public bool MayWatch(SiteClaims c) => Owner(c) || Live.MayOpen(ListName(c.Uid));

    public long Uid(SiteClaims c) => long.Parse(c.Uid);

    public bool Crew(SiteMember m) => Client?.Gate?.CrewId() is { } crew && m.Roles.Contains(Py.Str(crew));

    public Row Standing(SiteClaims c, SiteMember m)
    {
        var uid = Uid(c);
        return new Row
        {
            ["answered"] = Memory.HasAnswered(uid),
            ["learning"] = Memory.IsOptedIn(uid),
            ["crew"] = Crew(m),
            ["dms"] = Memory.GetState(Py.F("nodm:%d", uid)) != "1",
            ["watch"] = MayWatch(c),
        };
    }

    public string Change(SiteClaims c, string action, bool sure)
    {
        var uid = Uid(c);
        Hit("act:" + c.Uid, 20, 60);
        switch (action)
        {
            case "optin":
                if (!Memory.HasAnswered(uid)) throw new ActivityError(409, "finish Verify in the server first, then you can pick here");
                Memory.SetOptin(uid, true);
                return "you're opted in. she'll learn from your messages from now on.";
            case "optout":
            case "forget":
                if (!sure) throw new ActivityError(400, "tick the box to confirm first");
                Hit("forget:" + c.Uid, 3, 3600, "you just did that");
                Feedback.Forget(Memory, uid);
                var count = Memory.ForgetUser(uid);
                Platform.Out.Print(Py.F("site: %s asked to %s", c.Name, action));
                return action == "forget" ? Py.F("done. %d of your messages and her notes about you are gone, and you're opted out.", count) : Py.F("you're opted out, and %d of your stored messages are gone.", count);
            case "dm_off":
                Messaging.NodmCommand(Memory, uid, "off");
                return "ok, she won't dm you.";
            case "dm_on":
                Messaging.NodmCommand(Memory, uid, "on");
                return "ok, she may dm you when someone asks her to pass something on.";
        }
        throw new ActivityError(400, "unknown action");
    }

    public void SetEnabled(bool on)
    {
        Memory.SetState(OnKey, on ? "1" : "0");
        if (!on) Kill();
    }

    public int Kill()
    {
        Signer.Revoke();
        members.Clear();
        var stopped = 0;
        foreach (var s in Live.Sessions.Values.Where(s => s.User.EndsWith("@discord", StringComparison.Ordinal)).ToList())
            if (Live.Drop(s.Sid)) stopped++;
        Platform.Out.Print("site: kill switch, every site session ended");
        return stopped;
    }

    public Row Board() => new()
    {
        ["enabled"] = Enabled,
        ["ready"] = Auth.Ready,
        ["host"] = Settings.Host,
        ["redirect"] = Settings.Redirect,
        ["invite"] = Settings.Invite.Length > 0,
        ["pkce"] = Settings.Pkce,
        ["sharing"] = (long)Live.Sessions.Values.Count(s => s.User.EndsWith("@discord", StringComparison.Ordinal)),
    };
}
