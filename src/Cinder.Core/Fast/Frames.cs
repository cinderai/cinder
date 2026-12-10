using System.Diagnostics;

namespace Cinder.Core;

public sealed class Frame(long id, double ts, int w, int h, byte[] rgb)
{
    public long Id { get; } = id;
    public double Ts { get; } = ts;
    public int W { get; } = w;
    public int H { get; } = h;
    public byte[] Rgb { get; } = rgb;

    public (int R, int G, int B) At(int x, int y)
    {
        var i = (y * W + x) * 3;
        return (Rgb[i], Rgb[i + 1], Rgb[i + 2]);
    }

    public int Luma(int x, int y)
    {
        var i = (y * W + x) * 3;
        return (Rgb[i] * 77 + Rgb[i + 1] * 150 + Rgb[i + 2] * 29) >> 8;
    }

    public static Frame Solid(int w, int h, byte r, byte g, byte b, long id = 0, double ts = 0)
    {
        var data = new byte[w * h * 3];
        for (var i = 0; i < data.Length; i += 3)
        {
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
        }
        return new Frame(id, ts, w, h, data);
    }

    public void Fill(double x0, double y0, double x1, double y1, byte r, byte g, byte b)
    {
        var rect = new Roi(x0, y0, x1, y1).Rect(W, H);
        for (var y = rect.Y0; y < rect.Y1; y++)
            for (var x = rect.X0; x < rect.X1; x++)
            {
                var i = (y * W + x) * 3;
                Rgb[i] = r;
                Rgb[i + 1] = g;
                Rgb[i + 2] = b;
            }
    }
}

public sealed record Roi(double X0, double Y0, double X1, double Y1)
{
    public static readonly Roi Full = new(0, 0, 1, 1);

    public (int X0, int Y0, int X1, int Y1) Rect(int w, int h)
    {
        var x0 = Math.Clamp((int)Math.Floor(X0 * w), 0, w - 1);
        var y0 = Math.Clamp((int)Math.Floor(Y0 * h), 0, h - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(X1 * w), x0 + 1, w);
        var y1 = Math.Clamp((int)Math.Ceiling(Y1 * h), y0 + 1, h);
        return (x0, y0, x1, y1);
    }

    public bool Valid => X0 >= 0 && Y0 >= 0 && X1 <= 1 && Y1 <= 1 && X0 < X1 && Y0 < Y1;
}

public sealed record FrameHealth(bool Running, double Fps, double AgeMs, long Total, long Dropped, string Blocked);

public sealed class FrameBuffer(Func<double> now, double targetFps = 15)
{
    readonly object gate = new();
    readonly Queue<double> recent = new();
    long next;
    string blocked = "";
    double lastTs;

    public Frame? Last { get; private set; }
    public Frame? Before { get; private set; }
    public long Total { get; private set; }
    public long Dropped { get; private set; }
    public Func<bool>? Blocker { get; set; }
    public double TargetFps { get; set; } = targetFps;

    public string Blocked => blocked;

    public void Push(int w, int h, byte[] rgb)
    {
        lock (gate)
        {
            if (blocked.Length > 0 || Blocker?.Invoke() == true) return;
            var t = now();
            if (lastTs > 0 && TargetFps > 0)
            {
                var gap = t - lastTs;
                var period = 1 / TargetFps;
                if (gap > period * 1.6) Dropped += (long)Math.Round(gap / period) - 1;
            }
            lastTs = t;
            Before = Last;
            Last = new Frame(++next, t, w, h, rgb);
            Total++;
            recent.Enqueue(t);
            while (recent.Count > 0 && t - recent.Peek() > 2) recent.Dequeue();
        }
    }

    public void Block(string why)
    {
        lock (gate)
        {
            blocked = why;
            Last = null;
            Before = null;
            recent.Clear();
            lastTs = 0;
        }
    }

    public void Unblock()
    {
        lock (gate) blocked = "";
    }

    public Frame? Latest()
    {
        lock (gate)
        {
            if (Blocker?.Invoke() == true)
            {
                Last = null;
                Before = null;
                return null;
            }
            return Last;
        }
    }

    public Frame? Fresh(double maxAgeS)
    {
        var f = Latest();
        return f != null && now() - f.Ts <= maxAgeS ? f : null;
    }

    public Frame? Prior()
    {
        lock (gate) return Blocker?.Invoke() == true ? null : Before;
    }

    public double AgeOf(Frame f) => now() - f.Ts;

    public double Fps
    {
        get
        {
            lock (gate)
            {
                if (recent.Count < 2) return 0;
                var t = now();
                var span = Math.Max(recent.Last() - recent.Peek(), 1e-3);
                return t - recent.Last() > 1 ? 0 : (recent.Count - 1) / span;
            }
        }
    }

