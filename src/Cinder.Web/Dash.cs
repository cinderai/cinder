using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class Limiter(Func<double> clock)
{
    public Func<double> Clock { get; } = clock;
    public Dictionary<string, double> Last { get; } = new();

    public void Hit(string key, double gap)
    {
        var now = Clock();
        if (Last.TryGetValue(key, out var last) && now - last < gap)
            throw new Fail(429, Py.F("slow down, try again in %.1fs", gap - (now - last)));
        Last[key] = now;
    }

    public double Left(string key, double gap) => Last.TryGetValue(key, out var last) ? Math.Max(0.0, gap - (Clock() - last)) : 0;
}

public sealed class Cached(Func<Task<object?>> fetch, double ttl, Func<double> clock)
{
    readonly AsyncLock gate = new();
    double? at;
    object? value;

    public double? At { get => at; set => at = value; }

    public async Task<object?> Get()
    {
        using (await gate.Hold())
        {
            if (at == null || clock() - at >= ttl)
            {
                value = await fetch();
                at = clock();
            }
            return value;
        }
    }
}

public partial class Dash
{
    public const int Small = 64 * 1024;
    public const string Cookie = "cinder_csrf";
    public static readonly PyRegex SnowflakeRe = Py.Re(@"^\d{15,21}$");
    public static readonly PyRegex Backup = Py.Re(@"^(persona|appearance|look)-\d{8}-\d{6}-\d{3}\.(md|txt)$");
    public static readonly Dictionary<string, string> Files = new() { ["persona"] = "persona.md", ["appearance"] = "appearance.md", ["look"] = "look.txt" };
    public static readonly Dictionary<string, string> Switches = new() { ["screen"] = "screen_on", ["web"] = "web_on", ["profile"] = "profile_on", ["desktop"] = "desktop_on", ["self_status"] = "self_status_on", ["auto_share"] = AutoShare.Key, ["join_greet"] = "join_greet_on" };
    public static readonly Dictionary<string, int> Limits = new()
    {
        ["/api/profile/picture"] = 12 * 1024 * 1024,
        ["/api/refs/upload"] = UploadLimit,
        ["/api/persona/save"] = 512 * 1024,
        ["/api/persona/diff"] = 512 * 1024,
        ["/api/mc/upload/chunk"] = ChunkBody + 4096,
        ["/api/control/input"] = 256 * 1024,
        ["/api/control/text"] = 64 * 1024,
    };
    public static readonly (string Name, string What, bool Owner)[] Commands =
    [
        ("say", "make her say something here", true),
        ("image", "draw something", true),
        ("join / leave", "voice channel", true),
        ("setup [undo]", "consent gate and crew role", true),
        ("pings on|off", "reminder pings in #start-here", true),
        ("screen on|off", "screenshots and clips", true),
        ("web on|off", "web search and pictures", true),
        ("desktop on|off", "her own computer", true),
        ("profile on|off", "she may change her own profile", true),
        ("messaging on|off", "she reads, posts and relays across channels", true),
        ("dms on|off", "she may dm people when asked", true),
        ("nodm on|off", "stop her from dming you", false),
        ("wipe", "delete all her notes", true),
        ("unload", "free the GPU", true),
        ("train auto on|off", "retrain in her quietest hours", true),
        ("status", "how she's doing", false),
        ("forget", "delete your messages and opt out", false),
        ("optin / optout", "training consent", false),
    ];

    public static Func<Task<string>>? DefaultSmi { get; set; }
    public static Func<Task<string>>? DefaultApps { get; set; }

    public Dash(IBot client, Config config, string key, string basePath, Platform platform, ILive? live = null, string? root = null, string? data = null,
        Func<Task<string>>? smi = null, Board? target = null, Func<double>? clock = null, Func<Task<string>>? apps = null, Func<double>? mono = null)
    {
        if (key.Length == 0) throw new RuntimeError("WEB_KEY is not set, not starting the web dashboard");
        Client = client;
        Config = config;
        Platform = platform;
        Key = WebMod.Digest(key);
        Secret = platform.Secrets.TokenBytes(32);
        Base = CleanBase(basePath);
        Board = target ?? WebMod.Board;
        Clock = clock ?? platform.Clock.Time;
        Started = Clock();
        Smi = smi ?? DefaultSmi ?? (() => NvidiaSmi(platform));
        Apps = apps ?? DefaultApps ?? (() => GpuApps(platform));
        Root = root ?? System.IO.Path.GetDirectoryName(config.PersonaPath.Length > 0 ? config.PersonaPath : System.IO.Path.Join(Config.Root, "persona.md")) ?? Config.Root;
        personaPath = root == null && config.PersonaPath.Length > 0 ? config.PersonaPath : System.IO.Path.Join(Root, Files["persona"]);
        Data = data ?? System.IO.Path.GetDirectoryName(config.DbPath.Length > 0 ? config.DbPath : System.IO.Path.Join(Config.Root, "data", "x.db")) ?? System.IO.Path.Join(Config.Root, "data");
        Gallery = new Gallery(System.IO.Path.Join(Data, "gallery"), clock: Clock, secrets: platform.Secrets);
        favs = FavSetup();
        Backups = System.IO.Path.Join(Data, "persona-backups");
        RateLimits = new Limiter(mono ?? platform.Clock.Monotonic);
        Vram = new Cached(async () => await ReadVram(), 2, platform.Clock.Monotonic);
        Health = new Cached(async () => await ReadHealth(), 5, platform.Clock.Monotonic);
        GpuInfo = new Cached(async () => await ReadGpu(), 3, platform.Clock.Monotonic);
        TrainingInfo = new Cached(async () => await ReadTraining(), 5, platform.Clock.Monotonic);
        TrainingSetup();
        Live = live ?? client.Live;
        var tools = Tools;
        if (tools != null)
        {
            WebMod.WatchTools(tools, target, platform.Clock.Monotonic);
            tools.OnImage = KeepImage;
        }
        var tts = Tts;
        if (tts != null) tts.Tuning = TuneJson;
        if (Voice is VoiceManager vm) { vm.Tune = new VoiceOverride(TuneJson, platform.Clock.Monotonic); vm.SelfVoice = SelfVoiceOn; }
    }

