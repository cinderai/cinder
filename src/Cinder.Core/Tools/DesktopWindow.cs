namespace Cinder.Core;

public partial class Desktop
{
    public static readonly IReadOnlyList<string> WindowActions = ["fullscreen", "unfullscreen", "maximize", "unmaximize", "minimize", "restore", "raise", "lower", "move", "resize", "tile_left", "tile_right", "center", "always_on_top"];

    static readonly HashSet<string> Hiding = ["minimize", "lower"];
    static readonly string[] ProtectedClasses = ["xfce4-panel", "xfdesktop", "desktop_window", "panel", "plank", "xfce4-notifyd"];
    const int StateCalls = 12;
    const int MinSide = 100;

    List<long> listed = [];

    public IShareStage? Stage { get; set; }

    IShareStage? Stream => Stage ?? ScreenShare.Stage;

    public bool PaintSeen { get; private set; }

    async Task<string> Quiet(IReadOnlyList<string> args)
    {
        try
        {
            var (code, output, _) = await Runner.Run(args, 5);
            return code == 0 ? output : "";
        }
        catch (DesktopError)
        {
            return "";
        }
    }

    public async Task<List<WinInfo>> AllWindows()
    {
        var rows = WindowLayout.ParseList(await Wm("-lGx"));
        var stacking = WindowLayout.ParseStacking(await Quiet(["xprop", "-root", "_NET_CLIENT_LIST_STACKING"]));
        return WindowLayout.TopFirst(rows, stacking);
    }

    public async Task<WinState> StateOf(long id) => WindowLayout.ParseState(await Quiet(["xprop", "-id", "0x" + id.ToString("x"), "_NET_WM_STATE"]));

    public async Task<long> ActiveId()
    {
        var text = await Quiet(["xdotool", "getactivewindow"]);
        return WindowLayout.ParseId(Py.Strip(text));
    }

    public bool IsProtected(WinInfo w) =>
        w.Sticky || ProtectedClasses.Any(c => w.Class.Contains(c, StringComparison.OrdinalIgnoreCase)) || Py.Lower(w.Title) is "desktop" or "xfce desktop";

    public bool TargetBlocked(string text, bool owner = false) =>
        Stream?.StreamBlocked(text) == true || (!owner && Cinder.Core.Tools.Spicy.Search(text) != null) || Cinder.Core.Tools.HasSlur(text);

    public async Task<bool> WaitForWindow(string part, int seconds)
    {
        var want = Py.Lower(part);
        for (var waited = 0; ; waited += 2)
        {
            try
            {
                if ((await WindowList()).Any(w => Py.Lower(w.Str("title")).Contains(want))) return true;
            }
            catch (DesktopError)
            {
            }
            if (waited >= seconds) return false;
            await sleep(2);
        }
    }

    public bool IsBlocked(WinInfo w) => Stream?.StreamBlocked(w.Line) == true;

    public async Task<(List<WinView> Views, int Width, int Height)> Layout()
    {
        var (width, height) = await ScreenSize();
        var windows = (await AllWindows()).Where(w => !IsProtected(w)).ToList();
        var states = new Dictionary<long, WinState>();
        foreach (var w in windows.Take(StateCalls)) states[w.Id] = await StateOf(w.Id);
        var focused = await ActiveId();
        var views = WindowLayout.Build(windows, states, focused, IsBlocked, (int)width, (int)height);
        listed = windows.Select(w => w.Id).ToList();
        PaintSeen = windows.Any(IsPinta);
        return (views, (int)width, (int)height);
    }

    public async Task<string> LayoutNote()
    {
        if (!WebTools.SwitchOn(Memory, "desktop_on") || SteamGuard.ControlOn) return "";
        try
        {
            var (views, width, height) = await Layout();
            return WindowLayout.Note(views, width, height, Stream?.StreamMode ?? "off");
        }
        catch (Exception err) when (err is PyError or IOException)
        {
            return "";
        }
    }

    public async Task<string?> Windows(RunContext ctx)
    {
        var refused = Gate(ctx, "desktop_windows", "");
        if (!string.IsNullOrEmpty(refused)) return refused;
        var (views, _, _) = await Layout();
        if (views.Count == 0) return "no windows open";
        var rows = Enumerable.Range(0, views.Count).Select(i => WindowLayout.Line(views, i, true, 80)).ToList();
        var foot = WindowLayout.Stream(views, Stream?.StreamMode ?? "off");
        return Untrusted + "top to bottom, the number works in desktop_window:\n" + string.Join("\n", rows) + (foot.Length > 0 ? "\n" + foot : "");
    }

    async Task<WinInfo> PickWindow(object? window)
    {
        var all = await AllWindows();
        var text = window == null ? "" : Py.Strip(Py.Str(window));
        if (text.Length == 0)
        {
            var active = await ActiveId();
            return all.FirstOrDefault(w => w.Id == active) ?? throw new ValueError("no window is focused, say which one");
        }
        if (text.All(char.IsAsciiDigit) && long.TryParse(text, out var n))
        {
            var ids = listed.Count > 0 ? listed : all.Where(w => !IsProtected(w)).Select(w => w.Id).ToList();
            if (n < 1 || n > ids.Count) throw new ValueError(Py.F("no window number %d, call desktop_windows to see the list", n));
            return all.FirstOrDefault(w => w.Id == ids[(int)n - 1]) ?? throw new ValueError("that window is gone, call desktop_windows again");
        }
        var want = Py.Lower(text);
        var hit = all.FirstOrDefault(w => Py.Lower(w.Title).Contains(want)) ?? all.FirstOrDefault(w => Py.Lower(w.App).Contains(want));
        if (hit != null) return hit;
        var names = string.Join(" | ", all.Where(w => !IsProtected(w)).Select(w => Short(w.Title, 40)));
        throw new ValueError(Py.F("no window matching %r. %s\nopen: %s", Short(text, 60), Py.RStrip(Untrusted, "\n"), names.Length > 0 ? names : "none"));
    }

