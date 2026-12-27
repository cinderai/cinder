using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cinder.Core;

namespace Cinder.Web;

public sealed class ActivityError(int status, string text) : Exception(text)
{
    public int Status { get; } = status;
    public double Wait { get; init; }
}

public sealed record Claims(string Uid, string Name, long Iat, long Exp, long Gen);

public sealed class Signer(Memory memory, IReadOnlyDictionary<string, string> env, Func<double> clock)
{
    public const string GenKey = "activity_gen";
    public const string SignKey = "activity_key";
    public const int Ttl = 900;
    public const int Skew = 60;
    public const int MaxToken = 1024;

    byte[] Key()
    {
        var given = (env.GetValueOrDefault("ACTIVITY_SIGNING_KEY") ?? "").Trim();
        if (given.Length > 0) return Encoding.UTF8.GetBytes(given);
        var held = memory.GetState(SignKey);
        if (string.IsNullOrEmpty(held))
        {
            held = Base64Url(RandomNumberGenerator.GetBytes(48));
            memory.SetState(SignKey, held);
        }
        return Encoding.UTF8.GetBytes(held);
    }

    public long Gen() => long.TryParse(memory.GetState(GenKey), out var g) ? g : 0;

    public void Revoke() => memory.SetState(GenKey, Gen() + 1);

    public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
    }

    public string Sign(string body) => Base64Url(HMACSHA256.HashData(Key(), Encoding.UTF8.GetBytes("cinder-activity." + body)));

    public (string Token, Claims Claims) Mint(string uid, string name, int ttl = Ttl)
    {
        var now = (long)clock();
        var claims = new Claims(uid, Activity.TidyName(name), now, now + ttl, Gen());
        var json = new JsonObject
        {
            ["exp"] = claims.Exp,
            ["gen"] = claims.Gen,
            ["iat"] = claims.Iat,
            ["name"] = claims.Name,
            ["uid"] = claims.Uid,
            ["v"] = 1,
        }.ToJsonString();
        var body = Base64Url(Encoding.UTF8.GetBytes(json));
        return (body + "." + Sign(body), claims);
    }

    public Claims? Check(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxToken || token.Count(c => c == '.') != 1) return null;
        var dot = token.IndexOf('.');
        var body = token[..dot];
        var sig = token[(dot + 1)..];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sig), Encoding.UTF8.GetBytes(Sign(body)))) return null;
        try
        {
            if (JsonNode.Parse(FromBase64Url(body)) is not JsonObject o) return null;
            if (o["v"]?.GetValue<long>() != 1) return null;
            var uid = o["uid"]?.GetValue<string>() ?? "";
            if (uid.Length == 0 || !uid.All(char.IsAsciiDigit)) return null;
            var claims = new Claims(uid, o["name"]?.GetValue<string>() ?? "someone", o["iat"]!.GetValue<long>(), o["exp"]!.GetValue<long>(), o["gen"]!.GetValue<long>());
            return Fresh(claims) ? claims : null;
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or System.Text.Json.JsonException or NullReferenceException)
        {
            return null;
        }
    }

    public bool Fresh(Claims c)
    {
        var now = clock();
        return c.Exp > now && c.Iat <= now + Skew && c.Gen == Gen();
    }
}

public sealed class Window(Func<double> clock)
{
    readonly Dictionary<string, Queue<double>> hits = new();

    public double Take(string key, int n, double per)
    {
        var now = clock();
        if (!hits.TryGetValue(key, out var q)) hits[key] = q = new Queue<double>();
        while (q.Count > 0 && now - q.Peek() >= per) q.Dequeue();
        if (q.Count >= n) return Math.Max(0.05, per - (now - q.Peek()));
        q.Enqueue(now);
        if (hits.Count > 5000)
            foreach (var k in hits.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList()) hits.Remove(k);
        return 0;
    }
}

public interface IActivityAuth
{
    bool Ready { get; }

    Task<string> Exchange(string code);

    Task<(string Id, string Name)> Me(string access);

    Task<string?> Member(string uid);
}

