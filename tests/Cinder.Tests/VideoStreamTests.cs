using System.IO.Pipelines;
using Cinder.Core;
using Cinder.Web;

namespace Cinder.Tests;

public sealed class VideoStreamTests
{
    public static byte[] Au(bool key, byte tag)
    {
        List<byte> b = [0, 0, 0, 1, 0x09, 0xF0];
        if (key) b.AddRange([0, 0, 0, 1, 0x67, 0x42, 0xE0, 0x1F, 0, 0, 0, 1, 0x68, 0xCE, 0x3C, 0x80, 0, 0, 1, 0x65, 0x88, tag, tag, tag]);
        else b.AddRange([0, 0, 1, 0x41, 0x9A, tag, tag]);
        return [.. b];
    }

    public sealed class Run : IEncoderRun
    {
        readonly Pipe pipe = new();
        public Run() => Output = pipe.Reader.AsStream();
        public Stream Output { get; }
        public Task Done => Task.CompletedTask;
        public bool Stopped;
        public Task Stop()
        {
            Stopped = true;
            pipe.Writer.Complete();
            return Task.CompletedTask;
        }
        public void Write(byte[] data)
        {
            pipe.Writer.WriteAsync(data).AsTask().GetAwaiter().GetResult();
        }
        public void End() => pipe.Writer.Complete();
    }

    public sealed class Host : IEncoderHost
    {
        public readonly List<(IReadOnlyList<string> Argv, bool Gpu)> Calls = [];
        public readonly List<Run> Runs = [];
        public Func<bool, bool> Dies = _ => false;

        public Task<IEncoderRun> Start(IReadOnlyList<string> ffmpeg, bool gpu)
        {
            var r = new Run();
            lock (Calls)
            {
                Calls.Add((ffmpeg, gpu));
                Runs.Add(r);
            }
            if (Dies(gpu)) r.End();
            return Task.FromResult<IEncoderRun>(r);
        }

        public Run Last
        {
            get { lock (Calls) return Runs[^1]; }
        }
    }

    static VideoOptions Fast() => new() { Tick = 0.02, Live = 0.02, Grace = 0.1, Startup = 0.3, Retry = 0.02, NvencRetry = 600 };

    static async Task Until(Func<bool> ok, int ms = 4000)
    {
        var end = Environment.TickCount64 + ms;
        while (!ok() && Environment.TickCount64 < end) await Task.Delay(10);
        Assert.True(ok(), "timed out");
    }

    static async Task<List<VMsg>> Drain(VSub v, int wait = 150)
    {
        await Task.Delay(wait);
        var got = new List<VMsg>();
        while (v.Q.Reader.TryRead(out var m)) got.Add(m);
        return got;
    }

    [Fact]
    public void Splitter_cuts_frames_even_when_start_codes_straddle_reads()
    {
        var frames = new[] { Au(true, 1), Au(false, 2), Au(false, 3), Au(true, 4) };
        var stream = new List<byte> { 7, 7, 7 };
        foreach (var f in frames) stream.AddRange(f);
        stream.AddRange(Au(false, 9));
        foreach (var size in new[] { 1, 2, 3, 5, 4096 })
        {
            var split = new AuSplitter();
            var got = new List<byte[]>();
            for (var i = 0; i < stream.Count; i += size) got.AddRange(split.Push(stream.Skip(i).Take(size).ToArray()));
            Assert.Equal(4, got.Count);
            for (var i = 0; i < 4; i++) Assert.Equal(frames[i], got[i]);
        }
        Assert.True(AuSplitter.IsKey(frames[0]));
        Assert.False(AuSplitter.IsKey(frames[1]));
        Assert.Equal([9, 7, 8, 5], AuSplitter.NalTypes(frames[0]));
    }