    async Task<Box> WorkArea()
    {
        var (width, height) = await ScreenSize();
        return WindowLayout.ParseWorkArea(await Quiet(["xprop", "-root", "_NET_WORKAREA"])) ?? new Box(0, 0, (int)width, (int)height);
    }

    static int Side(object? value, string name)
    {
        try
        {
            return (int)Math.Clamp(Py.Int(value), -20000, 20000);
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            throw new ValueError(Py.F("%s has to be a number", name));
        }
    }

    public async Task<string?> WindowTool(RunContext ctx, object? action, object? window = null, object? x = null, object? y = null, object? width = null, object? height = null, object? on = null)
    {
        var act = Py.Lower(Py.Strip(Py.Str(action ?? ""))).Replace(' ', '_').Replace('-', '_');
        if (!WindowActions.Contains(act)) throw new ValueError(Py.F("action is one of %s", string.Join(", ", WindowActions)));
        int px = 0, py = 0, pw = 0, ph = 0;
        if (act == "move")
        {
            if (x == null || y == null) throw new ValueError("move needs x and y");
            (px, py) = (Side(x, "x"), Side(y, "y"));
        }
        if (act == "resize")
        {
            if (width == null || height == null) throw new ValueError("resize needs width and height");
            (pw, ph) = (Side(width, "width"), Side(height, "height"));
        }
        var refused = Gate(ctx, "desktop_window", act + (window != null ? " " + Short(window, 40) : ""));
        if (!string.IsNullOrEmpty(refused)) return refused;
        var w = await PickWindow(window);
        var name = Short(w.Title.Length > 0 ? w.Title : w.App, 40);
        if (IsProtected(w)) return Refuse(ctx, "desktop_window", act, Py.F("%s is part of the desktop, I'm leaving it alone", name));
        if (IsBlocked(w) && !Hiding.Contains(act)) return Refuse(ctx, "desktop_window", act, Py.F("%s is hidden from my stream, I can only minimize or lower it", name));
        var id = w.IdText;
        var (sw, sh) = await ScreenSize();
        switch (act)
        {
            case "fullscreen":
                await Wm("-i", "-r", id, "-b", "add,fullscreen");
                return Py.F("made %s fullscreen", name);
            case "unfullscreen":
                await Wm("-i", "-r", id, "-b", "remove,fullscreen");
                return Py.F("took %s out of fullscreen", name);
            case "maximize":
                await Wm("-i", "-r", id, "-b", "add,maximized_vert,maximized_horz");
                return Py.F("maximized %s", name);
            case "unmaximize":
                await Wm("-i", "-r", id, "-b", "remove,maximized_vert,maximized_horz");
                return Py.F("unmaximized %s", name);
            case "minimize":
                await Xdo(["windowminimize", id]);
                return Py.F("minimized %s", name);
            case "restore":
                await Wm("-i", "-a", id);
                return Py.F("restored %s", name);
            case "raise":
                if ((await StateOf(w.Id)).Hidden) await Wm("-i", "-a", id);
                else await Xdo(["windowraise", id]);
                return Py.F("raised %s to the top", name);
            case "lower":
                await Xdo(["windowlower", id]);
                return Py.F("pushed %s to the bottom", name);
            case "always_on_top":
                var up = on == null || Py.Truthy(on);
                await Wm("-i", "-r", id, "-b", (up ? "add" : "remove") + ",above");
                return up ? Py.F("%s stays on top now", name) : Py.F("%s no longer stays on top", name);
        }
        await Unpin(w);
        var area = await WorkArea();
        switch (act)
        {
            case "move":
                if (px + 40 > sw || py + 40 > sh || px + w.Box.W < 40 || py + w.Box.H < 40) throw new ValueError(Py.F("that's off the screen, it is %dx%d", sw, sh));
                await Xdo(["windowmove", id, Py.Str(px), Py.Str(py)]);
                return Py.F("moved %s to %d,%d", name, px, py);
            case "resize":
                if (pw < MinSide || ph < MinSide || pw > sw || ph > sh) throw new ValueError(Py.F("size has to be between %d and the screen size %dx%d", MinSide, sw, sh));
                await Xdo(["windowsize", id, Py.Str(pw), Py.Str(ph)]);
                return Py.F("resized %s to %dx%d", name, pw, ph);
            case "tile_left":
                await Fit(id, area.X, area.Y, area.W / 2, area.H);
                return Py.F("put %s on the left half", name);
            case "tile_right":
                await Fit(id, area.X + area.W / 2, area.Y, area.W - area.W / 2, area.H);
                return Py.F("put %s on the right half", name);
            default:
                await Fit(id, area.X + (area.W - w.Box.W) / 2, area.Y + (area.H - w.Box.H) / 2, w.Box.W, w.Box.H);
                return Py.F("centered %s", name);
        }
    }

    async Task Unpin(WinInfo w)
    {
        var state = await StateOf(w.Id);
        if (state.Fullscreen) await Wm("-i", "-r", w.IdText, "-b", "remove,fullscreen");
        if (state.Maximized) await Wm("-i", "-r", w.IdText, "-b", "remove,maximized_vert,maximized_horz");
    }

    Task Fit(string id, int x, int y, int w, int h) => Wm("-i", "-r", id, "-e", Py.F("0,%d,%d,%d,%d", x, y, w, h));

    public static bool IsPinta(WinInfo w) => w.Class.Contains("pinta", StringComparison.OrdinalIgnoreCase) || w.Title.EndsWith("- Pinta", StringComparison.Ordinal);
}