    partial void TrainingSetup();

    public IBot Client { get; }
    public Config Config { get; }
    public Platform Platform { get; }
    public byte[] Key { get; }
    public byte[] Secret { get; }
    public string Base { get; }
    public Board Board { get; }
    public Func<double> Clock { get; }
    public double Started { get; }
    public double? Restart { get; set; }
    public (string Token, double Until)? Confirm { get; set; }
    public Func<Task<string>> Smi { get; set; }
    public Func<Task<string>> Apps { get; set; }
    public ILive? Live { get; }
    readonly string personaPath;

    string PathOf(string name)
    {
        if (name == "persona") return personaPath;
        var beside = System.IO.Path.Join(Root, Files[name]);
        return !File.Exists(beside) && System.IO.Path.Join(Config.Root, Files[name]) is var home && Root != Config.Root && File.Exists(home) ? home : beside;
    }

    public string Root { get; }
    public string Data { get; }
    public Gallery Gallery { get; }
    public string Backups { get; }
    public Limiter RateLimits { get; }
    public Cached Vram { get; }
    public Cached Health { get; }
    public Cached GpuInfo { get; }
    public Cached TrainingInfo { get; }
    public Dictionary<string, Row> ServiceMs { get; } = new();
    public Task? Sampler { get; set; }
    public Face? Face { get; set; }
    public Activity? Activity { get; set; }
    CancellationTokenSource? sampling;

    public Memory Memory => Client.Memory;
    public IToolbox? Tools => Client.Tools;
    public Tools? ToolsImpl => Client.Tools as Tools;
    public IVoice? Voice => Client.Voice;
    public ITtsClient? Tts => Voice?.Tts;
    public IMessageHandler? Core => Client.Core;
    public Profile? Profile => ToolsImpl?.Profile as Profile;
    public IGpu? Gpu => Client.Gpu;

    public IModelService? Llm() => Gpu?.Clients is { } c && c.TryGetValue("llm", out var llm) ? llm : null;

    public static string CleanBase(string? b) => WebMod.CleanBase(b);

