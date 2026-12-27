using Cinder.Core;

namespace Cinder.Web;

public static partial class WebApp
{
    public static WebMiddleware OwnerGate() => async (req, handler) =>
    {
        if (!Owners.AdminOk(req)) return Reply.Json(new Row { ["error"] = "owner only" }, 403);
        return await handler(req);
    };

    public static Router BuildApp(Dash dash, IReadOnlyDictionary<string, string>? env = null, Activity? activity = null, Site? site = null)
    {
        var app = dash.App();
        var prefixes = new List<string> { "" };
        if (dash.Base.Length > 0) prefixes.Add(dash.Base);
        dash.Face = Face.Mount(dash, app, prefixes, env: env);
        WebWatch.Mount(dash, app, prefixes);
        SceneRoutes.Mount(dash, app, prefixes);
        app.Middlewares.Insert(0, OwnerGate());
        var act = activity ?? new Activity(dash.Memory, dash.Config, dash.Platform, dash.Client, env: env);
        new ActivityAdmin(dash, act).Mount(app, prefixes);
        var face = dash.Face;
        ActivityRoutes.Mount(app, act, face.Folder, dash.Platform);
        dash.Activity = act;
        site ??= new Site(dash.Memory, dash.Config, dash.Platform, act, env: env);
        SiteRoutes.Mount(app, SiteAdmin.Mount(dash, app, prefixes, site), face.Folder);
        return app;
    }

    public static void WireAware(IBot client, Platform platform, Activity act, Stage stage, ILive? live, bool desktop = true)
    {
        Situation.Busy = () =>
        {
            var why = new List<string>();
            if (client.Gpu?.Leased == true || Steam.Playing) why.Add("playing a game");
            if (platform.Files.Exists(CinderCore.MaintenanceFile)) why.Add("being retrained");
            return why;
        };
        Situation.Share = () =>
        {
            if (!stage.HerOn) return null;
            return stage.Hidden ? "your screen share is on but hidden because a private window is open" : act.Viewers > 0 ? Py.F("your screen is live in the activity, %d watching", act.Viewers) : "your screen is live in the activity, nobody watching yet";
        };
        var desk = (client.Tools as Tools)?.DesktopGroup as Desktop;
        var auto = new AutoShare(client.Memory, platform.Clock.Monotonic, () => ScreenShare.Stage,
            async () =>
            {
                var blocked = false;
                if (desk != null)
                {
                    var wins = await desk.AllWindows();
                    blocked = wins.Where(w => !desk.IsProtected(w)).Any(desk.IsBlocked);
                }
                return new ShareProbe(Steam.Playing, blocked);
            },
            () => client.Voice is { Connected: true } voice && live != null && live.VoicePeople(voice.ChannelId ?? 0).Count > 0,
            () => SteamGuard.ControlOn, enabled: desktop && AutoShare.Default(platform.Env.Values));
        AutoShare.Current = auto;
        act.Auto = auto;
        _ = Aio.Spawn(() => auto.Run((s, ct) => platform.Clock.Sleep(s, ct)));
    }

    public static async Task<object> StartWeb(IBot client, Config config, Platform platform, EventLoop loop, ILive? live = null, Cinder.Core.Bridge.BridgeBus? bridge = null)
    {
        var dash = new Dash(client, config, config.WebKey, config.BasePath, platform, live: live) { Bridge = bridge };
        var stage = new Stage(client.Memory, Stage.X11Frame(platform, config.ScreenDisplay, config.ScreenXauth), Stage.X11Windows(platform, config.DesktopDisplay, config.DesktopXauth),
            platform.Clock.Monotonic, System.IO.Path.Join(System.IO.Path.GetDirectoryName(config.DbPath) ?? ".", "activity_block.txt"), platform.Env.Values);
        var act = new Activity(client.Memory, config, platform, client, stage);
        var app = BuildApp(dash, activity: act);
        ScreenShare.Stage = act;
        if (Eyes.Current != null) Eyes.Current.Blocked = stage.Gate;
        _ = Aio.Spawn(() => act.Sweeper());
        WireAware(client, platform, act, stage, live, config.DesktopOn);
        foreach (var hook in app.OnStartup) await hook();
        var proxy = ScreenStream.Instance is { } screen ? new ScreenProxy(dash, screen) : null;
        VideoSocket? video = null;
        if (config.DesktopOn && platform.Env.Values.GetValueOrDefault("ACTIVITY_STREAM") != "0")
        {
            var vopt = VideoOptions.From(platform.Env.Values);
            vopt.Display = config.ScreenDisplay;
            act.Video = new VideoBus(new SandboxEncoder(platform, config.ScreenDisplay, config.ScreenXauth), () => loop.Invoke(() => stage.Peek()), vopt, platform.Out.Print);
            video = new VideoSocket(act, act.Video, loop);
        }
        var server = await Kestrel.Start(app, config.WebBind is { Length: > 0 } b ? b : "127.0.0.1", config.WebPort, loop, raw: VideoSocket.Chain(video == null ? null : video.Handle, proxy == null ? null : proxy.Handle));
        platform.Out.Print(Py.F("web: dashboard on %s:%s%s/", config.WebBind, config.WebPort, dash.Base));
        return server;
    }
}

public interface IOpenUsers
{
    bool OpenUsers { get; }
}

public static class Owners
{
    public static Func<string?> OwnerEnv { get; set; } = () => Environment.GetEnvironmentVariable("WEB_OWNER_USER");

    public static string OwnerName() => Sharing.Norm(OwnerEnv() is { Length: > 0 } o ? o : "ned");

    public static bool AdminOk(Req request)
    {
        if (!request.Headers.ContainsKey("Remote-User")) return true;
        if (request.Route?.Owner is IOpenUsers { OpenUsers: true }) return true;
        var owner = OwnerName();
        return owner.Length > 0 && Sharing.Norm(request.Header("Remote-User")) == owner;
    }
}
