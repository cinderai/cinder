namespace Cinder.Core;

public sealed record ShareProbe(bool Playing, bool Blocked);

public sealed class AutoShare(Memory memory, Func<double> clock, Func<IShareStage?> stage, Func<Task<ShareProbe>> probe, Func<bool> audience, Func<bool>? control = null, double offAfter = AutoShare.DefaultOffAfter, double minOn = AutoShare.DefaultMinOn, double rearm = AutoShare.DefaultRearm, bool enabled = true)
{
    public const string Key = "auto_share_on";
    public const double DefaultOffAfter = 300;
    public const double DefaultMinOn = 90;
    public const double DefaultRearm = 120;
    public const double TaskHold = 300;

    static readonly HashSet<string> taskTools = new(StringComparer.Ordinal) { "game_session", "steam_launch", "roblox_play", "paint_open", "paint_do" };
    static readonly PyRegex taskApp = Py.Re(@"\b(?:brave|browser|chrome|firefox|pinta|paint)\b", PyReFlags.I);
    public static readonly PyRegex ShowAsk = Py.Re(@"\bshow\s+(?:me|us)\s+(?:the\s+|your\s+)?(?:game|gameplay|what\s+you(?:'re|\s+are)\s+(?:playing|doing|drawing)|what\s+you\s+drew|how\s+you\s+play|your\s+(?:browser|drawing|paint))\b|\blet\s+(?:me|us)\s+watch\s+you\b", PyReFlags.I);

    public static AutoShare? Current { get; set; }

    public static bool Default(IReadOnlyDictionary<string, string>? env) => (env?.GetValueOrDefault("AUTO_SHARE") ?? "") != "0";

    readonly bool envOn = enabled;
    double wantUntil = double.NegativeInfinity;
    double lastWant = double.NegativeInfinity;
    double onAt;
    double offAt = double.NegativeInfinity;
    string pending = "";
    string state = "idle";
    string why = "";

    public bool Mine { get; private set; }

    public bool On => envOn && memory.GetState(Key) != "0";

    public string State => state;

    public static bool IsTask(string tool, string app) =>
        taskTools.Contains(tool) || (tool == "desktop_open" && taskApp.Search(app) != null);

    public void Used(string tool, string app = "")
    {
        if (IsTask(tool, app)) Want(TaskHold);
    }

    public void Want(double seconds = TaskHold)
    {
        wantUntil = Math.Max(wantUntil, clock() + seconds);
    }

    public string TakeNote()
    {
        if (pending.Length > 0)
        {
            var n = pending;
            pending = "";
            return n;
        }
        if (Mine && stage()?.StreamMode == "hidden")
            return "Your screen share is on but hidden right now because a private window is open, so nobody can see it. If anyone asks about your screen, say plainly that it's hidden and don't describe what's on it.";
        return "";
    }

    string Set(string s, string reason = "")
    {
        state = s;
        why = reason;
        return s;
    }

    public async Task<string> Tick()
    {
        var now = clock();
        var st = stage();
        if (st == null) return Set("none", "the activity isn't running");
        if (Mine && !st.HerOn)
        {
            Mine = false;
            offAt = now;
        }
        if (!On)
        {
            if (Mine && control?.Invoke() != true)
            {
                st.SetLive(false);
                Mine = false;
                offAt = now;
            }
            return Set("off", "auto share is switched off");
        }
        if (control?.Invoke() == true) return Set("control", "ned has take control");
        ShareProbe seen;
        try
        {
            seen = await probe();
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            seen = new ShareProbe(false, false);
        }
        var wanted = seen.Playing || now < wantUntil;
        if (wanted) lastWant = now;
        if (st.HerOn)
        {
            if (!Mine) return Set("manual", "someone else turned it on");
            if (wanted) return Set("live", "");
            var idle = now - lastWant;
            if (idle >= offAfter && now - onAt >= minOn)
            {
                st.SetLive(false);
                Mine = false;
                offAt = now;
                return Set("cooling", "turned off after being idle");
            }
            return Set("live", Py.F("off in %ds if nothing starts", (long)Math.Max(0, Math.Max(offAfter - idle, minOn - (now - onAt)))));
        }
        if (!wanted) return Set(now - offAt < rearm ? "cooling" : "idle");
        if (now - offAt < rearm) return Set("cooling", "turned off a moment ago");
        if (!audience()) return Set("waiting", "nobody is in voice");
        if (seen.Blocked) return Set("blocked", "a private window is open");
        if (ScreenShare.Decide(st, true) != ShareMove.Live) return Set("locked", !st.Enabled ? "the activity is off" : "ned's screen switch is off");
        st.SetLive(true);
        Mine = true;
        onAt = now;
        pending = Py.F("You just turned your screen share on yourself in the Cinder Activity because you're %s and someone is in voice. Tell them in one short line that they can watch it (%s). Don't over explain. It switches off by itself a while after you stop.", seen.Playing ? "playing a game" : "working on something", ScreenShare.Where);
        return Set("live", "started");
    }

    public async Task Run(Func<double, CancellationToken, Task> sleep, CancellationToken ct = default, double every = 15)
    {
        while (!ct.IsCancellationRequested)
        {
            await sleep(every, ct);
            try
            {
                await Tick();
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
            }
        }
    }

    public Row Board() => new()
    {
        ["on"] = On,
        ["state"] = state,
        ["why"] = why,
        ["mine"] = Mine,
    };
}