    public Router App()
    {
        var app = new Router();
        app.Middlewares.Add(Guard);
        app.OnPrepare.Add(Headers);
        app.OnStartup.Add(Startup);
        app.OnCleanup.Add(Cleanup);
        var gets = new List<(string Path, WebHandler Handler, string Name)>
        {
            ("/", Page, "page"),
            ("/health", Healthz, "healthz"),
            ("/api/session", NewSession, "new_session"),
            ("/api/sim", SimGet, "sim_get"),
            ("/api/status", Status, "status"),
            ("/api/strip", Strip, "strip"),
            ("/api/overview", Overview, "overview"),
            ("/api/chat", Chat, "chat"),
            ("/api/members", Members, "members"),
            ("/api/voice", VoiceTab, "voice_tab"),
            ("/api/profile", ProfileTab, "profile_tab"),
            ("/api/images", ImagesTab, "images_tab"),
            ("/api/gallery/{name}", GalleryFile, "gallery_file"),
            ("/api/gallery/thumb/{name}", GalleryThumb, "gallery_thumb"),
            ("/api/favs", FavsTab, "favs_tab"),
            ("/api/filter", FilterTab, "filter_tab"),
            ("/api/favs/file/{id}", FavFile, "fav_file"),
            ("/api/favs/thumb/{id}", FavThumb, "fav_thumb"),
            ("/api/memory", MemoryTab, "memory_tab"),
            ("/api/training/count", TrainingCount, "training_count"),
            ("/api/persona", PersonaTab, "persona_tab"),
            ("/api/tools", ToolsTab, "tools_tab"),
            ("/api/logs", LogsTab, "logs_tab"),
            ("/api/logs.txt", LogsText, "logs_text"),
            ("/api/gpu", GpuTab, "gpu_tab"),
            ("/api/server", ServerTab, "server_tab"),
            ("/api/talk", TalkTab, "talk_tab"),
            ("/api/refs", RefsTab, "refs_tab"),
            ("/api/refs/file/{name}", RefFile, "ref_file"),
            ("/api/backfill", BackfillGet, "backfill_get"),
            ("/api/training", TrainingTab, "training_tab"),
            ("/api/training/check", TrainingCheck, "training_check"),
            ("/api/training/log", TrainingLog, "training_log"),
            ("/api/train/activity", TrainActivity, "train_activity"),
            ("/api/steam", SteamTab, "steam_tab"),
            ("/api/steam/screen", SteamScreen, "steam_screen"),
            ("/api/launchers", LaunchersTab, "launchers_tab"),
            ("/api/rpc", RpcView, "rpc_view"),
            ("/api/bridge", BridgeView, "bridge_view"),
            ("/api/mc", McTab, "mc_tab"),
            ("/api/control", ControlTab, "control_tab"),
            ("/api/control/frame", ControlFrame, "control_frame"),
            ("/screen", ScreenPage, "screen_page"),
        };
        var posts = new List<(string Path, WebHandler Handler, string Name)>
        {
            ("/api/steam/do", SteamDo, "steam_do"),
            ("/api/launchers/do", LaunchersDo, "launchers_do"),
            ("/api/rpc", RpcSet, "rpc_set"),
            ("/api/bridge/do", BridgeDo, "bridge_do"),
            ("/api/launchers/policy", LaunchersPolicy, "launchers_policy"),
            ("/api/launchers/request", LaunchersRequest, "launchers_request"),
            ("/api/steam/policy", SteamPolicySet, "steam_policy"),
            ("/api/steam/login", SteamLogin, "steam_login"),
            ("/api/steam/type", SteamType, "steam_type"),
            ("/api/steam/endlogin", SteamEndLogin, "steam_endlogin"),
            ("/api/mc/server", McServerSet, "mc_server"),
            ("/api/mc/server/del", McServerDel, "mc_server_del"),
            ("/api/mc/pack", McPackSet, "mc_pack"),
            ("/api/mc/pack/del", McPackDel, "mc_pack_del"),
            ("/api/mc/link", McLinkSet, "mc_link"),
            ("/api/mc/install", McInstall, "mc_install"),
            ("/api/mc/join", McJoin, "mc_join"),
            ("/api/mc/upload/begin", McUploadBegin, "mc_upload_begin"),
            ("/api/mc/upload/chunk", McUploadChunk, "mc_upload_chunk"),
            ("/api/mc/upload/finish", McUploadFinish, "mc_upload_finish"),
            ("/api/control/start", ControlStart, "control_start"),
            ("/api/control/extend", ControlExtend, "control_extend"),
            ("/api/control/end", ControlEnd, "control_end"),
            ("/api/control/kill", ControlKill, "control_kill"),
            ("/api/control/selkies", ControlSelkies, "control_selkies"),
            ("/api/control/input", ControlInput, "control_input"),
            ("/api/control/text", ControlText, "control_text"),
            ("/api/screen", Screen, "screen"),
            ("/api/pings", Pings, "pings"),
            ("/api/switch", Switch, "switch"),
            ("/api/unload", Unload, "unload"),
            ("/api/notes/clear", ClearNotes, "clear_notes"),
            ("/api/sim", SimPost, "sim_post"),
            ("/api/say", Send, "send"),
            ("/api/send", Send, "send"),
            ("/api/restart", AskRestart, "ask_restart"),
            ("/api/steer", Steer, "steer"),
            ("/api/typing", Typing, "typing"),
            ("/api/react", React, "react"),
            ("/api/voice/join", VoiceJoin, "voice_join"),
            ("/api/voice/leave", VoiceLeave, "voice_leave"),
            ("/api/voice/speak", VoiceSpeak, "voice_speak"),
            ("/api/voice/preview", VoicePreview, "voice_preview"),
            ("/api/voice/tune", VoiceTune, "voice_tune"),
            ("/api/voice/reset", VoiceReset, "voice_reset"),
            ("/api/voice/tags", VoiceTags, "voice_tags"),
            ("/api/profile/status", ProfileStatus, "profile_status"),
            ("/api/profile/bio", ProfileBio, "profile_bio"),
            ("/api/profile/pronouns", ProfilePronouns, "profile_pronouns"),
            ("/api/profile/username", ProfileUsername, "profile_username"),
            ("/api/profile/picture", ProfilePicture, "profile_picture"),
            ("/api/images/make", ImageMake, "image_make"),
            ("/api/images/post", ImagePost, "image_post"),
            ("/api/images/use", ImageUse, "image_use"),
            ("/api/facts/add", FactAdd, "fact_add"),
            ("/api/facts/edit", FactEdit, "fact_edit"),
            ("/api/facts/delete", FactDelete, "fact_delete"),
            ("/api/facts/wipe", FactWipe, "fact_wipe"),
            ("/api/memory/summary/edit", SummaryEdit, "summary_edit"),
            ("/api/memory/summary/clear", SummaryClear, "summary_clear"),
            ("/api/memory/reflect", ReflectNow, "reflect_now"),
            ("/api/persona/diff", PersonaDiff, "persona_diff"),
            ("/api/persona/save", PersonaSave, "persona_save"),
            ("/api/persona/reload", PersonaReload, "persona_reload"),
            ("/api/persona/revert", PersonaRevert, "persona_revert"),
            ("/api/check/slur", CheckSlur, "check_slur"),
            ("/api/check/echo", CheckEcho, "check_echo"),
            ("/api/server/ping", ServerPing, "server_ping"),
            ("/api/server/setup", ServerSetup, "server_setup"),
            ("/api/server/undo", ServerUndo, "server_undo"),
            ("/api/talk/set", TalkSet, "talk_set"),
            ("/api/talk/unquiet", TalkUnquiet, "talk_unquiet"),
            ("/api/refs/upload", RefUpload, "ref_upload"),
            ("/api/refs/delete", RefDelete, "ref_delete"),
            ("/api/refs/settings", RefSettings, "ref_settings"),
            ("/api/refs/test", RefTest, "ref_test"),
            ("/api/backfill", BackfillPost, "backfill_post"),
            ("/api/training/start", TrainingStart, "training_start"),
            ("/api/training/cancel", TrainingCancel, "training_cancel"),
            ("/api/training/rollback", TrainingRollback, "training_rollback"),
            ("/api/training/toolcheck", ToolQuick, "training_toolcheck"),
            ("/api/training/smoke", SmokeStart, "training_smoke"),
            ("/api/training/unrate", TrainingUnrate, "training_unrate"),
            ("/api/train/settings", TrainSettingsSet, "train_settings"),
            ("/api/filter/set", FilterSet, "filter_set"),
            ("/api/favs/add", FavAdd, "fav_add"),
            ("/api/favs/remove", FavRemove, "fav_remove"),
            ("/api/favs/note", FavNote, "fav_note"),
        };
        var prefixes = new List<string> { "" };
        if (Base.Length > 0) prefixes.Add(Base);
        foreach (var prefix in prefixes)
        {
            foreach (var (path, handler, name) in gets) app.Get(prefix + path, handler, this, name);
            foreach (var (path, handler, name) in posts) app.Post(prefix + path, handler, this, name);
        }
        if (Base.Length > 0) app.Get(Base, ToBase, this, "to_base");
        return app;
    }

    public async Task Startup()
    {
        sampling = new CancellationTokenSource();
        var token = sampling.Token;
        Sampler = Aio.Spawn(() => SampleLoop(token));
        if (SchedEvery > 0) Scheduler = Aio.Spawn(() => SchedLoop(token));
        if (ScreenStream.Instance is { } screen && !RemoteControl.IsActive) await screen.Stop();
    }

    public Task Cleanup()
    {
        sampling?.Cancel();
        return Task.CompletedTask;
    }