    [Fact]
    public void Nvenc_and_fallback_arguments_are_low_latency()
    {
        var o = new VideoOptions { Display = ":2" };
        var nv = VideoArgs.Ffmpeg(":2", true, o);
        Assert.Equal("ffmpeg", nv[0]);
        Assert.Contains("h264_nvenc", nv);
        foreach (var flag in new[] { "p1", "ll", "cbr", "4000k", "baseline" }) Assert.Contains(flag, nv);
        Assert.Equal("0", nv[nv.IndexOf("-bf") + 1]);
        Assert.Equal("1", nv[nv.IndexOf("-zerolatency") + 1]);
        Assert.Equal("30", nv[nv.IndexOf("-g") + 1]);
        Assert.Equal(":2", nv[nv.IndexOf("-i") + 1]);
        Assert.Contains("x11grab", nv);
        Assert.Equal("pipe:1", nv[^1]);
        Assert.Contains("scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p", nv);
        Assert.Contains("h264_metadata=aud=insert", nv);
        var x = VideoArgs.Ffmpeg(":2", false, o);
        Assert.Contains("libx264", x);
        Assert.Contains("ultrafast", x);
        Assert.Contains("zerolatency", x);
        Assert.DoesNotContain("h264_nvenc", x);
        Assert.Equal("0", x[x.IndexOf("-bf") + 1]);
        Assert.Contains("scale=1920:1080:force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p", VideoArgs.Ffmpeg(":2", true, new VideoOptions { Height = 1080 }));
        Assert.Equal(1080, VideoOptions.From(new Dictionary<string, string> { ["ACTIVITY_STREAM_HEIGHT"] = "1080" }).Height);
        Assert.Equal(720, VideoOptions.From(new Dictionary<string, string> { ["ACTIVITY_STREAM_HEIGHT"] = "bogus" }).Height);
    }

    [Fact]
    public void Encoder_runs_as_its_own_unit_with_the_gpu_open_and_a_pipe()
    {
        var line = SandboxEncoder.Line(["ffmpeg", "-i", ":2"], true, ":2", "");
        Assert.Equal(["sudo", "-n", "systemd-run"], line.Take(3));
        Assert.Contains("--pipe", line);
        Assert.Contains("--unit=cinder-vstream", line);
        Assert.Contains("User=cinder", line);
        Assert.Contains("InaccessiblePaths=" + SandboxHost.GameBlock, line);
        Assert.DoesNotContain("InaccessiblePaths=" + Shell.Gpu, line);
        var env = line.IndexOf("/usr/bin/env");
        Assert.Equal(["DISPLAY=:2", "XAUTHORITY=/run/cinder-x/auth2", "ffmpeg"], line.Skip(env + 1).Take(3));
        Assert.Contains("InaccessiblePaths=" + Shell.Gpu, SandboxEncoder.Line(["ffmpeg"], false, ":2", "/x").Select(s => s));
        Assert.Contains("XAUTHORITY=/x", SandboxEncoder.Line(["ffmpeg"], false, ":2", "/x"));
    }

    [Fact]
    public async Task One_encoder_serves_every_viewer_and_stops_after_the_last_leaves()
    {
        var host = new Host();
        using var bus = new VideoBus(host, () => Task.FromResult("live"), Fast());
        var a = bus.Join()!;
        var b = bus.Join()!;
        var c = bus.Join()!;
        await Until(() => host.Calls.Count == 1);
        await Until(() => bus.EncoderUp);
        host.Last.Write([.. Au(true, 1), .. Au(false, 2), .. Au(false, 3)]);
        await Until(() => a.Q.Reader.Count >= 3 && b.Q.Reader.Count >= 3 && c.Q.Reader.Count >= 3);
        Assert.Single(host.Calls);
        Assert.Equal(3, bus.Viewers);
        var got = await Drain(a);
        var frames = got.Where(m => m.Binary).ToList();
        Assert.Equal([1, 0], frames.Take(2).Select(m => (int)m.Data[0]));
        Assert.Contains(got, m => !m.Binary && System.Text.Encoding.UTF8.GetString(m.Data).Contains("live"));
        var late = bus.Join()!;
        Assert.Single(host.Calls);
        var burst = await Drain(late, 30);
        Assert.Equal(1, burst.First(m => m.Binary).Data[0]);
        foreach (var v in new[] { a, b, c, late }) bus.Leave(v);
        await Until(() => !bus.Running);
        Assert.True(host.Runs[0].Stopped);
        Assert.Single(host.Calls);
        var again = bus.Join()!;
        await Until(() => host.Calls.Count == 2);
        bus.Leave(again);
    }