public sealed class DiscordAuth(Func<string> clientId, string secret, string botToken, long guildId, Func<long, string?>? cached = null, HttpMessageHandler? handler = null) : IActivityAuth, IDisposable
{
    public const string Api = "https://discord.com/api/v10";
    readonly HttpClient http = new(handler ?? new HttpClientHandler(), true) { Timeout = TimeSpan.FromSeconds(10) };

    public bool Ready => clientId().Length > 0 && secret.Length > 0;

    public void Dispose() => http.Dispose();

    static ActivityError Nope() => new(401, "discord didn't accept that login, try opening the activity again");

    static ActivityError Down() => new(502, "couldn't reach discord to check your login");

    async Task<JsonObject?> Send(HttpRequestMessage msg, Func<ActivityError> refused)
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
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound && refused == Missing) return null;
            if (!res.IsSuccessStatusCode) throw refused();
            try
            {
                return JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject;
            }
            catch (Exception)
            {
                throw refused();
            }
        }
    }

    static ActivityError Missing() => new(503, "couldn't check the member list right now");

    public async Task<string> Exchange(string code)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, Api + "/oauth2/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId(),
                ["client_secret"] = secret,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = Environment.GetEnvironmentVariable("DISCORD_REDIRECT_URI") is { Length: > 0 } r ? r : "https://cinder.example.com/activity/",
            }),
        };
        var data = await Send(msg, Nope);
        return data?["access_token"]?.GetValue<string>() is { Length: > 0 } t ? t : throw Nope();
    }

    public async Task<(string Id, string Name)> Me(string access)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, Api + "/users/@me");
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        ActivityError Who() => new(401, "discord didn't say who you are");
        var data = await Send(msg, Who);
        var id = data?["id"]?.GetValue<string>() ?? "";
        if (id.Length == 0 || !id.All(char.IsAsciiDigit)) throw Who();
        var name = data!["global_name"]?.GetValue<string>() is { Length: > 0 } g ? g : data["username"]?.GetValue<string>() ?? "someone";
        return (id, name);
    }

    public async Task<string?> Member(string uid)
    {
        if (guildId == 0 || botToken.Length == 0) throw new ActivityError(503, "she isn't connected to her server right now");
        if (cached?.Invoke(long.Parse(uid)) is { Length: > 0 } known) return known;
        var msg = new HttpRequestMessage(HttpMethod.Get, Py.F("%s/guilds/%d/members/%s", Api, guildId, uid));
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);
        var data = await Send(msg, Missing);
        if (data == null) return null;
        var user = data["user"] as JsonObject;
        return data["nick"]?.GetValue<string>() is { Length: > 0 } nick ? nick
            : user?["global_name"]?.GetValue<string>() is { Length: > 0 } g ? g
            : user?["username"]?.GetValue<string>() ?? "someone";
    }
}

public sealed class Stage
{
    public const string OwnerKey = "activity_screen_on";
    public const string LiveKey = "activity_live";
    public const double Gap = 0.7;
    public const int MaxFrame = 600 * 1024;
    public const double AloneOff = 300;
    public const double IdleOff = 1800;
    public static readonly string[] BlockDefault = ["vesktop", "discord", "cinder.env"];

    static readonly Regex adult = new(@"\b(?:nude|nudity|naked|porn\w*|nsfw|sex\w*|genital\w*|nipples?|hentai|explicit|erotic\w*|topless|lingerie|fetish\w*|boobs?|breasts?|penis|vagina|cum)\b", RegexOptions.IgnoreCase);
    static readonly Regex privy = new(@"\b(?:incognito|private\s+(?:browsing|window|mode)|passwords?|keepass\w*|bitwarden|1password|vaultwarden|log\s?in|sign\s?in|2fa|otp|bank\w*|authelia|steam\s+guard|microsoft\s+account|roblox\s+log\s?in|token|secret|api\s*keys?)\b", RegexOptions.IgnoreCase);

    readonly Memory memory;
    readonly Func<Task<byte[]>>? grab;
    readonly Func<Task<IReadOnlyList<string>>>? windows;
    readonly Func<double> clock;
    readonly string? blockPath;
    readonly IReadOnlyDictionary<string, string> env;
    readonly SemaphoreSlim gate = new(1, 1);
    byte[]? jpeg;
    double? at;
    double? onAt;
    double watchedAt;
    double changedAt;
    string? lastWindows;