    public async Task SampleLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (RemoteControl.Instance is { } rc) await rc.Tick();
                await Sample();
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                Board.Log("web: vram sample failed: " + WebMod.Repr(err));
            }
            try
            {
                await Platform.Clock.Sleep(5, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    static object Total(IEnumerable<object> vals)
    {
        var list = vals.ToList();
        return list.Any(v => v is double) ? list.Sum(v => Py.Float(v)) : list.Sum(v => Py.Int(v));
    }

    static object? Biggest(IEnumerable<object> vals)
    {
        object? best = null;
        foreach (var v in vals)
            if (best == null || Py.Float(v) > Py.Float(best)) best = v;
        return best;
    }

    static object Or0(object? v) => Py.Truthy(v) ? v! : 0L;

    public async Task Sample()
    {
        var found = (Row)(await Vram.Get())!;
        var cards = found.Get("cards") as List<Row> ?? [];
        var used = Total(cards.Select(c => Or0(c.Get("used_mb"))));
        var total = Total(cards.Select(c => Or0(c.Get("total_mb"))));
        var util = Biggest(cards.Select(c => Or0(c.Get("util"))));
        Board.Vram.Add(new Row { ["ts"] = Clock(), ["used_mb"] = cards.Count > 0 ? used : null, ["total_mb"] = cards.Count > 0 ? total : null, ["util"] = util });
    }

    public string RouteOf(Req req)
    {
        var path = req.Path;
        if (Base.Length > 0 && path.StartsWith(Base + "/", StringComparison.Ordinal)) path = path[Base.Length..];
        return path;
    }

    static string Hmac32(byte[] secret, string nonce) => Py.Head(Convert.ToHexStringLower(HMACSHA256.HashData(secret, Py.Utf8(nonce))), 32);

    public string Mint()
    {
        var nonce = Platform.Secrets.TokenUrlSafe(18);
        return Py.F("%s.%s", nonce, Hmac32(Secret, nonce));
    }

    static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Py.Utf8(a), Py.Utf8(b));

    public bool CsrfOk(Req req)
    {
        var sent = req.Header("X-Cinder-Csrf");
        var held = req.Cookies.TryGetValue(Cookie, out var c) ? c : "";
        if (sent.Length == 0 || held.Length == 0 || !Same(sent, held)) return false;
        var (nonce, _, sign) = Py.Partition(sent, ".");
        return nonce.Length > 0 && Same(sign, Hmac32(Secret, nonce));
    }

    public void SetCookie(Req req, Reply reply, string token)
    {
        var secure = req.Secure || req.Header("X-Forwarded-Proto") == "https";
        reply.With("Set-Cookie", Py.F("%s=%s; HttpOnly; Path=%s; SameSite=Strict", Cookie, token, Base + "/") + (secure ? "; Secure" : ""));
    }

    public Func<Req, bool>? Quiet { get; set; }

    public void Audit(Req req, bool ok)
    {
        if (Quiet?.Invoke(req) == true) return;
        if (ok && RouteOf(req) is "/api/control/input" or "/api/control/text" or "/api/mc/upload/chunk") return;
        try
        {
            Memory.Audit(Py.Head(RouteOf(req), 80), ok, ts: Clock());
        }
        catch (Exception err)
        {
            Board.Log("web: audit failed: " + WebMod.Repr(err));
        }
    }

    public bool KeyOk(string sent) => Same2(WebMod.Digest(sent), Key);

    public async Task<Reply> Guard(Req req, WebHandler handler)
    {
        if (!Same2(WebMod.Digest(req.Header("X-Cinder-Key")), Key)) return Reply.Json(new Row { ["error"] = "unauthorized" }, 401);
        if (req.Method == "GET")
        {
            try
            {
                return await handler(req);
            }
            catch (Fail err)
            {
                return Answer(new Row { ["error"] = err.PyStr }, err.Status);
            }
        }
        string? refused = null;
        if (req.Header("Sec-Fetch-Site", "same-origin") is not ("same-origin" or "none")) refused = "cross site";
        else if (!req.Headers.TryGetValue("X-Cinder-Ask", out var ask) || ask != "1" || req.ContentType != "application/json") refused = "bad request shape";
        else if (!CsrfOk(req)) refused = "csrf token missing or wrong, reload the page";
        if (refused != null)
        {
            Audit(req, false);
            return Reply.Json(new Row { ["error"] = refused }, 403);
        }
        var status = 500;
        try
        {
            var reply = await handler(req);
            status = reply.Status;
            return reply;
        }
        catch (Fail err)
        {
            status = err.Status;
            return Answer(new Row { ["error"] = err.PyStr }, err.Status);
        }
        catch (HttpError err)
        {
            status = err.Status;
            throw;
        }
        catch (HttpRedirect)
        {
            status = 302;
            throw;
        }
        catch (Exception err)
        {
            Board.Log(Py.F("web: %s failed: ", RouteOf(req)) + WebMod.Repr(err));
            var text = err is PyError p ? (p.PyStr.Length > 0 ? p.PyStr : p.PyName) : (err.Message.Length > 0 ? err.Message : err.GetType().Name);
            return Answer(new Row { ["error"] = Py.Head(Board.Redact.Invoke(text), 200) }, 500);
        }
        finally
        {
            Audit(req, status < 400);
        }
    }

    static bool Same2(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);

    public Task Headers(Req req, Reply reply)
    {
        var nonce = req.Items.GetValueOrDefault("nonce") as string;
        var script = !string.IsNullOrEmpty(nonce) ? Py.F("'nonce-%s'", nonce) : "'none'";
        reply.Set("Content-Security-Policy", Py.F(
            "default-src 'self'; script-src %s; style-src %s; img-src 'self' data: blob: https://cdn.discordapp.com; " +
            "media-src 'self' blob:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'", script, script));
        reply.Set("X-Frame-Options", "DENY");
        reply.Set("X-Content-Type-Options", "nosniff");
        reply.Set("Referrer-Policy", "no-referrer");
        reply.Set("Cache-Control", "no-store");
        reply.Set("Cross-Origin-Opener-Policy", "same-origin");
        reply.Set("Cross-Origin-Resource-Policy", "same-origin");
        return Task.CompletedTask;
    }

    public Task<Reply> ToBase(Req req) => throw new HttpRedirect(Base + "/");

    public Task<Reply> Page(Req req)
    {
        var nonce = Platform.Secrets.TokenUrlSafe(18);
        req.Items["nonce"] = nonce;
        var token = Mint();
        var body = WebUi.Render(nonce, WebUi.Escape(Base), token);
        var reply = Reply.Text(body, 200, "text/html; charset=utf-8");
        SetCookie(req, reply, token);
        return Task.FromResult(reply);
    }

    public Task<Reply> NewSession(Req req)
    {
        var token = Mint();
        var reply = Answer(new Row { ["csrf"] = token });
        SetCookie(req, reply, token);
        return Task.FromResult(reply);
    }

    public Reply Answer(object? data, int status = 200) => Reply.Json(WebJson.Tidy(data), status);

    public JsonObject Body(Req req)
    {
        var limit = Limits.TryGetValue(RouteOf(req), out var l) ? l : Small;
        if (req.Body.Length > limit) throw new Fail(413, "too big");
        JsonNode? data;
        try
        {
            var text = new System.Text.UTF8Encoding(false, true).GetString(req.Body.Length == 0 ? "{}"u8.ToArray() : req.Body);
            data = PyJson.Loads(text);
        }
        catch (Exception e) when (e is PyError or System.Text.DecoderFallbackException or ArgumentException)
        {
            throw new Fail(400, "bad json");
        }
        return data as JsonObject ?? throw new Fail(400, "bad json");
    }

    public static object? Get(JsonObject data, string key, object? fallback = null) =>
        data.TryGetPropertyValue(key, out var n) ? PyJson.ToPlain(n) : fallback;

    public static string Text(JsonObject data, string key, int low = 1, int high = 1900, bool strip = true)
    {
        var raw = Get(data, key) ?? "";
        if (raw is not string value) throw new Fail(400, Py.F("%s must be text", key));
        if (strip) value = Py.Strip(value);
        var len = Py.Len(value);
        if (len < low || len > high) throw new Fail(400, Py.F("%s must be %d-%d chars", key, low, high));
        return value;
    }

    public static long? Snowflake(JsonObject data, string key, bool required = true)
    {
        var raw = Get(data, key);
        if ((raw is null || raw is "") && !required) return null;
        var value = Py.Strip(Py.Str(raw));
        if (SnowflakeRe.Match(value) == null) throw new Fail(400, Py.F("%s must be a discord id", key));
        return Py.ParseInt(value);
    }

    public static bool Flag(JsonObject data, string key)
    {
        var raw = Get(data, key, false);
        if (raw is not bool b) throw new Fail(400, Py.F("%s must be true or false", key));
        return b;
    }

    public GuildView? Guild() => Config.AllowedGuildId != 0 ? Client.Guild : null;

    public string? ChannelName(object? channelId)
    {
        if (!Py.Truthy(channelId)) return null;
        long id;
        try
        {
            id = Py.Int(channelId);
        }
        catch (PyError e) when (e.PyName is "TypeError" or "ValueError")
        {
            return null;
        }
        return Client.ChannelName(id);
    }

    public List<ChannelInfo> AllChannels()
    {
        var output = new List<ChannelInfo>(Live!.TextChannels());
        output.AddRange(Live.VoiceChannels().Select(c => new ChannelInfo(c.Id, c.Name, "voice")));
        return output;
    }

    public long PickChannel(JsonObject data, params string[] kinds)
    {
        if (kinds.Length == 0) kinds = ["text", "voice"];
        var wanted = Snowflake(data, "channel")!.Value;
        var allowed = AllChannels().Where(c => kinds.Contains(c.Kind)).Select(c => c.Id).ToHashSet();
        var voiceId = WebMod.Sid(Voice?.ChannelId);
        if (voiceId != null && kinds.Contains("voice")) allowed.Add(voiceId);
        if (!allowed.Contains(Py.Str(wanted))) throw new Fail(400, "unknown channel");
        return wanted;
    }

    public long OwnerOf() => Client.OwnerId != 0 ? Client.OwnerId : Config.OwnerId;

    public RunContext Ctx(long channelId = 0, bool force = false) => new()
    {
        ChannelId = channelId,
        GuildId = Config.AllowedGuildId,
        AuthorId = OwnerOf(),
        AuthorName = "ned (dashboard)",
        Owner = true,
        Force = force,
    };

    public static async Task<string> RunCmd(Platform platform, IReadOnlyList<string> cmd, double timeout = 5)
    {
        var res = await platform.Processes.Run(cmd, timeout);
        if (res.Code != 0) throw new RuntimeError(Py.F("%s exited %s", cmd[0], res.Code));
        return Py.DecodeUtf8Replace(res.Stdout);
    }

    public static Task<string> NvidiaSmi(Platform platform) =>
        RunCmd(platform, ["nvidia-smi", "--query-gpu=name,memory.used,memory.total,utilization.gpu", "--format=csv,noheader,nounits"]);

    public static Task<string> GpuApps(Platform platform) =>
        RunCmd(platform, ["nvidia-smi", "--query-compute-apps=pid,process_name,used_memory", "--format=csv,noheader,nounits"]);

    static string ErrText(Exception err) => err is PyError p ? p.PyStr : err.Message;

    static string ErrName(Exception err) => err is PyError p ? p.PyName : err.GetType().Name;

    public async Task<Row> ReadVram()
    {
        try
        {
            return new Row { ["cards"] = WebMod.ParseSmi(await Smi()) };
        }
        catch (Exception err)
        {
            var text = Py.Head(ErrText(err), 200);
            return new Row { ["cards"] = new List<Row>(), ["error"] = text.Length > 0 ? text : ErrName(err) };
        }
    }

    public async Task<bool> Probe(IModelService client) => await Platform.Clock.WaitFor(ct => client.Health(ct), 3);

    public async Task<Row> ReadHealth()
    {
        var clients = Gpu?.Clients is { } c ? c.ToList() : [];
        async Task<bool> One(string name, IModelService svc)
        {
            var start = Platform.Clock.Monotonic();
            bool ok;
            try
            {
                ok = await Probe(svc);
            }
            catch (Exception)
            {
                ok = false;
            }
            ServiceMs[name] = new Row { ["ms"] = (long)Math.Floor((Platform.Clock.Monotonic() - start) * 1000), ["at"] = Clock(), ["ok"] = ok };
            return ok;
        }
        var found = await Task.WhenAll(clients.Select(kv => One(kv.Key, kv.Value)));
        var output = new Row();
        for (var i = 0; i < clients.Count; i++) output[clients[i].Key == "llm" ? "ollama" : clients[i].Key] = found[i];
        return output;
    }

    public Row BotInfo()
    {
        var guild = Guild();
        var ownerId = OwnerOf();
        string? owner = null;
        var namer = Client.MemberName;
        if (ownerId != 0 && namer != null)
        {
            try
            {
                owner = namer(ownerId);
            }
            catch (Exception)
            {
                owner = null;
            }
        }
        return new Row
        {
            ["ready"] = Client.IsReady,
            ["user"] = Client.UserText,
            ["uptime"] = Py.Round(Clock() - Started),
            ["latency_ms"] = WebMod.Finite(Client.Latency, 1000),
            ["guild"] = (guild?.Name is { Length: > 0 } gn ? gn : null) ?? WebMod.Sid(Config.AllowedGuildId),
            ["members"] = guild?.MemberCount,
            ["owner"] = (owner is { Length: > 0 } ? owner : null) ?? WebMod.Sid(ownerId),
            ["model"] = Config.ChatModel,
            ["restart_requested"] = Restart,
        };
    }

    public Row VoiceInfo()
    {
        var v = Voice;
        if (v == null) return new Row { ["connected"] = false, ["packets"] = new List<object?>() };
        var live = v.PacketCounts;
        var names = Py.Sorted(live.Keys.Union(Board.Packets.Keys).Distinct());
        var packets = names.Select(n =>
        {
            var b = Board.Packets.GetValueOrDefault(n);
            var now = live.TryGetValue(n, out var x) ? x : 0;
            return new Row
            {
                ["name"] = n,
                ["now"] = now,
                ["last"] = b?.Get("last") ?? 0L,
                ["total"] = Py.Int(b?.Get("total") ?? 0L) + now,
                ["at"] = b?.Get("at"),
            };
        }).ToList();
        return new Row
        {
            ["connected"] = v.Connected,
            ["channel"] = ChannelName(v.ChannelId) ?? WebMod.Sid(v.ChannelId),
            ["channel_id"] = WebMod.Sid(v.ChannelId),
            ["talking"] = v.Talking,
            ["dave"] = v.DaveInfo,
            ["packets"] = packets,
        };
    }

    public static Dictionary<long, long> Consent(Memory memory) =>
        memory.Sql.Rows("SELECT opted_in, COUNT(*) AS n FROM consent GROUP BY opted_in").ToDictionary(r => r.Long("opted_in"), r => r.Long("n"));

    public Row SwitchState(Memory memory)
    {
        var output = new Row
        {
            ["screen"] = memory.ScreenOn(),
            ["pings"] = memory.GetState("pings") != "off",
            ["web"] = memory.GetState("web_on") != "0",
            ["profile"] = memory.GetState("profile_on") != "0",
            ["desktop"] = memory.GetState("desktop_on") != "0",
            ["self_status"] = SelfStatus.On(memory),
            ["auto_share"] = memory.GetState(AutoShare.Key) != "0" && AutoShare.Default(Platform.Env.Values),
            ["join_greet"] = memory.GetState("join_greet_on") is { } greet ? greet == "1" : Platform.Env.Get("AWARE_JOIN_GREET") == "1",
        };
        foreach (var r in memory.Sql.Rows("SELECT key, value FROM gate_state WHERE key LIKE '%\\_on' ESCAPE '\\'"))
        {
            var key = r.Str("key");
            var name = Py.Slice(key, null, -3);
            if (!output.ContainsKey(name)) output[name] = !new[] { "0", "off", "false", "no", "" }.Contains(Py.Lower(Py.Str(r.Get("value"))));
        }
        return output;
    }

    public List<Row> Channels() => Live!.TextChannels().Select(c => new Row { ["id"] = c.Id, ["name"] = c.Name }).ToList();

    public List<Row> DecisionList() => Board.Decisions.Select(d =>
    {
        var copy = d.Copy();
        copy["channel_name"] = ChannelName(d.Get("channel"));
        return copy;
    }).ToList();

    public Task<Reply> Healthz(Req req) => Task.FromResult(Answer(new Row
    {
        ["ok"] = true,
        ["ready"] = Client.IsReady,
        ["uptime"] = Py.Round(Clock() - Started),
        ["restart_requested"] = Restart,
    }));

    async Task<(Row Vram, Row Health)> Both(Cached second)
    {
        var a = Vram.Get();
        var b = second.Get();
        return ((Row)(await a)!, (Row)(await b)!);
    }

    public async Task<Reply> Status(Req req)
    {
        var memory = Memory;
        var (vram0, health) = await Both(Health);
        var vram = vram0.Copy();
        vram["manager"] = Gpu?.Status();
        return Answer(new Row
        {
            ["bot"] = BotInfo(),
            ["services"] = health,
            ["gpu"] = vram,
            ["voice"] = VoiceInfo(),
            ["gate"] = GateInfo(memory),
            ["switches"] = SwitchState(memory),
            ["memory"] = MemoryInfo(memory),
            ["channels"] = Channels(),
            ["hours"] = Board.PerHour(),
            ["decisions"] = DecisionList(),
            ["heard"] = Board.Heard.ToList(),
            ["log"] = Board.Logs.ToList(),
        });
    }

    public async Task<Reply> Strip(Req req)
    {
        var (vram, health) = await Both(Health);
        return Answer(new Row
        {
            ["bot"] = Client.IsReady,
            ["ollama"] = health.Get("ollama"),
            ["whisper"] = health.Get("whisper"),
            ["tts"] = health.Get("tts"),
            ["image"] = health.Get("image"),
            ["voice"] = Voice?.Connected ?? false,
            ["gpu"] = Py.Truthy(vram.Get("cards")) && !Py.Truthy(vram.Get("error")),
            ["uptime"] = Py.Round(Clock() - Started),
            ["restart_requested"] = Restart,
        });
    }

    public async Task<Reply> Overview(Req req)
    {
        var memory = Memory;
        var (vram0, _) = await Both(Health);
        var hours = Board.PerHour();
        var services = ServiceMs.Select(kv =>
        {
            var row = kv.Value.Copy();
            row["name"] = kv.Key == "llm" ? "ollama" : kv.Key;
            return row;
        });
        var vram = vram0.Copy();
        vram["manager"] = Gpu?.Status();
        var totals = new Row();
        foreach (var r in WebMod.Results) totals[r] = hours.Sum(h => h.Long(r));
        return Answer(new Row
        {
            ["bot"] = BotInfo(),
            ["services"] = Py.Sorted(services, s => s.Str("name")),
            ["gpu"] = vram,
            ["vram"] = Board.Vram.ToList(),
            ["hours"] = hours,
            ["totals"] = totals,
            ["busiest"] = Board.Busiest().Select(b => new Row { ["name"] = ChannelName(b.Channel) ?? "unknown", ["count"] = b.Count }).ToList(),
            ["switches"] = SwitchState(memory),
            ["memory"] = MemoryInfo(memory),
            ["llm"] = (Llm() as ILlmClient)?.LastStats,
        });
    }

    public List<Row> HerMessages(int limit = 30) =>
        Memory.Sql.Rows("SELECT message_id, channel_id, text, ts FROM messages WHERE is_bot=1 ORDER BY ts DESC, id DESC LIMIT ?", limit)
            .Select(r => new Row
            {
                ["id"] = WebMod.Sid(r.Get("message_id")),
                ["channel"] = ChannelName(r.Get("channel_id")) ?? WebMod.Sid(r.Get("channel_id")),
                ["text"] = r.Get("text"),
                ["ts"] = r.Get("ts"),
            }).ToList();

    public static List<Row> ChannelRows(IEnumerable<ChannelInfo> channels) =>
        channels.Select(c =>
        {
            var row = new Row { ["id"] = c.Id, ["name"] = c.Name, ["kind"] = c.Kind };
            if (c.People != null) row["people"] = c.People.ToList();
            return row;
        }).ToList();

    public Task<Reply> Chat(Req req)
    {
        var steers = (Core?.Steers ?? new Dictionary<long, string>())
            .Select(kv => new Row { ["channel"] = WebMod.Sid(kv.Key), ["name"] = ChannelName(kv.Key), ["hint"] = kv.Value }).ToList();
        return Task.FromResult(Answer(new Row
        {
            ["channels"] = ChannelRows(AllChannels()),
            ["sent"] = HerMessages(),
            ["decisions"] = DecisionList(),
            ["steers"] = steers,
        }));
    }

    public Task<Reply> Members(Req req)
    {
        var query = Py.Head(req.Query.GetValueOrDefault("q", ""), 32);
        return Task.FromResult(Answer(new Row { ["members"] = Live!.Members(query).ToList() }));
    }

    public Task<Reply> Screen(Req req)
    {
        var data = Body(req);
        var on = Py.Truthy(Get(data, "on"));
        Memory.SetScreen(on);
        Platform.Out.Print(Py.F("web: screen sharing %s", on ? "on" : "off"));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["screen"] = on }));
    }

    public Task<Reply> Pings(Req req)
    {
        var data = Body(req);
        var on = Py.Truthy(Get(data, "on"));
        Gate().SetPings(on);
        Platform.Out.Print(Py.F("web: pings %s", on ? "on" : "off"));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["pings"] = on }));
    }

    IGateView Gate() => Client.Gate ?? throw new PyError("AttributeError", "'NoneType' object has no attribute 'set_pings'");

    public Task<Reply> Switch(Req req)
    {
        var data = Body(req);
        var name = Get(data, "name");
        var on = Flag(data, "on");
        if (name is "pings") Gate().SetPings(on);
        else if (name is "screen") Memory.SetScreen(on);
        else if (name is string s && Switches.TryGetValue(s, out var key)) Memory.SetState(key, on ? "1" : "0");
        else throw new Fail(400, "unknown switch");
        Platform.Out.Print(Py.F("web: %s %s", name, on ? "on" : "off"));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["name"] = name, ["on"] = on }));
    }

    public async Task<Reply> Unload(Req req)
    {
        Body(req);
        if (Gpu == null) throw new PyError("AttributeError", "'NoneType' object has no attribute 'release_all'");
        await Gpu.ReleaseAll();
        Platform.Out.Print("web: unloaded gpu models");
        return Answer(new Row { ["ok"] = true });
    }

    public async Task<Reply> Send(Req req)
    {
        var data = Body(req);
        var channel = PickChannel(data);
        var text = Text(data, "text");
        var replyTo = Snowflake(data, "reply_to", required: false);
        RateLimits.Hit("send", 1.0);
        try
        {
            Cinder.Core.Tools.CheckSend(Memory, channel, text, strict: true);
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        var surface = Client.Surface ?? throw new PyError("AttributeError", "'NoneType' object has no attribute 'send'");
        long sentId;
        try
        {
            sentId = await surface.Send(channel, text, replyTo);
        }
        catch (FilteredException err)
        {
            throw new Fail(400, err.PyStr);
        }
        Memory.LogMessage(channel, Client.SelfId ?? 0, "Cinder", text, messageId: sentId, isBot: true);
        Platform.Out.Print(Py.F("web: said something in %s", (object?)ChannelName(channel) ?? channel));
        return Answer(new Row { ["ok"] = true, ["id"] = WebMod.Sid(sentId) });
    }

    public Task<Reply> AskRestart(Req req)
    {
        Body(req);
        Restart = Clock();
        Platform.Out.Print("web: restart requested");
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["restart_requested"] = Restart }));
    }

    public Task<Reply> Steer(Req req)
    {
        var data = Body(req);
        var channel = PickChannel(data);
        var hint = Text(data, "hint", 0, 500);
        var now = Flag(data, "now");
        var core = Core ?? throw new Fail(503, "her brain isn't wired up");
        if (now)
        {
            if (hint.Length == 0) throw new Fail(400, "say what she should talk about");
            RateLimits.Hit("nudge", 5.0);
            _ = Aio.Spawn(() => RunNudge(core, channel, hint));
            return Task.FromResult(Answer(new Row { ["ok"] = true, ["started"] = true }));
        }
        core.Steer(channel, hint);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["pending"] = hint.Length > 0 }));
    }

    public async Task RunNudge(IMessageHandler core, long channel, string hint)
    {
        try
        {
            await core.Nudge(channel, hint);
        }
        catch (Exception err)
        {
            Platform.Out.Print("web: nudge failed: " + WebMod.Repr(err));
        }
    }

    public async Task<Reply> Typing(Req req)
    {
        var data = Body(req);
        var channel = PickChannel(data);
        RateLimits.Hit("typing", 2.0);
        await Live!.Typing(channel);
        return Answer(new Row { ["ok"] = true });
    }

    static readonly PyRegex Space = Py.Re(@"\s");

    public async Task<Reply> React(Req req)
    {
        var data = Body(req);
        var channel = PickChannel(data);
        var message = Snowflake(data, "message")!.Value;
        var emoji = Text(data, "emoji", 1, 64);
        if (Space.Search(emoji) != null) throw new Fail(400, "one emoji");
        RateLimits.Hit("react", 1.0);
        var surface = Client.Surface ?? throw new PyError("AttributeError", "'NoneType' object has no attribute 'react'");
        await surface.React(channel, message, emoji);
        return Answer(new Row { ["ok"] = true });
    }

    public Task<Row> ReadTraining()
    {
        var state = new Row { ["last_ts"] = 0L, ["active"] = new List<object?>() };
        try
        {
            var raw = File.ReadAllText(System.IO.Path.Join(Data, "adapters", "state.json"), new System.Text.UTF8Encoding(false, true));
            if (PyJson.ToPlain(PyJson.Loads(raw)) is IEnumerable<KeyValuePair<string, object?>> loaded)
                foreach (var kv in loaded) state[kv.Key] = kv.Value;
            else throw new PyError("ValueError", "dictionary update sequence element");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PyError or System.Text.DecoderFallbackException)
        {
        }
        var since = WebMod.Finite(state.Get("last_ts")) is { } f && f != 0 ? (object)f : 0L;
        var count = Py.Int(Memory.Sql.Scalar(
            "SELECT COUNT(*) FROM messages m JOIN consent c ON c.user_id = m.author_id AND c.opted_in = 1 WHERE m.is_bot = 0 AND m.ts > ?", since));
        long need = MinMessages();
        var active = Py.Truthy(state.Get("active")) ? state.Get("active") as List<object?> ?? [] : [];
        return Task.FromResult(new Row
        {
            ["last_run"] = Py.Truthy(since) ? since : null,
            ["active_model"] = active.Count > 0 ? active[^1] : Config.LocalModel,
            ["trained_models"] = (long)active.Count,
            ["new_messages"] = count,
            ["threshold"] = need,
        });
    }

    public async Task<Reply> TrainingCount(Req req)
    {
        var examples = await ExampleCount(clean: false);
        return Answer(new Row { ["examples"] = (long)examples, ["people"] = (long)Memory.OptedInIds().Count });
    }

    public Task<Reply> LogsTab(Req req) => Task.FromResult(Answer(new Row { ["lines"] = Board.Logs.ToList(), ["audit"] = Memory.AuditRows(100) }));

    public Task<Reply> LogsText(Req req)
    {
        var stamp = PyTime.Strftime("%Y%m%d-%H%M%S", Clock());
        var reply = Reply.Text(string.Join("\n", Board.Logs) + "\n", 200, "text/plain; charset=utf-8");
        reply.With("Content-Disposition", Py.F("attachment; filename=\"cinder-%s.log\"", stamp));
        return Task.FromResult(reply);
    }

    public async Task<Row> ReadGpu()
    {
        var output = new Row { ["apps"] = new List<Row>(), ["ollama"] = new List<Row>(), ["apps_error"] = null, ["ollama_error"] = null };
        try
        {
            output["apps"] = WebMod.ParseApps(await Apps());
        }
        catch (Exception err)
        {
            var t = Py.Head(ErrText(err), 200);
            output["apps_error"] = t.Length > 0 ? t : ErrName(err);
        }
        if (Llm() is IOllama llm)
        {
            try
            {
                var found = await Platform.Clock.WaitFor(ct => llm.Running(ct), 4);
                var models = found is JsonObject o && o["models"] is JsonArray arr ? arr : new JsonArray();
                var list = (List<Row>)output["ollama"]!;
                foreach (var m in models.OfType<JsonObject>())
                {
                    double Mb(string k) => (Py.Truthy(Get(m, k)) ? Py.Float(Get(m, k)) : 0) / 1048576;
                    list.Add(new Row { ["name"] = Get(m, "name"), ["vram_mb"] = WebMod.Finite(Mb("size_vram")), ["size_mb"] = WebMod.Finite(Mb("size")), ["until"] = Get(m, "expires_at") });
                }
            }
            catch (Exception err)
            {
                var t = Py.Head(Board.Redact.Invoke(ErrText(err)), 200);
                output["ollama_error"] = t.Length > 0 ? t : ErrName(err);
            }
        }
        return output;
    }

    public async Task<Reply> GpuTab(Req req)
    {
        var (vram, info) = await Both(GpuInfo);
        var output = info.Copy();
        output["cards"] = vram.Get("cards");
        output["error"] = vram.Get("error");
        output["manager"] = Gpu?.Status();
        output["model"] = Config.ChatModel;
        if (Config.Llm.Remote) output["provider"] = Config.Llm.Name;
        output["llm"] = (Llm() as ILlmClient)?.LastStats;
        return Answer(output);
    }
}

public static class PyTime
{
    public static string Strftime(string fmt, double t)
    {
        var tz = TimeZoneInfo.Local;
        var dt = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(0).AddTicks((long)Math.Floor(t) * TimeSpan.TicksPerSecond), tz);
        return fmt.Replace("%Y", dt.Year.ToString("D4")).Replace("%m", dt.Month.ToString("D2")).Replace("%d", dt.Day.ToString("D2"))
            .Replace("%H", dt.Hour.ToString("D2")).Replace("%M", dt.Minute.ToString("D2")).Replace("%S", dt.Second.ToString("D2"));
    }
}
