using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record ControlStep(IReadOnlyList<string> Argv, string? Stdin = null, string Kind = "move");

public static class ControlMap
{
    public const int MaxEvents = 80;
    public const int MaxText = 2000;
    public const int MaxScroll = 10;
    public static readonly IReadOnlyDictionary<string, string> Named = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Enter"] = "Return", ["Return"] = "Return", ["Tab"] = "Tab", ["Escape"] = "Escape", ["Backspace"] = "BackSpace", ["BackSpace"] = "BackSpace",
        ["Delete"] = "Delete", ["Home"] = "Home", ["End"] = "End", ["PageUp"] = "Page_Up", ["PageDown"] = "Page_Down", ["Insert"] = "Insert",
        ["ArrowUp"] = "Up", ["ArrowDown"] = "Down", ["ArrowLeft"] = "Left", ["ArrowRight"] = "Right", [" "] = "space", ["Space"] = "space",
        ["F1"] = "F1", ["F2"] = "F2", ["F3"] = "F3", ["F4"] = "F4", ["F5"] = "F5", ["F6"] = "F6", ["F7"] = "F7", ["F8"] = "F8", ["F9"] = "F9", ["F10"] = "F10", ["F11"] = "F11", ["F12"] = "F12",
    };
    static readonly Regex Plain = new(@"^[a-zA-Z0-9]$", RegexOptions.Compiled);
    static readonly Regex FKey = new(@"^F\d{1,2}$", RegexOptions.Compiled);

    public static long Scale(double fraction, long size)
    {
        if (double.IsNaN(fraction) || double.IsInfinity(fraction)) fraction = 0;
        var p = (long)Math.Round(Math.Clamp(fraction, 0, 1) * (size - 1), MidpointRounding.AwayFromZero);
        return Math.Clamp(p, 0, Math.Max(0, size - 1));
    }

    public static (double X, double Y) Fraction(double px, double py, double boxW, double boxH) =>
        (boxW <= 0 ? 0 : Math.Clamp(px / boxW, 0, 1), boxH <= 0 ? 0 : Math.Clamp(py / boxH, 0, 1));

    static double Num(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<long>(out var l)) return l;
        }
        return 0;
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static string? Mods(JsonNode? node)
    {
        var set = new List<string>();
        if (node is JsonArray arr)
            foreach (var m in arr)
            {
                var name = Str(m).ToLowerInvariant();
                if (name is "ctrl" or "control") name = "ctrl";
                else if (name is not ("alt" or "shift")) throw new ValueError("only ctrl, alt and shift are allowed as modifiers");
                if (!set.Contains(name)) set.Add(name);
            }
        return set.Count == 0 ? null : string.Join("+", new[] { "ctrl", "alt", "shift" }.Where(set.Contains));
    }

    public static string Chord(string key, string? mods)
    {
        string sym;
        if (Named.TryGetValue(key, out var named)) sym = named;
        else if (Plain.IsMatch(key) && mods != null && (mods.Contains("ctrl") || mods.Contains("alt"))) sym = key.ToLowerInvariant();
        else throw new ValueError("that key isn't allowed");
        if (mods != null && mods.Contains("ctrl") && mods.Contains("alt") && (sym is "BackSpace" or "Delete" || FKey.IsMatch(sym))) throw new ValueError("that key combination is blocked");
        return mods == null ? sym : mods + "+" + sym;
    }

    public static string CheckText(string text)
    {
        if (text.Length == 0) throw new ValueError("nothing to type");
        if (text.Length > MaxText) throw new ValueError("too long");
        foreach (var c in text)
            if (char.IsControl(c) && c != '\n' && c != '\t') throw new ValueError("odd characters");
        return text;
    }

    public static ControlStep Type(string text) => new(["xdotool", "type", "--delay", "25", "--clearmodifiers", "--file", "-"], CheckText(text), "type");

    public static List<ControlStep> Plan(JsonArray events, long width, long height)
    {
        if (events.Count > MaxEvents) throw new ValueError("too many events at once");
        var steps = new List<ControlStep>();
        foreach (var node in events)
        {
            if (node is not JsonObject e) throw new ValueError("bad event");
            var kind = Str(e["t"]);
            switch (kind)
            {
                case "move":
                {
                    var (x, y) = Point(e, width, height);
                    var step = new ControlStep(["xdotool", "mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)]);
                    if (steps.Count > 0 && steps[^1].Kind == "move") steps[^1] = step;
                    else steps.Add(step);
                    break;
                }
                case "down" or "up":
                {
                    var (x, y) = Point(e, width, height);
                    steps.Add(new(["xdotool", "mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture), kind == "down" ? "mousedown" : "mouseup", Button(e).ToString(CultureInfo.InvariantCulture)], null, "button"));
                    break;
                }
                case "click":
                {
                    var (x, y) = Point(e, width, height);
                    var n = Num(e["n"]) >= 2 ? 2 : 1;
                    steps.Add(new(["xdotool", "mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture), "click", "--repeat", n.ToString(CultureInfo.InvariantCulture), Button(e).ToString(CultureInfo.InvariantCulture)], null, "button"));
                    break;
                }
                case "scroll":
                {
                    var (x, y) = Point(e, width, height);
                    var dy = (int)Math.Clamp(Math.Round(Num(e["dy"])), -MaxScroll, MaxScroll);
                    var dx = (int)Math.Clamp(Math.Round(Num(e["dx"])), -MaxScroll, MaxScroll);
                    if (dy != 0) steps.Add(new(["xdotool", "mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture), "click", "--repeat", Math.Abs(dy).ToString(CultureInfo.InvariantCulture), dy < 0 ? "4" : "5"], null, "scroll"));
                    if (dx != 0) steps.Add(new(["xdotool", "mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture), "click", "--repeat", Math.Abs(dx).ToString(CultureInfo.InvariantCulture), dx < 0 ? "6" : "7"], null, "scroll"));
                    break;
                }
                case "key":
                    steps.Add(new(["xdotool", "key", "--clearmodifiers", "--", Chord(Str(e["k"]), Mods(e["mods"]))], null, "key"));
                    break;
                case "char":
                {
                    var c = Str(e["c"]);
                    var mods = Mods(e["mods"]);
                    if (mods != null && (mods.Contains("ctrl") || mods.Contains("alt")))
                    {
                        steps.Add(new(["xdotool", "key", "--clearmodifiers", "--", Chord(c, mods)], null, "key"));
                        break;
                    }
                    if (c.Length == 0 || new StringInfo(c).LengthInTextElements != 1) throw new ValueError("one character at a time");
                    steps.Add(Type(c));
                    break;
                }
                case "text":
                    steps.Add(Type(Str(e["s"])));
                    break;
                default:
                    throw new ValueError("unknown event");
            }
        }
        return steps;
    }

    static (long X, long Y) Point(JsonObject e, long width, long height) => (Scale(Num(e["x"]), width), Scale(Num(e["y"]), height));

    static int Button(JsonObject e)
    {
        var b = (int)Num(e["b"]);
        return b is 1 or 2 or 3 ? b : 1;
    }

    public static readonly IReadOnlyList<IReadOnlyList<string>> Release =
    [
        ["xdotool", "mouseup", "1"], ["xdotool", "mouseup", "2"], ["xdotool", "mouseup", "3"],
        ["xdotool", "keyup", "ctrl", "alt", "shift"],
    ];
}

public sealed class RemoteControl
{
    public const double DefaultMinutes = 30;
    public const double MaxMinutes = 120;
    public const string Refusal = "ned is using my screen right now";
    public const string NoteText = "ned is controlling your screen right now. don't comment on what is on it and don't use your computer until ned is done";
    public const double FrameGap = 0.3;
    public const string EnabledKey = "control_on";

    public static RemoteControl? Instance { get; set; }

    public static bool IsActive => Instance?.Active == true;

    public static string Note() => IsActive ? NoteText : "";

    readonly Desktop desktop;
    readonly Memory memory;
    readonly Func<double> now;
    readonly SemaphoreSlim frames = new(1, 1);
    double? lastFrameAt;
    byte[]? lastFrame;
    double ends;
    double started;
    (long W, long H)? size;

    public RemoteControl(Desktop desktop, Memory memory, Func<double>? now = null)
    {
        this.desktop = desktop;
        this.memory = memory;
        this.now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        Grab = DefaultGrab;
        Instance = this;
        SteamGuard.Control = () => Active;
    }

    public Func<Task<byte[]>> Grab { get; set; }
    public Func<Task>? OnStart { get; set; }
    public ScreenStream? Screen { get; set; }
    public Func<string, Task>? OnEnd { get; set; }
    public bool Active => ends > 0 && now() < ends;
    public double Ends => ends;
    public double Started => started;
    public long Events { get; private set; }
    public long Typed { get; private set; }
    public long Frames { get; private set; }
    public (long W, long H)? Size => size;
    public bool Enabled => memory.GetState(EnabledKey) != "0";

    public double Remaining => Active ? ends - now() : 0;

    void Audit(string what) => memory.Audit(what, true, ts: now());

    public async Task<string> Start(double minutes = DefaultMinutes)
    {
        if (!Enabled) throw new ValueError("remote control is switched off, turn it on with /cinderplay control on");
        if (Active) throw new ValueError("control is already running, extend it or end it");
        var mins = Math.Clamp(double.IsFinite(minutes) ? minutes : DefaultMinutes, 1, MaxMinutes);
        desktop.ForgetSize();
        size = await desktop.ScreenSize();
        started = now();
        ends = started + mins * 60;
        Events = 0;
        Typed = 0;
        Frames = 0;
        lastFrameAt = null;
        lastFrame = null;
        Audit(Py.F("control started for %d min", (long)mins));
        if (Steam.Instance?.Session is { Done: false } s) s.Cancel("ned took over my screen");
        if (Screen != null) await Screen.Start();
        if (OnStart != null) await OnStart();
        return Py.F("control on for %d minutes", (long)mins);
    }

    public string Extend(double minutes = 15)
    {
        if (!Active) throw new ValueError("control isn't running");
        var add = Math.Clamp(double.IsFinite(minutes) ? minutes : 15, 1, MaxMinutes);
        var cap = started + MaxMinutes * 60;
        var next = Math.Min(ends + add * 60, cap);
        if (next <= ends) throw new ValueError("control is already at the 2 hour limit");
        ends = next;
        Audit(Py.F("control extended to %d min left", (long)Math.Round((ends - now()) / 60)));
        return Py.F("control runs for %d more minutes", (long)Math.Round((ends - now()) / 60));
    }

    public async Task<string> End(string why = "ended")
    {
        var was = ends > 0;
        var live = Active;
        ends = 0;
        lastFrame = null;
        lastFrameAt = null;
        if (!was) return "control wasn't running";
        if (Screen != null) await Screen.Stop();
        await Releasing();
        Audit(Py.F("control %s after %d events, %d typed chunks", why, Events, Typed));
        if (OnEnd != null) await OnEnd(why);
        return live ? "control ended, her screen is hers again" : "control had already run out";
    }

    public async Task<string> Kill()
    {
        var text = await End("killed");
        memory.SetState(EnabledKey, "0");
        return text;
    }

    public async Task Tick()
    {
        if (ends > 0 && now() >= ends) await End("expired");
        else if (!Active && Screen?.Up == true) await Screen.Stop();
    }

    async Task Releasing()
    {
        foreach (var argv in ControlMap.Release)
        {
            try
            {
                await desktop.Runner.Run(argv, 5);
            }
            catch (DesktopError)
            {
            }
        }
    }

    public async Task<int> Input(JsonArray events)
    {
        if (!Active) throw new ValueError("control isn't running");
        var (w, h) = size ?? await desktop.ScreenSize();
        var steps = ControlMap.Plan(events, w, h);
        foreach (var step in steps)
        {
            if (!Active) throw new ValueError("control ended");
            if (step.Stdin != null)
            {
                var (code, _, _) = await desktop.Runner.RunWithInput(step.Argv, Encoding.UTF8.GetBytes(step.Stdin), 30);
                if (code != 0) throw new DesktopError("couldn't type into her screen");
                Typed++;
            }
            else
            {
                var (code, _, _) = await desktop.Runner.Run(step.Argv, 10);
                if (code != 0) throw new DesktopError("xdotool failed");
            }
        }
        Events += events.Count;
        return steps.Count;
    }

    public async Task<int> Text(string text, bool enter)
    {
        if (!Active) throw new ValueError("control isn't running");
        var (code, _, _) = await desktop.Runner.RunWithInput(ControlMap.Type(text).Argv, Encoding.UTF8.GetBytes(text), 60);
        if (code != 0) throw new DesktopError("couldn't type into her screen");
        Typed++;
        if (enter) await desktop.Runner.Run(["xdotool", "key", "Return"], 10);
        return text.Length;
    }

    public async Task<byte[]> Frame()
    {
        if (!Active) throw new ValueError("control isn't running");
        if (lastFrame != null && lastFrameAt is { } t && now() - t < FrameGap) return lastFrame;
        await frames.WaitAsync();
        try
        {
            if (!Active) throw new ValueError("control isn't running");
            if (lastFrame != null && lastFrameAt is { } t2 && now() - t2 < FrameGap) return lastFrame;
            var data = await Grab();
            lastFrame = data;
            lastFrameAt = now();
            Frames++;
            return data;
        }
        finally
        {
            frames.Release();
        }
    }

    async Task<byte[]> DefaultGrab()
    {
        var done = await desktop.Platform.Processes.Run(
            ["ffmpeg", "-loglevel", "error", "-f", "x11grab", "-draw_mouse", "1", "-i", desktop.Runner.Display, "-frames:v", "1", "-vf", "scale='min(1280,iw)':-2", "-q:v", "5", "-f", "image2pipe", "-vcodec", "mjpeg", "pipe:1"],
            8, env: desktop.Runner.Env());
        if (done.Code != 0 || done.Stdout.Length == 0) throw new DesktopError("nothing was captured");
        return done.Stdout;
    }

    public JsonObject Status() => new()
    {
        ["enabled"] = Enabled,
        ["active"] = Active,
        ["remaining"] = (long)Math.Round(Remaining),
        ["events"] = Events,
        ["typed"] = Typed,
        ["width"] = size?.W ?? 0,
        ["height"] = size?.H ?? 0,
        ["screen"] = Screen?.Status(),
    };

    public async Task<string> Command(bool owner, string action, double minutes = DefaultMinutes)
    {
        if (!owner) return "owner only sorry";
        switch (action)
        {
            case "status":
                return Active ? Py.F("control is on, %d min left, %d events, %d typed", (long)Math.Round(Remaining / 60), Events, Typed) : Py.F("control is off%s", Enabled ? "" : " and switched off");
            case "off":
                var text = await Kill();
                return text + ". remote control is switched off until /cinderplay control on";
            case "on":
                memory.SetState(EnabledKey, "1");
                return "remote control is allowed again, start it from the dashboard";
            case "end":
                return await End();
        }
        return "say status, on, off or end";
    }
}