    public Stage(Memory memory, Func<Task<byte[]>>? grab, Func<Task<IReadOnlyList<string>>>? windows, Func<double> clock, string? blockPath = null, IReadOnlyDictionary<string, string>? env = null)
    {
        this.memory = memory;
        this.grab = grab;
        this.windows = windows;
        this.clock = clock;
        this.blockPath = blockPath;
        this.env = env ?? new Dictionary<string, string>();
    }

    public bool Hidden { get; private set; }

    public bool OwnerOn => memory.GetState(OwnerKey) == "1";

    public bool HerOn => memory.GetState(LiveKey) == "1";

    public void Started()
    {
        var now = clock();
        onAt = watchedAt = changedAt = now;
    }

    public string? Sweep(bool viewers = false)
    {
        if (!HerOn)
        {
            onAt = null;
            lastWindows = null;
            return null;
        }
        var now = clock();
        if (onAt == null) Started();
        if (viewers) watchedAt = now;
        string? why = now - Math.Max(onAt!.Value, watchedAt) >= AloneOff ? "nobody watching" : now - changedAt >= IdleOff ? "idle" : null;
        if (why == null) return null;
        memory.SetState(LiveKey, "0");
        Drop();
        onAt = null;
        lastWindows = null;
        return why;
    }

    bool Allowed => OwnerOn && HerOn && grab != null && windows != null;

    public string Mode => !OwnerOn ? "locked" : !HerOn ? "off" : Hidden ? "hidden" : "live";

    public void Drop()
    {
        jpeg = null;
        at = null;
        Hidden = false;
    }

    public IReadOnlyList<string> BlockWords()
    {
        var words = new List<string>(BlockDefault);
        foreach (var w in (env.GetValueOrDefault("ACTIVITY_BLOCK") ?? "").Split(',')) if (w.Trim().Length > 0) words.Add(w.Trim().ToLowerInvariant());
        if (blockPath != null && File.Exists(blockPath))
        {
            foreach (var raw in File.ReadAllLines(blockPath))
            {
                var line = raw.Trim().ToLowerInvariant();
                if (line.StartsWith('-')) words.Remove(line[1..].Trim());
                else if (line.Length > 0 && !line.StartsWith('#')) words.Add(line);
            }
        }
        return words.Distinct().ToList();
    }

    public static bool Blocked(string line, IReadOnlyList<string> extra)
    {
        var low = line.ToLowerInvariant();
        if (extra.Any(w => w.Length > 0 && low.Contains(w, StringComparison.Ordinal))) return true;
        return adult.IsMatch(line) || WebTools.Nsfw.Search(line) != null || privy.IsMatch(line) || Desktop.Secrets.Search(line) != null || SafetyTerms.Minor(line) != null;
    }

    public static bool Adult(string text) => adult.IsMatch(text);

    public async Task<string?> Gate()
    {
        if (SteamGuard.ControlOn) return "owner has control";
        if (windows == null) return "no window check";
        return await Scan() == null ? "login or blocked window" : null;
    }

    async Task<string?> Scan()
    {
        if (SteamGuard.IsOpen) return null;
        IReadOnlyList<string> lines;
        try
        {
            lines = await windows!();
        }
        catch (Exception)
        {
            return null;
        }
        var words = BlockWords();
        return lines.Any(l => Blocked(l, words)) ? null : string.Join("\n", lines);
    }

    async Task<string?> Observe()
    {
        var seen = await Scan();
        if (seen != null)
        {
            if (seen != lastWindows)
            {
                if (lastWindows != null) changedAt = clock();
                lastWindows = seen;
            }
        }
        return seen;
    }

    public async Task<string> Peek()
    {
        Sweep();
        if (SteamGuard.ControlOn)
        {
            Drop();
            Hidden = true;
            return "hidden";
        }
        if (!Allowed)
        {
            Drop();
            return Mode;
        }
        watchedAt = clock();
        var seen = await Observe();
        if (!Allowed)
        {
            Drop();
            return Mode;
        }
        Hidden = seen == null;
        if (Hidden) jpeg = null;
        return Mode;
    }