    [Fact]
    public async Task Hidden_screen_sends_no_frames_and_waits_for_a_fresh_keyframe()
    {
        var host = new Host();
        var verdict = "hidden";
        using var bus = new VideoBus(host, () => Task.FromResult(verdict), Fast());
        var v = bus.Join()!;
        await Until(() => bus.EncoderUp);
        host.Last.Write([.. Au(true, 1), .. Au(false, 2), .. Au(false, 3)]);
        var got = await Drain(v, 250);
        Assert.DoesNotContain(got, m => m.Binary);
        Assert.Contains(got, m => !m.Binary && System.Text.Encoding.UTF8.GetString(m.Data).Contains("hidden"));
        verdict = "live";
        await Until(() => bus.State == "live");
        host.Last.Write([.. Au(false, 4), .. Au(false, 5)]);
        Assert.DoesNotContain(await Drain(v, 150), m => m.Binary);
        host.Last.Write([.. Au(true, 6), .. Au(false, 7), .. Au(false, 8)]);
        await Until(() => v.Q.Reader.Count >= 2);
        var frames = (await Drain(v, 100)).Where(m => m.Binary).ToList();
        Assert.Equal(1, frames[0].Data[0]);
        Assert.Contains(frames[0].Data.Skip(1).ToArray(), x => x == 6);
        bus.Leave(v);
    }

    [Fact]
    public async Task A_frame_taken_before_a_blocked_scan_never_reaches_a_viewer()
    {
        var host = new Host();
        var calls = 0;
        var release = new TaskCompletionSource<string>();
        using var bus = new VideoBus(host, () =>
        {
            calls++;
            return calls == 1 ? Task.FromResult("live") : calls == 2 ? release.Task : Task.FromResult("hidden");
        }, Fast());
        var v = bus.Join()!;
        await Until(() => bus.EncoderUp && bus.State == "live");
        await Until(() => calls >= 2);
        host.Last.Write([.. Au(true, 1), .. Au(false, 2)]);
        await Task.Delay(100);
        release.SetResult("hidden");
        var got = await Drain(v, 300);
        Assert.DoesNotContain(got, m => m.Binary);
        Assert.Equal("hidden", bus.State);
        bus.Leave(v);
    }

    [Fact]
    public async Task Locked_or_off_screen_stops_the_encoder()
    {
        var host = new Host();
        var verdict = "live";
        using var bus = new VideoBus(host, () => Task.FromResult(verdict), Fast());
        var v = bus.Join()!;
        await Until(() => bus.EncoderUp);
        verdict = "locked";
        await Until(() => host.Runs[0].Stopped);
        Assert.False(bus.EncoderUp);
        Assert.Equal("locked", bus.State);
        bus.Leave(v);
    }

    [Fact]
    public async Task Falls_back_to_software_when_nvenc_gives_nothing()
    {
        var host = new Host { Dies = gpu => gpu };
        using var bus = new VideoBus(host, () => Task.FromResult("live"), Fast());
        var v = bus.Join()!;
        await Until(() => host.Calls.Count >= 2);
        Assert.Contains("h264_nvenc", host.Calls[0].Argv);
        Assert.True(host.Calls[0].Gpu);
        Assert.Contains("libx264", host.Calls[1].Argv);
        Assert.DoesNotContain("h264_nvenc", host.Calls[1].Argv);
        await Until(() => bus.EncoderUp);
        host.Last.Write([.. Au(true, 1), .. Au(false, 2), .. Au(false, 3)]);
        await Until(() => v.Q.Reader.Count >= 3);
        Assert.Equal(2, host.Calls.Count);
        bus.Leave(v);
    }

    [Fact]
    public async Task Viewer_cap_is_enforced()
    {
        var host = new Host();
        var o = Fast();
        o.Cap = 2;
        using var bus = new VideoBus(host, () => Task.FromResult("live"), o);
        var a = bus.Join();
        var b = bus.Join();
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Null(bus.Join());
        bus.Leave(a!);
        bus.Leave(b!);
        await Until(() => !bus.Running);
    }
}
