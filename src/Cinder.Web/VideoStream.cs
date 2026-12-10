using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Cinder.Core;

namespace Cinder.Web;

public sealed class AuSplitter
{
    byte[] buf = new byte[1 << 16];
    int len;
    int scan;
    int start = -1;

    public List<byte[]> Push(ReadOnlySpan<byte> data)
    {
        var done = new List<byte[]>();
        if (len + data.Length > buf.Length) Array.Resize(ref buf, Math.Max(buf.Length * 2, len + data.Length));
        data.CopyTo(buf.AsSpan(len));
        len += data.Length;
        var i = scan;
        while (i + 3 < len)
        {
            if (buf[i] == 0 && buf[i + 1] == 0 && buf[i + 2] == 1 && (buf[i + 3] & 0x1F) == 9)
            {
                var at = i > 0 && buf[i - 1] == 0 && (start < 0 || i - 1 > start) ? i - 1 : i;
                if (start >= 0) done.Add(buf.AsSpan(start, at - start).ToArray());
                start = at;
                i += 4;
            }
            else i++;
        }
        scan = i;
        var keep = start >= 0 ? start : Math.Max(0, len - 4);
        if (keep > 0)
        {
            Buffer.BlockCopy(buf, keep, buf, 0, len - keep);
            len -= keep;
            scan -= keep;
            if (start >= 0) start = 0;
            if (scan < 0) scan = 0;
        }
        return done;
    }

    public static List<int> NalTypes(ReadOnlySpan<byte> au)
    {
        var types = new List<int>();
        for (var i = 0; i + 3 < au.Length; i++)
            if (au[i] == 0 && au[i + 1] == 0 && au[i + 2] == 1)
            {
                types.Add(au[i + 3] & 0x1F);
                i += 3;
            }
        return types;
    }

    public static bool IsKey(ReadOnlySpan<byte> au) => NalTypes(au).Contains(5);
}

public sealed class VideoOptions
{
    public string Display { get; set; } = ":2";
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    public int Kbps { get; set; } = 4000;
    public int Gop { get; set; } = 30;
    public double Tick { get; set; } = 0.3;
    public double Live { get; set; } = 0.1;
    public double Grace { get; set; } = 4;
    public double Startup { get; set; } = 4;
    public double Retry { get; set; } = 2;
    public double NvencRetry { get; set; } = 600;
    public int Cap { get; set; } = 10;

    public static VideoOptions From(IReadOnlyDictionary<string, string> env)
    {
        int Num(string k, int d, int lo, int hi) => int.TryParse(env.GetValueOrDefault(k), out var n) ? Math.Clamp(n, lo, hi) : d;
        return new VideoOptions
        {
            Height = Num("ACTIVITY_STREAM_HEIGHT", 720, 360, 1080) >= 1000 ? 1080 : 720,
            Fps = Num("ACTIVITY_STREAM_FPS", 30, 10, 60),
            Kbps = Num("ACTIVITY_STREAM_KBPS", 4000, 500, 12000),
        };
    }
}