    (string, byte[]?) Cached() => jpeg != null ? ("live", jpeg) : ("hidden", null);

    public async Task<(string State, byte[]? Jpeg)> Frame()
    {
        Sweep();
        if (SteamGuard.ControlOn)
        {
            Drop();
            Hidden = true;
            return ("hidden", null);
        }
        if (Allowed) watchedAt = clock();
        if (!Allowed)
        {
            Drop();
            return (Mode, null);
        }
        if (at is { } t0 && clock() - t0 < Gap) return Cached();
        await gate.WaitAsync();
        try
        {
            if (at is { } t1 && clock() - t1 < Gap) return Cached();
            byte[]? data = null;
            try
            {
                var before = await Observe();
                if (before != null)
                {
                    data = await grab!();
                    if (await Scan() != before) data = null;
                }
            }
            catch (Exception)
            {
                data = null;
            }
            if (data == null || data.Length > MaxFrame || data.Length < 3 || data[0] != 0xFF || data[1] != 0xD8 || data[2] != 0xFF) data = null;
            if (!Allowed)
            {
                Drop();
                return (Mode, null);
            }
            at = clock();
            jpeg = data;
            Hidden = data == null;
            return Cached();
        }
        finally
        {
            gate.Release();
        }
    }

    public static Func<Task<byte[]>> X11Frame(Platform platform, string display, string xauth) => async () =>
    {
        var env = new Dictionary<string, string>(platform.Env.Values) { ["DISPLAY"] = display };
        if (xauth.Length > 0) env["XAUTHORITY"] = xauth;
        var done = await platform.Processes.Run(
            ["ffmpeg", "-loglevel", "error", "-f", "x11grab", "-i", display, "-frames:v", "1", "-vf", "scale='min(960,iw)':-2", "-q:v", "8", "-f", "image2pipe", "-vcodec", "mjpeg", "pipe:1"],
            8, env: env);
        if (done.Code != 0 || done.Stdout.Length == 0) throw new ScreenError("nothing was captured");
        return done.Stdout;
    };

    public static Func<Task<IReadOnlyList<string>>> X11Windows(Platform platform, string display, string xauth) => async () =>
    {
        var env = new Dictionary<string, string>(platform.Env.Values) { ["DISPLAY"] = display };
        if (xauth.Length > 0) env["XAUTHORITY"] = xauth;
        var done = await platform.Processes.Run(["wmctrl", "-lx"], 5, env: env);
        if (done.Code != 0) throw new ScreenError("wmctrl failed");
        return WindowLines(Encoding.UTF8.GetString(done.Stdout));
    };

    public static IReadOnlyList<string> WindowLines(string text)
    {
        var output = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3) output.Add(parts[2]);
        }
        return output;
    }
}

public sealed class Relay(AvatarBus? bus = null, int cap = Relay.MaxViewers)
{
    public const int MaxViewers = 30;
    readonly List<AvatarSub> viewers = new();
    AvatarSub? tap;

    public AvatarBus Bus => bus ?? Avatar.Bus;

    public int Count => viewers.Count;

    public AvatarSub? Tap => tap;

    public AvatarSub? Join()
    {
        if (viewers.Count >= cap) return null;
        var v = new AvatarSub(64);
        foreach (var ev in Bus.Replay()) v.Q.PutNowait(ev);
        viewers.Add(v);
        tap ??= Fresh();
        return v;
    }

    AvatarSub Fresh()
    {
        var sub = Bus.Subscribe();
        while (!sub.Empty) sub.Take();
        return sub;
    }

    public void Leave(AvatarSub v)
    {
        v.Dead = true;
        viewers.Remove(v);
        if (viewers.Count == 0 && tap != null)
        {
            Bus.Drop(tap);
            tap = null;
        }
    }

    public void Drain()
    {
        if (tap == null) return;
        while (!tap.Empty)
        {
            var ev = tap.Take();
            if (ev == null)
            {
                Bus.Drop(tap);
                tap = viewers.Count > 0 ? Fresh() : null;
                return;
            }
            foreach (var v in viewers.ToList())
            {
                try
                {
                    v.Q.PutNowait((JsonObject)ev.DeepClone());
                }
                catch (QueueFull)
                {
                    viewers.Remove(v);
                    v.End();
                }
            }
        }
    }

