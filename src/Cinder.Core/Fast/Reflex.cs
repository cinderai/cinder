using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public interface IInput
{
    void Down(string key);
    void Up(string key);
    void Rel(int dx, int dy);
    void ButtonDown(int button);
    void ButtonUp(int button);
    void ReleaseAll();
}

public sealed class XdoInput(DesktopRunner desktop, Func<string, bool>? blocked = null) : IInput, IDisposable
{
    static readonly Regex KeyName = new(@"^[A-Za-z0-9_]{1,30}$", RegexOptions.Compiled);
    readonly HashSet<string> keys = [];
    readonly HashSet<int> buttons = [];
    readonly object gate = new();
    Process? proc;

    public int Restarts { get; private set; }
    public long Sent { get; private set; }

    void Send(string line)
    {
        lock (gate)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (proc == null || proc.HasExited) Start();
                    proc!.StandardInput.WriteLine(line);
                    proc.StandardInput.Flush();
                    Sent++;
                    return;
                }
                catch (Exception err) when (err is IOException or InvalidOperationException)
                {
                    proc = null;
                }
            }
            throw new DesktopError("xdotool input pipe is down");
        }
    }

    void Start()
    {
        var info = new ProcessStartInfo("xdotool") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-");
        foreach (var kv in desktop.Env()) info.Environment[kv.Key] = kv.Value;
        proc = Process.Start(info) ?? throw new DesktopError("xdotool didn't start");
        _ = proc.StandardOutput.ReadToEndAsync();
        _ = proc.StandardError.ReadToEndAsync();
        if (Sent > 0) Restarts++;
    }

    string Ok(string key)
    {
        var k = Desktop.CheckCombo(key);
        if (k.Contains('+') || !KeyName.IsMatch(k) || blocked?.Invoke(k) == true) throw new ValueError("key not allowed: " + key);
        return k;
    }

    public void Down(string key)
    {
        var k = Ok(key);
        lock (gate)
        {
            if (!keys.Add(k)) return;
            Send("keydown " + k);
        }
    }

    public void Up(string key)
    {
        var k = Ok(key);
        lock (gate)
        {
            if (!keys.Remove(k)) return;
            Send("keyup " + k);
        }
    }

    public void Rel(int dx, int dy) => Send($"mousemove_relative -- {Math.Clamp(dx, -400, 400)} {Math.Clamp(dy, -400, 400)}");

    public void ButtonDown(int button)
    {
        if (button is < 1 or > 3) return;
        lock (gate)
        {
            if (buttons.Add(button)) Send("mousedown " + button);
        }
    }

    public void ButtonUp(int button)
    {
        lock (gate)
        {
            if (buttons.Remove(button)) Send("mouseup " + button);
        }
    }

    public void ReleaseAll()
    {
        lock (gate)
        {
            foreach (var k in keys.ToList())
            {
                try
                {
                    Send("keyup " + k);
                }
                catch (DesktopError)
                {
                }
            }
            foreach (var b in buttons.ToList())
            {
                try
                {
                    Send("mouseup " + b);
                }
                catch (DesktopError)
                {
                }
            }
            keys.Clear();
            buttons.Clear();
        }
    }

    public void Dispose()
    {
        ReleaseAll();
        lock (gate)
        {
            try
            {
                proc?.StandardInput.Close();
                if (proc is { HasExited: false }) proc.Kill();
            }
            catch (Exception err) when (err is IOException or InvalidOperationException)
            {
            }
            proc = null;
        }
    }
}

public sealed class FocusWatch(Func<Task<string>> read, IClock clock, double every = 0.25)
{
    string title = "";
    double at = double.NegativeInfinity;

    public (string Title, double AgeS) Latest() => (title, clock.Monotonic() - at);

    public async Task Poll()
    {
        try
        {
            title = await read();
            at = clock.Monotonic();
        }
        catch (PyError)
        {
        }
    }