public static class VideoArgs
{
    public static List<string> Ffmpeg(string display, bool nvenc, VideoOptions o)
    {
        var w = o.Height * 16 / 9;
        var rate = o.Kbps + "k";
        List<string> args =
        [
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "x11grab", "-draw_mouse", "1", "-framerate", o.Fps.ToString(), "-i", display,
            "-vf", Py.F("scale=%d:%d:force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p", w, o.Height),
            "-an",
        ];
        if (nvenc)
            args.AddRange(["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "ll", "-zerolatency", "1", "-rc", "cbr", "-b:v", rate, "-maxrate", rate, "-bufsize", (o.Kbps / 2) + "k", "-profile:v", "baseline", "-bf", "0", "-g", o.Gop.ToString(), "-forced-idr", "1"]);
        else
            args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-profile:v", "baseline", "-b:v", rate, "-maxrate", rate, "-bufsize", (o.Kbps / 2) + "k", "-bf", "0", "-g", o.Gop.ToString(), "-x264-params", "scenecut=0"]);
        args.AddRange(["-bsf:v", "h264_metadata=aud=insert", "-flush_packets", "1", "-f", "h264", "pipe:1"]);
        return args;
    }
}

public interface IEncoderRun
{
    Stream Output { get; }

    Task Done { get; }

    Task Stop();
}

public interface IEncoderHost
{
    Task<IEncoderRun> Start(IReadOnlyList<string> ffmpeg, bool gpu);
}

public sealed class SandboxEncoder(Platform platform, string display, string xauth) : IEncoderHost
{
    public const string Unit = "cinder-vstream";
    public const string DefaultXauth = "/run/cinder-x/auth2";
    public const int MaxSeconds = 6 * 3600;

    public static List<string> Line(IReadOnlyList<string> ffmpeg, bool gpu, string display, string xauth) =>
    [
        "sudo", "-n", "systemd-run", "--quiet", "--collect", "--pipe", "--wait", "--expand-environment=no", "--unit=" + Unit,
        "-p", "RuntimeMaxSec=" + MaxSeconds, .. SandboxHost.Props(gpu), "--",
        "/usr/bin/env", "DISPLAY=" + display, "XAUTHORITY=" + (xauth.Length > 0 ? xauth : DefaultXauth), .. ffmpeg,
    ];

    static List<string> StopLine() => ["sudo", "-n", "systemctl", "stop", Unit];

    async Task Quiet()
    {
        try
        {
            await platform.Processes.Run(StopLine(), 10, env: ShellRunner.Env);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
        }
    }

    public async Task<IEncoderRun> Start(IReadOnlyList<string> ffmpeg, bool gpu)
    {
        await Quiet();
        var argv = Line(ffmpeg, gpu, display, xauth);
        var info = new ProcessStartInfo(argv[0]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in argv.Skip(1)) info.ArgumentList.Add(a);
        info.Environment.Clear();
        foreach (var kv in ShellRunner.Env) info.Environment[kv.Key] = kv.Value;
        var p = Process.Start(info) ?? throw new RuntimeError("couldn't start the encoder");
        p.StandardInput.Close();
        return new Run(p, Quiet, line => platform.Out.Print("vstream: " + line));
    }

    sealed class Run : IEncoderRun
    {
        readonly Process p;
        readonly Func<Task> stop;

        public Run(Process p, Func<Task> stop, Action<string> log)
        {
            this.p = p;
            this.stop = stop;
            Output = p.StandardOutput.BaseStream;
            _ = Task.Run(async () =>
            {
                try
                {
                    var n = 0;
                    while (await p.StandardError.ReadLineAsync() is { } line)
                        if (n++ < 6) log(line.Length > 200 ? line[..200] : line);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                }
            });
            Done = p.WaitForExitAsync();
        }

        public Stream Output { get; }

        public Task Done { get; }

        public async Task Stop()
        {
            await stop();
            try
            {
                if (!p.HasExited) p.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
            await Task.WhenAny(Done, Task.Delay(3000));
        }
    }
}

public sealed record VMsg(bool Binary, byte[] Data);

public sealed class VSub
{
    public Channel<VMsg> Q { get; } = Channel.CreateBounded<VMsg>(new BoundedChannelOptions(120) { SingleReader = false, SingleWriter = false });
    public bool WaitKey { get; set; } = true;
    public bool Dead { get; set; }

    public void Clear()
    {
        while (Q.Reader.TryRead(out _)) { }
    }
}

public sealed class VideoBus : IDisposable
{
    readonly IEncoderHost host;
    readonly Func<Task<string>> peek;
    readonly VideoOptions opt;
    readonly Action<string> log;
    readonly object gate = new();
    readonly List<VSub> subs = [];
    readonly List<(byte[] Au, bool Key)> gop = [];
    readonly List<(long Seq, byte[] Au, bool Key)> pending = [];
    CancellationTokenSource? runCts;
    CancellationTokenSource? graceCts;
    Task? runTask;
    string state = "starting";
    long seq;
    long nvencBadAt = -1;
    bool waitKey = true;
    Active? active;

    sealed class Active(IEncoderRun run, bool nvenc)
    {
        public IEncoderRun Run { get; } = run;
        public bool Nvenc { get; } = nvenc;
        public Stopwatch Age { get; } = Stopwatch.StartNew();
        public int Frames;
        public bool Ended;
    }

    public VideoBus(IEncoderHost host, Func<Task<string>> peek, VideoOptions? options = null, Action<string>? log = null)
    {
        this.host = host;
        this.peek = peek;
        opt = options ?? new VideoOptions();
        this.log = log ?? (_ => { });
    }

    public int Viewers
    {
        get { lock (gate) return subs.Count; }
    }

    public bool Running
    {
        get { lock (gate) return runTask is { IsCompleted: false }; }
    }

    public string State
    {
        get { lock (gate) return state; }
    }

    public bool EncoderUp => active is { Ended: false };

    public int Starts { get; private set; }

    public bool UsingNvenc => active?.Nvenc ?? false;

    public VSub? Join()
    {
        lock (gate)
        {
            if (subs.Count >= opt.Cap) return null;
            var v = new VSub();
            subs.Add(v);
            graceCts?.Cancel();
            graceCts = null;
            v.Q.Writer.TryWrite(Text(state));
            if (state == "live" && gop.Count > 0)
            {
                foreach (var (au, key) in gop) v.Q.Writer.TryWrite(Frame(au, key));
                v.WaitKey = false;
            }
            if (runTask == null || runTask.IsCompleted)
            {
                runCts = new CancellationTokenSource();
                var token = runCts.Token;
                runTask = Task.Run(() => Run(token));
            }
            return v;
        }
    }

    public void Leave(VSub v)
    {
        lock (gate)
        {
            v.Dead = true;
            v.Q.Writer.TryComplete();
            subs.Remove(v);
            if (subs.Count > 0 || runCts == null) return;
            graceCts?.Cancel();
            graceCts = new CancellationTokenSource();
            var g = graceCts.Token;
            var run = runCts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(opt.Grace), g);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                lock (gate)
                {
                    if (subs.Count > 0 || g.IsCancellationRequested) return;
                    run.Cancel();
                }
            });
        }
    }

