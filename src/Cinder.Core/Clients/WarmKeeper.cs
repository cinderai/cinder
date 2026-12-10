using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class WarmKeeper
{
    public static readonly string[] Names = ["llm", "whisper", "tts"];
    public static WarmKeeper? Current { get; private set; }

    readonly GpuManager gpu;
    readonly IClock clock;
    readonly IOutput? output;
    readonly Func<string?> blocked;
    readonly Func<bool> replying;
    readonly Dictionary<string, double> logged = new();
    TaskCompletionSource<bool>? kicked;
    CancellationTokenSource? stop;
    string cause = "idle";
    double? imageIdle;
    double kickedAt;

    public WarmKeeper(GpuManager gpu, IClock clock, IOutput? output = null, Func<string?>? blocked = null, Func<bool>? replying = null, bool enabled = true, double poll = 15)
    {
        this.gpu = gpu;
        this.clock = clock;
        this.output = output;
        this.blocked = blocked ?? (() => null);
        this.replying = replying ?? (() => false);
        Enabled = enabled;
        Poll = poll;
        gpu.Warmer = this;
        if (enabled)
            foreach (var n in Names)
                if (Local(n)) gpu.Pinned.Add(n);
    }

    bool Local(string name) => gpu.Clients.ContainsKey(name) && !gpu.Remote(name);

    public static WarmKeeper ForEnv(GpuManager gpu, Platform platform, Func<string?>? blocked = null, Func<bool>? replying = null)
    {
        var on = platform.Env.Or("KEEP_WARM", "1") != "0";
        var raw = platform.Env.Or("KEEP_WARM_POLL", "15");
        var poll = double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) && p >= 1 ? p : 15;
        return new WarmKeeper(gpu, platform.Clock, platform.Out, blocked, replying, on, poll);
    }

    public bool Enabled { get; }
    public double Poll { get; }
    public double ImageGrace { get; set; } = 60;
    public double LoadLimit { get; set; } = 240;
    public double LogGap { get; set; } = 600;
    public string Last { get; private set; } = "";
    public string Waiting { get; private set; } = "";
    public double? LastAt { get; private set; }
    public Task? Runner { get; private set; }

    public void Kick(string why)
    {
        cause = why;
        kickedAt = clock.Monotonic();
        kicked?.TrySetResult(true);
    }

    public JsonObject Status()
    {
        var resident = new JsonObject();
        foreach (var n in Names)
            if (Local(n)) resident[n] = gpu.Resident.Contains(n);
        return new JsonObject
        {
            ["enabled"] = Enabled,
            ["resident"] = resident,
            ["last"] = Last,
            ["waiting"] = Waiting.Length > 0 ? Waiting : "ready",
            ["at"] = LastAt,
        };
    }

    void Say(string line, string? key = null)
    {
        if (key == null)
        {
            output?.Print(line);
            return;
        }
        var now = clock.Monotonic();
        if (logged.TryGetValue(key, out var at) && now - at < LogGap) return;
        logged[key] = now;
        output?.Print(line);
    }

    string? Why()
    {
        if (gpu.Held != null) return "training";
        if (gpu.Leased) return "game running";
        if (blocked() is { Length: > 0 } job) return job;
        if (gpu.AnyLoading || gpu.Locked) return "a model is loading";
        if (replying()) return "mid-reply";
        return null;
    }

    string Skip(string why)
    {
        Waiting = why;
        Say("warm: skipped, " + why, "skip " + why);
        return why;
    }

    public async Task<string> Tick(CancellationToken ct = default)
    {
        if (!Enabled) return Waiting = "off";
        if (Why() is { } why) return Skip(why);
        if (gpu.Resident.Contains("image"))
        {
            if (gpu.Busy("image")) return Skip("image server busy");
            var now = clock.Monotonic();
            imageIdle ??= now;
            if (now - imageIdle < ImageGrace) return Skip("image model still resident");
            var missing = Names.Any(n => Local(n) && !gpu.Resident.Contains(n));
            if (!missing) return Waiting = "";
            await gpu.Release("image", ct);
            imageIdle = null;
            Last = "freed the image model";
            LastAt = clock.Time();
            Say("warm: freed the idle image model");
        }
        else imageIdle = null;
        var did = new List<string>();
        foreach (var name in Names)
        {
            if (!Local(name)) continue;
            if (Why() is { } block) return did.Count > 0 ? Done(did) : Skip(block);
            var started = clock.Monotonic();
            if (gpu.Resident.Contains(name))
            {
                if (name == "llm" && gpu.Clients[name] is IOllama ollama && !await Loaded(ollama, ct))
                {
                    await clock.WaitFor(c => gpu.Warm(name, c), LoadLimit, ct);
                    did.Add("warmed llm");
                    Say(Py.F("warm: warmed llm %s after %s (%d s)", ollama.Model, cause, (int)(clock.Monotonic() - started)));
                }
                continue;
            }
            if (gpu.UsedMb() + gpu.Sizes[name] > gpu.RoomMb()) return did.Count > 0 ? Done(did) : Skip("no room for " + name);
            try
            {
                await clock.WaitFor(c => gpu.Ensure(name, ct: c), LoadLimit, ct);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Waiting = "loading " + name + " failed";
                Say(Py.F("warm: loading %s failed: %s", name, Errs.Repr(err)), "fail " + name);
                return Waiting;
            }
            did.Add("loaded " + name);
            Say(Py.F("warm: loaded %s after %s (%d s)", name, cause, (int)(clock.Monotonic() - started)));
        }
        return did.Count > 0 ? Done(did) : (Waiting = "");
    }

    string Done(List<string> did)
    {
        Waiting = "";
        Last = string.Join(", ", did) + " after " + cause;
        LastAt = clock.Time();
        cause = "idle";
        return Last;
    }

    static async Task<bool> Loaded(IOllama ollama, CancellationToken ct)
    {
        try
        {
            if (await ollama.Running(ct) is not JsonObject o || o["models"] is not JsonArray models) return true;
            var want = ModelHygiene.Norm(ollama.Model);
            return models.Any(m => m?["name"]?.GetValue<string>() is { } n && ModelHygiene.Norm(n) == want);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            return true;
        }
    }

    public void Start()
    {
        if (!Enabled || Runner != null) return;
        Current = this;
        stop = new CancellationTokenSource();
        var ct = stop.Token;
        Runner = Aio.Spawn(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Tick(ct);
                }
                catch (Exception err) when (!Errs.Cancel(err))
                {
                    Say("warm: tick failed: " + Errs.Repr(err), "tick");
                }
                kicked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    await Task.WhenAny(clock.Sleep(Poll, ct), kicked.Task);
                    if (kicked.Task.IsCompleted) await clock.Sleep(1, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    public async Task Stop()
    {
        stop?.Cancel();
        if (Runner != null)
            try
            {
                await Runner;
            }
            catch (Exception err) when (Errs.Cancel(err))
            {
            }
        Runner = null;
        if (Current == this) Current = null;
    }
}