    public void Close()
    {
        foreach (var v in viewers.ToList()) v.End();
        viewers.Clear();
        if (tap != null)
        {
            Bus.Drop(tap);
            tap = null;
        }
    }
}

public sealed class Activity : IShareStage
{
    public const string OnKey = "activity_on";
    public const int MaxCode = 200;
    public const double FrameEvery = 0.4;
    public const int StreamsEach = 3;
    public const double StatusTtl = 3.0;
    public const double DoingTtl = 10.0;
    public const int SaidKeep = 8;
    static readonly Regex unsafeChars = new(@"[\x00-\x1f\x7f<>]");
    static readonly Regex mock = new(@"^mock:(\d{1,20}):(.{1,32})$", RegexOptions.Singleline);
    static readonly Regex spaces = new(@"\s+");

    readonly Platform platform;
    readonly Func<double> clock;
    readonly Func<double> mono;
    readonly Func<Task<string>> doing;
    readonly Dictionary<string, int> streams = new();
    readonly Redactor redact = new();
    string doingText = "";
    double? doingAt;
    Row? snap;
    double snapAt;

    public Activity(Memory memory, Config config, Platform platform, IBot? client = null, Stage? stage = null, IActivityAuth? auth = null, Relay? relay = null,
        Func<Task<string>>? doing = null, IReadOnlyDictionary<string, string>? env = null, Func<double>? clock = null, Func<double>? mono = null)
    {
        Memory = memory;
        Config = config;
        this.platform = platform;
        Client = client;
        Env = env ?? platform.Env.Values;
        Dev = (Env.GetValueOrDefault("ACTIVITY_DEV") ?? "").Trim() == "1";
        this.clock = clock ?? platform.Clock.Time;
        this.mono = mono ?? platform.Clock.Monotonic;
        Signer = new Signer(memory, Env, this.clock);
        Limits = new Window(this.mono);
        Stage = stage ?? new Stage(memory, null, null, this.mono, env: Env);
        Auth = auth ?? new DiscordAuth(ClientId, config.DiscordClientSecret.Value, config.DiscordToken, config.AllowedGuildId, client?.MemberName);
        Relay = relay ?? new Relay();
        this.doing = doing ?? (() => Task.FromResult(LifeDoing()));
    }

    public Memory Memory { get; }
    public Config Config { get; }
    public IBot? Client { get; }
    public IReadOnlyDictionary<string, string> Env { get; }
    public bool Dev { get; }
    public Signer Signer { get; }
    public Window Limits { get; }
    public Stage Stage { get; }

    public AutoShare? Auto { get; set; }

    public string StreamMode => Stage.Mode;

    public bool StreamBlocked(string windowLine) => Stage.Blocked(windowLine, Stage.BlockWords());

    public VideoBus? Video { get; set; }
    public IActivityAuth Auth { get; }
    public Relay Relay { get; }

    public static string TidyName(string? name)
    {
        var s = unsafeChars.Replace(name ?? "", "").Trim();
        if (s.Length > 32) s = s[..32];
        return s.Length > 0 ? s : "someone";
    }

    public string ClientId() => Config.DiscordClientId.Trim() is { Length: > 0 } id ? id : Client?.SelfId is { } self ? self.ToString() : "";

    public bool Enabled => Memory.GetState(OnKey) != "0";

    public bool OwnerOn => Stage.OwnerOn;

    public bool HerOn
    {
        get
        {
            Sweep();
            return Stage.HerOn;
        }
    }

    public bool InVoice => Client?.Voice?.Connected ?? false;

    public int Viewers => Relay.Count;

    public void Sweep()
    {
        if (Stage.Sweep(Relay.Count > 0) is { } why)
        {
            Forget();
            platform.Out.Print(Py.F("activity: screen hidden again, %s", why));
        }
    }

