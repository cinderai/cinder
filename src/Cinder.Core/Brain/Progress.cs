using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class Progress
{
    public static Dictionary<long, double> Woke { get; set; } = new();
    public static double WakeGap { get; set; } = 60;
    public static double WakeAfter { get; set; } = 3.0;
    public static double WakeEvery { get; set; } = 1.0;
    public static double WatchGap { get; set; } = 1.0;

    public static string? Line(JsonNode? snap, string tier)
    {
        if (snap is not JsonObject s) return null;
        long pct;
        try
        {
            var raw = PyJson.ToPlain(s["percent"]);
            pct = Math.Max(0, Math.Min(100, Py.Int(Py.Truthy(raw) ? raw : 0L)));
        }
        catch (Exception err) when (err is TypeError or ValueError or OverflowError)
        {
            return null;
        }
        var phase = PyJson.ToPlain(s["phase"]) as string;
        if (phase == "loading") return Py.F("Loading %s image model... %d%%", tier, pct);
        if (phase == "generating") return Py.F("Generating %s image... %d%%", tier, pct);
        return null;
    }

    public static Task<T> Watch<T>(ISurface? surface, long channelId, long? pid, IImageClient image, string tier, Func<Task<T>> work, Platform platform, double? gap = null) =>
        Watch(surface, channelId, pid, image, tier, _ => work(), platform, gap);

    public static async Task<T> Watch<T>(ISurface? surface, long channelId, long? pid, IImageClient? image, string tier, Func<Poller?, Task<T>> work, Platform platform, double? gap = null)
    {
        if (pid == null || surface == null || image == null || !image.Polls) return await work(null);
        var poll = new Poller(surface, channelId, pid.Value, image, tier, platform, gap ?? WatchGap);
        using var stop = new CancellationTokenSource();
        var task = Aio.Spawn(() => poll.Run(stop.Token));
        try
        {
            return await work(poll);
        }
        finally
        {
            poll.Done = true;
            if (!poll.Busy) stop.Cancel();
            try
            {
                await task;
            }
            catch (Exception)
            {
            }
        }
    }

    public static Task<T> Wake<T>(ISurface? surface, RunContext ctx, Func<Task<T>> job, Platform platform, double? after = null, double? gap = null) =>
        Wake(surface, ctx, _ => job(), platform, after, gap);

    public static async Task<T> Wake<T>(ISurface? surface, RunContext ctx, Func<CancellationToken, Task<T>> job, Platform platform, double? after = null, double? gap = null, Func<double>? clock = null, CancellationToken ct = default)
    {
        clock ??= platform.Clock.Monotonic;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var task = Aio.Spawn(() => job(stop.Token));
        if (!ctx.Force || ctx.ViaVoice || surface == null) return await task;
        var began = clock();
        try
        {
            var done = await platform.Clock.WaitDone(task, after ?? WakeAfter, ct);
            if (done || clock() - Woke.GetValueOrDefault(ctx.ChannelId, -1e9) < WakeGap) return await task;
            Woke[ctx.ChannelId] = clock();
            long pid;
            try
            {
                pid = await surface.SendStatus(ctx.ChannelId, Py.F("Waking up my brain... %ds", clock() - began)) ?? 0;
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                platform.Out.Print(Py.F("wake status failed: %s", Errs.Repr(err)));
                return await task;
            }
            while (true)
            {
                done = await platform.Clock.WaitDone(task, gap ?? WakeEvery, ct);
                var secs = (long)(clock() - began);
                var text = done ? Py.F("Brain's awake (%ds)", secs) : Py.F("Waking up my brain... %ds", secs);
                try
                {
                    await surface.EditStatus(ctx.ChannelId, pid, text);
                }
                catch (Exception err) when (!Errs.Cancel(err))
                {
                    platform.Out.Print(Py.F("wake edit failed: %s", Errs.Repr(err)));
                }
                if (done) return await task;
            }
        }
        finally
        {
            if (!task.IsCompleted) stop.Cancel();
        }
    }
}

public sealed class Poller
{
    readonly Platform platform;

    public Poller(ISurface surface, long channelId, long pid, IImageClient image, string tier, Platform platform, double gap = 1.0, Func<double>? clock = null)
    {
        this.platform = platform;
        Surface = surface;
        ChannelId = channelId;
        Pid = pid;
        Image = image;
        Tier = tier;
        Gap = gap;
        Clock = clock ?? platform.Clock.Monotonic;
    }

    public ISurface Surface { get; }
    public long ChannelId { get; }
    public long Pid { get; }
    public IImageClient Image { get; }
    public string Tier { get; }
    public double Gap { get; }
    public Func<double> Clock { get; }
    public bool Done { get; set; }
    public bool Busy { get; private set; }
    public string? Shown { get; private set; }
    public double? At { get; private set; }

    public async Task Run(CancellationToken ct = default)
    {
        while (!Done)
        {
            await platform.Clock.Sleep(Gap, ct);
            ct.ThrowIfCancellationRequested();
            JsonNode? snap;
            try
            {
                snap = await Image.Progress(ct);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                continue;
            }
            if (snap == null) return;
            var text = Progress.Line(snap, Tier);
            var now = Clock();
            if (Done || text == null || text.Length == 0 || text == Shown || (At != null && now - At.Value < Gap)) continue;
            Busy = true;
            try
            {
                await Surface.EditStatus(ChannelId, Pid, text);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                platform.Out.Print(Py.F("progress edit failed: %s", Errs.Repr(err)));
            }
            finally
            {
                Busy = false;
            }
            (Shown, At) = (text, now);
        }
    }
}