    static VMsg Text(string s) => new(false, Encoding.UTF8.GetBytes("{\"state\":\"" + s + "\"}"));

    static VMsg Frame(byte[] au, bool key)
    {
        var data = new byte[au.Length + 1];
        data[0] = (byte)(key ? 1 : 0);
        Buffer.BlockCopy(au, 0, data, 1, au.Length);
        return new VMsg(true, data);
    }

    void Broadcast(VMsg m, bool clear = false)
    {
        foreach (var v in subs)
        {
            if (clear) v.Clear();
            v.Q.Writer.TryWrite(m);
        }
    }

    void SetState(string s)
    {
        lock (gate)
        {
            if (s == state) return;
            state = s;
            if (s != "live")
            {
                gop.Clear();
                pending.Clear();
                waitKey = true;
                foreach (var v in subs) v.WaitKey = true;
            }
            Broadcast(Text(s), clear: s != "live");
        }
    }

    void Receive(Active a, byte[] au)
    {
        lock (gate)
        {
            a.Frames++;
            if (state != "live") return;
            var key = AuSplitter.IsKey(au);
            if (waitKey && !key) return;
            if (key) waitKey = false;
            pending.Add((++seq, au, key));
        }
    }

    void Release(long upTo)
    {
        lock (gate)
        {
            if (state != "live") return;
            var n = 0;
            foreach (var (s, au, key) in pending)
            {
                if (s > upTo) break;
                n++;
                if (key) gop.Clear();
                if (gop.Count == 0 && !key) continue;
                gop.Add((au, key));
                var m = Frame(au, key);
                foreach (var v in subs)
                {
                    if (v.WaitKey && !key) continue;
                    if (key) v.WaitKey = false;
                    if (!v.Q.Writer.TryWrite(m))
                    {
                        v.Clear();
                        v.WaitKey = true;
                    }
                }
            }
            pending.RemoveRange(0, n);
        }
    }