    public async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Poll();
            try
            {
                await clock.Sleep(every, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

public sealed record ReflexView(Frame? Cur, Frame? Prev, double AgeS);

public sealed record ReflexStats(double Hz, double TickP95Ms, long Ticks, long Overruns, long Throttled, long Paused, long Actions, string Mode, string Stopped, string Pause);

public sealed class ReflexRunner
{
    public const double PauseStopS = 3;
    public const double FocusMaxAgeS = 1.0;

    readonly GameProfile profile;
    readonly Regex title;
    readonly Func<ReflexView> view;
    readonly Func<(string Title, double AgeS)> focus;
    readonly IInput input;
    readonly Random rng;
    readonly object gate = new();
    readonly Dictionary<string, TriggerResult> results = [];
    readonly Dictionary<string, bool> intents;
    readonly HashSet<string> heldKeys = [];
    readonly HashSet<int> heldButtons = [];
    readonly List<(double At, string Key, int Button)> releases = [];
    readonly Dictionary<string, RuleState> states = [];
    readonly Queue<double> actionTimes = new();
    readonly Queue<double> tickTimes = new();
    readonly List<double> tickMs = [];
    long lastFrame = -1;
    double pausedSince = -1;
    string pause = "";

    sealed class RuleState
    {
        public bool Active;
        public double ArmAt;
        public bool Fresh;
        public double[] Next = new double[8];
        public bool Switched;
    }

    public ReflexRunner(GameProfile profile, Func<ReflexView> view, Func<(string Title, double AgeS)> focus, IInput input, Random? rng = null)
    {
        this.profile = profile;
        this.view = view;
        this.focus = focus;
        this.input = input;
        this.rng = rng ?? new Random();
        title = new Regex(profile.Title, RegexOptions.IgnoreCase);
        intents = new Dictionary<string, bool>(profile.Intents);
        Mode = profile.StartMode;
    }

    public string Mode { get; private set; }
    public string Risk { get; private set; } = "low";
    public bool Stopped { get; private set; }
    public string StopReason { get; private set; } = "";
    public long Ticks { get; private set; }
    public long Overruns { get; private set; }
    public long Throttled { get; private set; }
    public long Paused { get; private set; }
    public long Actions { get; private set; }
    public GameProfile Profile => profile;
    public IReadOnlyDictionary<string, bool> Intents => intents;
    public IReadOnlyDictionary<string, TriggerResult> Results => results;

    public void Stop(string why)
    {
        lock (gate)
        {
            if (Stopped) return;
            Stopped = true;
            StopReason = why;
            releases.Clear();
            heldKeys.Clear();
            heldButtons.Clear();
            input.ReleaseAll();
        }
    }

    public bool Direct(string? mode, IReadOnlyDictionary<string, bool>? set, string? risk)
    {
        lock (gate)
        {
            var ok = true;
            if (set != null)
                foreach (var (k, v) in set)
                {
                    if (intents.ContainsKey(k)) intents[k] = v;
                    else ok = false;
                }
            if (!string.IsNullOrEmpty(mode))
            {
                if (profile.Modes.ContainsKey(mode)) SwitchMode(mode);
                else ok = false;
            }
            if (risk is "low" or "high")
            {
                Risk = risk;
                if (risk == "high" && profile.Modes.ContainsKey("safe")) SwitchMode("safe");
            }
            return ok;
        }
    }

    void SwitchMode(string mode)
    {
        if (mode == Mode) return;
        Mode = mode;
        states.Clear();
        ReleaseHeld();
    }

    void ReleaseHeld()
    {
        releases.Clear();
        heldKeys.Clear();
        heldButtons.Clear();
        input.ReleaseAll();
    }

    bool Allow(double now)
    {
        while (actionTimes.Count > 0 && now - actionTimes.Peek() >= 1) actionTimes.Dequeue();
        if (actionTimes.Count >= profile.MaxActionsPerSec)
        {
            Throttled++;
            return false;
        }
        actionTimes.Enqueue(now);
        Actions++;
        return true;
    }

    double Jit(double[] r) => (r[0] + rng.NextDouble() * (r[1] - r[0])) / 1000.0;

    public void Tick(double now)
    {
        lock (gate)
        {
            if (Stopped) return;
            Ticks++;
            tickTimes.Enqueue(now);
            while (tickTimes.Count > 0 && now - tickTimes.Peek() > 2) tickTimes.Dequeue();
            var v = view();
            var (name, nameAge) = focus();
            string? why = null;
            if (v.Cur == null || v.AgeS * 1000 > profile.StaleMs) why = "frame too old";
            else if (nameAge > FocusMaxAgeS) why = "window focus unknown";
            else if (!title.IsMatch(name)) why = "wrong window focused";
            if (why != null)
            {
                pause = why;
                Paused++;
                if (heldKeys.Count > 0 || heldButtons.Count > 0 || releases.Count > 0) ReleaseHeld();
                if (pausedSince < 0) pausedSince = now;
                if (now - pausedSince > PauseStopS) Stop(why + " for " + PauseStopS + " s");
                return;
            }
            pause = "";
            pausedSince = -1;
            DoReleases(now);
            if (v.Cur!.Id != lastFrame)
            {
                lastFrame = v.Cur.Id;
                foreach (var (n, t) in profile.Triggers) results[n] = Triggers.Eval(t, v.Cur, v.Prev);
            }
            RunRules(now);
        }
    }

    void DoReleases(double now)
    {
        for (var i = releases.Count - 1; i >= 0; i--)
        {
            var r = releases[i];
            if (r.At > now) continue;
            releases.RemoveAt(i);
            if (r.Key.Length > 0)
            {
                input.Up(r.Key);
                heldKeys.Remove(r.Key);
            }
            else
            {
                input.ButtonUp(r.Button);
                heldButtons.Remove(r.Button);
            }
        }
    }

    bool Cond(RuleDef r)
    {
        foreach (var w in r.When)
        {
            var neg = w.StartsWith('!');
            var n = neg ? w[1..] : w;
            var on = results.TryGetValue(n, out var t) ? t.On : intents.TryGetValue(n, out var i) && i;
            if (on == neg) return false;
        }
        return true;
    }

    static int Btn(string b) => b switch { "right" => 3, "middle" => 2, _ => 1 };

    void RunRules(double now)
    {
        var wantKeys = new HashSet<string>();
        var wantButtons = new HashSet<int>();
        var rules = profile.Modes[Mode];
        for (var ri = 0; ri < rules.Count; ri++)
        {
            var r = rules[ri];
            var id = Mode + ":" + ri;
            if (!states.TryGetValue(id, out var st)) states[id] = st = new RuleState();
            if (!Cond(r))
            {
                st.Active = false;
                st.Switched = false;
                continue;
            }
            if (!st.Active)
            {
                st.Active = true;
                st.Fresh = true;
                st.ArmAt = now + Jit(profile.ReactMs);
            }
            if (now < st.ArmAt) continue;
            if (r.Mode.Length > 0 && !st.Switched)
            {
                st.Switched = true;
                SwitchMode(r.Mode);
                return;
            }
            for (var ai = 0; ai < r.Do.Count && ai < 8; ai++) Act(r, r.Do[ai], st, ai, now, wantKeys, wantButtons);
            st.Fresh = false;
        }
        foreach (var k in heldKeys.ToList())
        {
            if (wantKeys.Contains(k) || releases.Any(x => x.Key == k)) continue;
            input.Up(k);
            heldKeys.Remove(k);
        }
        foreach (var b in heldButtons.ToList())
        {
            if (wantButtons.Contains(b) || releases.Any(x => x.Button == b)) continue;
            input.ButtonUp(b);
            heldButtons.Remove(b);
        }
        foreach (var k in wantKeys)
            if (!heldKeys.Contains(k) && Allow(now))
            {
                input.Down(k);
                heldKeys.Add(k);
            }
        foreach (var b in wantButtons)
            if (!heldButtons.Contains(b) && Allow(now))
            {
                input.ButtonDown(b);
                heldButtons.Add(b);
            }
    }

    void Act(RuleDef r, ActionDef a, RuleState st, int ai, double now, HashSet<string> wantKeys, HashSet<int> wantButtons)
    {
        switch (a.Do)
        {
            case "hold":
                wantKeys.Add(profile.KeyFor(a.Key));
                break;
            case "mouse_hold":
                wantButtons.Add(Btn(a.Button));
                break;
            case "mode":
                SwitchMode(a.Mode);
                break;
            case "tap":
            case "click":
            {
                var due = r.CooldownMs > 0 ? now >= st.Next[ai] : st.Fresh;
                if (!due) break;
                if (!Pulse(a, now)) break;
                st.Next[ai] = now + r.CooldownMs / 1000.0;
                break;
            }
            case "repeat":
                if (now < st.Next[ai]) break;
                if (Pulse(a, now)) st.Next[ai] = now + Jit(a.EveryMs);
                break;
            case "mouse":
                if (now < st.Next[ai]) break;
                if (Allow(now))
                {
                    input.Rel((int)Math.Round(a.Move[0]), (int)Math.Round(a.Move[1]));
                    st.Next[ai] = now + Jit(a.EveryMs);
                }
                break;
            case "aim":
            {
                if (now < st.Next[ai] || !results.TryGetValue(a.Aim, out var t) || !t.Seen) break;
                if (Math.Abs(t.Dx) < a.Deadzone && Math.Abs(t.Dy) < a.Deadzone) break;
                var dx = (int)Math.Round(Math.Clamp(t.Dx * a.PxPerUnit * a.Gain, -a.MaxPx, a.MaxPx));
                var dy = (int)Math.Round(Math.Clamp(t.Dy * a.PxPerUnit * a.Gain, -a.MaxPx, a.MaxPx));
                if (Allow(now))
                {
                    input.Rel(dx, dy);
                    st.Next[ai] = now + Jit(a.EveryMs);
                }
                break;
            }
        }
    }

    bool Pulse(ActionDef a, double now)
    {
        if (!Allow(now)) return false;
        var hold = Jit(a.HoldMs);
        if (a.Do == "click")
        {
            var b = Btn(a.Button);
            if (heldButtons.Contains(b)) return false;
            input.ButtonDown(b);
            heldButtons.Add(b);
            releases.Add((now + hold, "", b));
        }
        else
        {
            var k = profile.KeyFor(a.Key);
            if (heldKeys.Contains(k)) return false;
            input.Down(k);
            heldKeys.Add(k);
            releases.Add((now + hold, k, 0));
        }
        return true;
    }

    public async Task Run(IClock clock, CancellationToken ct)
    {
        var period = 1.0 / profile.Hz;
        var next = clock.Monotonic();
        try
        {
            while (!Stopped && !ct.IsCancellationRequested)
            {
                var t0 = clock.Monotonic();
                try
                {
                    Tick(t0);
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    Stop("input failed: " + err.Message);
                }
                var spent = (clock.Monotonic() - t0) * 1000;
                lock (gate)
                {
                    tickMs.Add(spent);
                    if (tickMs.Count > 300) tickMs.RemoveAt(0);
                }
                next += period;
                var wait = next - clock.Monotonic();
                if (wait > 0) await clock.Sleep(wait, ct);
                else
                {
                    Overruns++;
                    next = clock.Monotonic();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Stop(ct.IsCancellationRequested ? "cancelled" : "ended");
        }
    }

    public ReflexStats Stats()
    {
        lock (gate)
        {
            double hz = 0, p95 = 0;
            if (tickTimes.Count > 1) hz = (tickTimes.Count - 1) / Math.Max(tickTimes.Last() - tickTimes.Peek(), 1e-3);
            if (tickMs.Count > 0) p95 = tickMs.OrderBy(x => x).ElementAt((int)(tickMs.Count * 0.95 - 0.001 < 0 ? 0 : tickMs.Count * 0.95 - 0.001));
            return new ReflexStats(Math.Round(hz, 1), Math.Round(p95, 2), Ticks, Overruns, Throttled, Paused, Actions, Mode, StopReason, pause);
        }
    }
}