    public async Task Sweeper(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            await platform.Clock.Sleep(30, ct);
            try
            {
                Sweep();
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                platform.Out.Print(Py.F("activity sweep failed: %s", err.Message));
            }
        }
    }

    public Claims Check(string? header)
    {
        if (!Enabled) throw new ActivityError(503, "the activity is turned off right now");
        var h = header ?? "";
        var space = h.IndexOf(' ');
        if (space < 0 || !h[..space].Equals("bearer", StringComparison.OrdinalIgnoreCase)) throw new ActivityError(401, "log in first");
        return Signer.Check(h[(space + 1)..].Trim()) ?? throw new ActivityError(401, "your session ran out, reopen the activity");
    }

    public bool IsOwner(Claims c) => Config.OwnerId != 0 && c.Uid == Config.OwnerId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public async Task<List<Row>> Asks(Claims c)
    {
        if (!IsOwner(c) || Launchers.Instance is not { } l) return [];
        var now = platform.Clock.Time();
        return (await l.Live()).Select(r => RobloxApprovals.View(r, now)).ToList();
    }

    public async Task<string> Answer(Claims c, string id, string decision)
    {
        if (!IsOwner(c) || Launchers.Instance is not { } l) throw new ActivityError(403, Identity.Now.Fill("only ned can answer that"));
        Hit("ask:" + c.Uid, 20, 60);
        return await l.Answer(true, id, decision);
    }

    public bool StillGood(Claims c) => Enabled && Signer.Fresh(c);

    public void Hit(string key, int n, double per, string msg = "slow down")
    {
        var wait = Limits.Take(key, n, per);
        if (wait > 0) throw new ActivityError(429, Py.F("%s, try again in %.1fs", msg, wait)) { Wait = wait };
    }

    public void Touch(Claims c) => Hit("any:" + c.Uid, 240, 60);

    public async Task<Row> Login(string? code)
    {
        if (!Enabled) throw new ActivityError(503, "the activity is turned off right now");
        Hit("login", 30, 60, "too many logins right now");
        code = (code ?? "").Trim();
        if (code.Length == 0 || code.Length > MaxCode) throw new ActivityError(400, "missing login code");
        string id, name;
        var m = mock.Match(code);
        if (code.StartsWith("mock:", StringComparison.Ordinal))
        {
            if (!Dev || !m.Success) throw new ActivityError(401, "mock logins only work in dev mode");
            (id, name) = (m.Groups[1].Value, m.Groups[2].Value);
        }
        else
        {
            if (!Auth.Ready) throw new ActivityError(503, Identity.Now.Fill("the activity isn't set up yet, ned has to add the client secret"));
            (id, name) = await Auth.Me(await Auth.Exchange(code));
        }
        return await Issue(id, name);
    }

    async Task<Row> Issue(string uid, string fallback)
    {
        var name = await Auth.Member(uid);
        if (string.IsNullOrEmpty(name))
        {
            platform.Out.Print("activity: refused a non member");
            throw new ActivityError(403, "only people in her server can watch");
        }
        var (token, c) = Signer.Mint(uid, name ?? fallback);
        Memory.Usage.Add(Use.Web);
        platform.Out.Print(Py.F("activity: %s is watching", c.Name));
        return new Row
        {
            ["token"] = token,
            ["exp"] = c.Exp,
            ["now"] = (long)Math.Floor(clock() * 1000),
            ["user"] = new Row { ["id"] = c.Uid, ["name"] = c.Name },
        };
    }

    public Task<Row> Refresh(Claims c)
    {
        Hit("refresh:" + c.Uid, 10, 60);
        return Issue(c.Uid, c.Name);
    }

    public Task<(string State, byte[]? Jpeg)> Frame(Claims c)
    {
        Hit("frame:" + c.Uid, 1, FrameEvery, "too many frames");
        return Stage.Frame();
    }

    string LifeDoing()
    {
        var now = clock();
        var rng = new PyRandom((long)Math.Floor(now / 600));
        var state = Life.Refresh(Life.Load(Memory, now, rng), now, rng);
        var live = Life.DesktopActivity();
        return live.Length > 0 ? live : Life.Render(state["activity"]?.ToString(), state);
    }

    public string? SafeLine(string? text)
    {
        var s = Avatar.Tag.Sub("", spaces.Replace(text ?? "", " ").Trim()).Trim();
        if (s.Length == 0 || Stage.Adult(s) || WebTools.Nsfw.Search(s) != null || SafetyTerms.Minor(s) != null) return null;
        s = unsafeChars.Replace(redact.Invoke(s), "");
        if (s.Length > 160) s = s[..160];
        return s.Length > 0 ? s : null;
    }

    async Task<string> Doing()
    {
        var now = mono();
        if (doingAt == null || now - doingAt >= DoingTtl)
        {
            doingAt = now;
            try
            {
                doingText = SafeLine(await doing()) ?? "";
            }
            catch (Exception)
            {
                doingText = "";
            }
        }
        return doingText;
    }

    public string? Mood()
    {
        var name = Memory.GetState("mood") ?? Avatar.Bus.Mood;
        return name != null && Avatar.Moods.Contains(name) ? name : null;
    }

    public List<Row> Said()
    {
        var output = new List<Row>();
        foreach (var (ts, text) in Avatar.Bus.Said.TakeLast(SaidKeep))
            if (SafeLine(text) is { } line) output.Add(new Row { ["t"] = (long)Math.Floor(ts * 1000), ["text"] = line });
        return output;
    }

    public async Task<Row> Status()
    {
        var now = mono();
        if (snap != null && now - snapAt < StatusTtl) return snap;
        Sweep();
        var voice = Client?.Voice;
        snap = new Row
        {
            ["in_voice"] = voice?.Connected ?? false,
            ["talking"] = voice?.Talking ?? false,
            ["mood"] = Mood(),
            ["doing"] = await Doing(),
            ["screen"] = Stage.Mode,
            ["said"] = Said(),
        };
        snapAt = now;
        return snap;
    }

    public void Forget() => snap = null;

    public AvatarSub Open(Claims c)
    {
        if (streams.GetValueOrDefault(c.Uid) >= StreamsEach) throw new ActivityError(429, "too many open views");
        var v = Relay.Join() ?? throw new ActivityError(429, "too many people watching right now");
        streams[c.Uid] = streams.GetValueOrDefault(c.Uid) + 1;
        return v;
    }

    public void Close(Claims c, AvatarSub v)
    {
        Relay.Leave(v);
        var left = streams.GetValueOrDefault(c.Uid, 1) - 1;
        if (left > 0) streams[c.Uid] = left;
        else streams.Remove(c.Uid);
    }

    public string SetLive(bool on)
    {
        if (on && !Stage.OwnerOn) return Identity.Now.Fill("ned has the activity screen locked off right now");
        Memory.SetState(Stage.LiveKey, on ? "1" : "0");
        if (on) Stage.Started();
        else Stage.Drop();
        Forget();
        return Py.F("your desktop is %s in the activity", on ? "live" : "hidden");
    }

    public void SetScreen(bool on)
    {
        Memory.SetState(Stage.OwnerKey, on ? "1" : "0");
        if (!on) Stage.Drop();
        Forget();
    }

    public void SetEnabled(bool on)
    {
        Memory.SetState(OnKey, on ? "1" : "0");
        if (!on) Relay.Close();
        Forget();
    }

    public void Kill()
    {
        Memory.SetState(Stage.OwnerKey, "0");
        Memory.SetState(Stage.LiveKey, "0");
        Stage.Drop();
        Signer.Revoke();
        Relay.Close();
        Forget();
        platform.Out.Print("activity: kill switch, screen locked and every session ended");
    }

    public Row Board()
    {
        Sweep();
        return BoardRow();
    }

    Row BoardRow() => new()
    {
        ["enabled"] = Enabled,
        ["ready"] = Auth.Ready,
        ["client_id"] = ClientId(),
        ["dev"] = Dev,
        ["screen_switch"] = Stage.OwnerOn,
        ["live"] = Stage.HerOn,
        ["screen"] = Stage.Mode,
        ["viewers"] = (long)Relay.Count,
        ["block"] = Stage.BlockWords().ToList(),
        ["auto_share"] = Auto?.Board() ?? new Row { ["on"] = false, ["state"] = "none", ["why"] = "not running", ["mine"] = false },
    };
}