    async Task Read(Active a, CancellationToken ct)
    {
        var split = new AuSplitter();
        var chunk = new byte[1 << 16];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await a.Run.Output.ReadAsync(chunk, ct);
                if (n <= 0) break;
                foreach (var au in split.Push(chunk.AsSpan(0, n))) Receive(a, au);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        a.Ended = true;
    }

    bool NvencOk() => nvencBadAt < 0 || Environment.TickCount64 - nvencBadAt > opt.NvencRetry * 1000;

    async Task StartEncoder(CancellationToken ct)
    {
        var nv = NvencOk();
        var argv = VideoArgs.Ffmpeg(opt.Display, nv, opt);
        var run = await host.Start(argv, nv);
        var a = new Active(run, nv);
        lock (gate) active = a;
        Starts++;
        waitKey = true;
        _ = Read(a, ct);
    }

    async Task StopEncoder()
    {
        Active? a;
        lock (gate)
        {
            a = active;
            active = null;
            pending.Clear();
            gop.Clear();
            waitKey = true;
        }
        if (a == null) return;
        try
        {
            await a.Run.Stop();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log("encoder stop failed: " + e.Message);
        }
    }

    async Task Run(CancellationToken ct)
    {
        var fails = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long before;
                lock (gate) before = seq;
                string s;
                try
                {
                    s = await peek();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    s = "hidden";
                }
                SetState(s);
                if (s == "locked" || s == "off")
                {
                    await StopEncoder();
                    fails = 0;
                }
                else
                {
                    Active? a;
                    lock (gate) a = active;
                    if (a != null && a.Ended)
                    {
                        var bad = a.Frames == 0;
                        await StopEncoder();
                        if (bad)
                        {
                            fails++;
                            if (a.Nvenc)
                            {
                                nvencBadAt = Environment.TickCount64;
                                log("nvenc gave nothing, using libx264");
                            }
                        }
                        a = null;
                        if (fails >= 4)
                        {
                            SetState("error");
                            await Task.Delay(TimeSpan.FromSeconds(opt.Retry * 3), ct);
                            fails = 0;
                            continue;
                        }
                        if (bad) await Task.Delay(TimeSpan.FromSeconds(opt.Retry), ct);
                    }
                    else if (a != null && a.Frames == 0 && a.Age.Elapsed.TotalSeconds > opt.Startup)
                    {
                        if (a.Nvenc)
                        {
                            nvencBadAt = Environment.TickCount64;
                            log("nvenc is silent, using libx264");
                        }
                        fails++;
                        await StopEncoder();
                        a = null;
                    }
                    if (a == null && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            await StartEncoder(ct);
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            log("encoder start failed: " + e.Message);
                            fails++;
                            await Task.Delay(TimeSpan.FromSeconds(opt.Retry), ct);
                        }
                    }
                    else if (s == "live") Release(before);
                }
                await Task.Delay(TimeSpan.FromSeconds(s == "live" && EncoderUp ? opt.Live : opt.Tick), ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await StopEncoder();
            lock (gate)
            {
                state = "starting";
                gop.Clear();
                pending.Clear();
                foreach (var v in subs.ToList()) v.Q.Writer.TryComplete();
            }
        }
    }

    public void Dispose()
    {
        runCts?.Cancel();
        runTask?.Wait(TimeSpan.FromSeconds(5));
    }
}