    public FrameHealth Health(bool running)
    {
        var f = Last;
        return new FrameHealth(running, Math.Round(Fps, 1), f == null ? -1 : Math.Round(AgeOf(f) * 1000), Total, Dropped, blocked);
    }
}

public interface IFrameSource
{
    Task Run(Action<int, int, byte[]> onFrame, CancellationToken ct);
}

public sealed class FfmpegSource(DesktopRunner desktop, int width = 640, int height = 360, int fps = 15, string ffmpeg = "ffmpeg") : IFrameSource
{
    public static string[] Args(string display, int width, int height, int fps) =>
        ["-loglevel", "error", "-f", "x11grab", "-draw_mouse", "0", "-framerate", fps.ToString(), "-i", display, "-vf", $"scale={width}:{height}", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"];

    public async Task Run(Action<int, int, byte[]> onFrame, CancellationToken ct)
    {
        var info = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in Args(desktop.Display, width, height, fps)) info.ArgumentList.Add(a);
        foreach (var kv in desktop.Env()) info.Environment[kv.Key] = kv.Value;
        using var proc = Process.Start(info) ?? throw new DesktopError("ffmpeg didn't start");
        _ = proc.StandardError.ReadToEndAsync();
        using var reg = ct.Register(() =>
        {
            try
            {
                proc.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
        });
        var stream = proc.StandardOutput.BaseStream;
        var size = width * height * 3;
        while (!ct.IsCancellationRequested)
        {
            var buf = new byte[size];
            try
            {
                await stream.ReadExactlyAsync(buf, ct);
            }
            catch (EndOfStreamException)
            {
                throw new DesktopError("capture ended");
            }
            onFrame(width, height, buf);
        }
    }
}

public sealed class FrameFeed
{
    readonly FrameBuffer buffer;
    readonly Func<int, IFrameSource> make;
    readonly IClock clock;
    readonly double idleStop;
    readonly Func<Task<string?>>? guard;
    readonly object gate = new();
    CancellationTokenSource? run;
    Task? loop;
    double lastRead;
    int leases;
    string lastError = "";

    public FrameFeed(FrameBuffer buffer, Func<int, IFrameSource> make, IClock clock, Func<Task<string?>>? guard = null, double idleStop = 20, int fps = 15)
    {
        this.buffer = buffer;
        this.make = make;
        this.clock = clock;
        this.guard = guard;
        this.idleStop = idleStop;
        Fps = fps;
        DefaultFps = fps;
        lastRead = clock.Monotonic();
    }

    public FrameBuffer Buffer => buffer;
    public int Fps { get; private set; }
    public int DefaultFps { get; }
    public bool Running => run != null;

    public void SetFps(int fps)
    {
        fps = Math.Clamp(fps, 1, 60);
        if (fps == Fps) return;
        Fps = fps;
        buffer.TargetFps = fps;
        bool was;
        lock (gate) was = run != null;
        if (!was) return;
        Stop();
        Start();
    }

    public string LastError => lastError;

    public sealed class Lease(FrameFeed feed) : IDisposable
    {
        int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0) feed.Release();
        }
    }

    public Lease Acquire()
    {
        lock (gate) leases++;
        Start();
        return new Lease(this);
    }

    void Release()
    {
        lock (gate)
        {
            leases--;
            lastRead = clock.Monotonic();
        }
    }

    public void Start()
    {
        lock (gate)
        {
            lastRead = clock.Monotonic();
            if (run != null) return;
            run = new CancellationTokenSource();
            var token = run.Token;
            loop = Task.Run(() => Loop(token));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? old;
        lock (gate)
        {
            old = run;
            run = null;
        }
        old?.Cancel();
    }

    public Frame? Latest(double maxAgeS)
    {
        lock (gate) lastRead = clock.Monotonic();
        Start();
        return buffer.Fresh(maxAgeS);
    }

    public async Task Tick()
    {
        if (guard != null)
        {
            string? why = null;
            try
            {
                why = await guard();
            }
            catch (PyError)
            {
            }
            if (why != null) buffer.Block(why);
            else buffer.Unblock();
        }
        bool idle;
        lock (gate) idle = run != null && leases == 0 && clock.Monotonic() - lastRead > idleStop;
        if (idle)
        {
            Stop();
            buffer.Block("capture idle");
            buffer.Unblock();
        }
    }

    async Task Loop(CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await Tick();
                try
                {
                    await clock.Sleep(1, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await make(Fps).Run(buffer.Push, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception err)
            {
                lastError = err is PyError p ? p.PyStr : err.Message;
            }
            try
            {
                await clock.Sleep(1, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public FrameHealth Health() => buffer.Health(Running);
}
