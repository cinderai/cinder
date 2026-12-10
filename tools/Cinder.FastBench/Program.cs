using System.Diagnostics;
using Cinder.Core;

var mode = args.Length > 0 ? args[0] : "capture";
var display = args.Length > 1 ? args[1] : ":2";
var xauth = args.Length > 2 ? args[2] : "";
var seconds = args.Length > 3 ? double.Parse(args[3]) : 10;
var fps = args.Length > 4 ? int.Parse(args[4]) : 15;
var width = args.Length > 5 ? int.Parse(args[5]) : 640;
var clock = SystemClock.Instance;
var desktop = new DesktopRunner(display, xauth);

static double Pct(List<double> v, double p)
{
    if (v.Count == 0) return 0;
    var s = v.OrderBy(x => x).ToList();
    return s[Math.Clamp((int)Math.Ceiling(p * s.Count) - 1, 0, s.Count - 1)];
}

if (mode == "capture")
{
    var height = width * 9 / 16 / 2 * 2;
    var buffer = new FrameBuffer(clock.Monotonic, fps);
    var feed = new FrameFeed(buffer, f => new FfmpegSource(desktop, width, height, f), clock, null, 20, fps);
    var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
    var wall = Stopwatch.StartNew();
    using var lease = feed.Acquire();
    var ages = new List<double>();
    var end = clock.Monotonic() + seconds;
    while (clock.Monotonic() < end)
    {
        await Task.Delay(50);
        var f = buffer.Latest();
        if (f != null) ages.Add(buffer.AgeOf(f) * 1000);
    }
    var cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalSeconds / wall.Elapsed.TotalSeconds * 100;
    var h = feed.Health();
    Console.WriteLine($"capture {width}x{height} target {fps} fps: got {buffer.Total} frames in {wall.Elapsed.TotalSeconds:0.0}s = {buffer.Total / wall.Elapsed.TotalSeconds:0.0} fps, dropped {h.Dropped}, age p50 {Pct(ages, 0.5):0} ms p95 {Pct(ages, 0.95):0} ms max {ages.DefaultIfEmpty(0).Max():0} ms, bot-side cpu {cpu:0.0}% of one core, last error '{feed.LastError}'");
    var frame = buffer.Latest();
    if (frame != null)
    {
        var sw = Stopwatch.StartNew();
        byte[] jpeg = [];
        for (var i = 0; i < 20; i++) jpeg = Jpeg.Of(frame, 704);
        Console.WriteLine($"jpeg encode {sw.Elapsed.TotalMilliseconds / 20:0.0} ms, {jpeg.Length / 1024} KB");
        sw.Restart();
        for (var i = 0; i < 200; i++) Hash.Dhash(frame);
        Console.WriteLine($"dhash {sw.Elapsed.TotalMilliseconds / 200:0.00} ms");
        var prev = buffer.Prior() ?? frame;
        sw.Restart();
        for (var i = 0; i < 100; i++) Diff.Between(prev, frame);
        Console.WriteLine($"diff {sw.Elapsed.TotalMilliseconds / 100:0.00} ms");
        var defs = new[]
        {
            new TriggerDef { Type = "color", Roi = [0.2, 0.2, 0.8, 0.8], Lo = [200, 0, 0], Hi = [255, 90, 90] },
            new TriggerDef { Type = "blob", Roi = [0.1, 0.2, 0.9, 0.8], Lo = [200, 0, 0], Hi = [255, 90, 90], Min = 0.001 },
            new TriggerDef { Type = "bar", Roi = [0.04, 0.92, 0.3, 0.96], Lo = [0, 160, 0], Hi = [90, 255, 90], Below = 0.3 },
            new TriggerDef { Type = "motion", Roi = [0.2, 0.2, 0.8, 0.8], Min = 0.04 },
            new TriggerDef { Type = "bright", Roi = [0.4, 0.4, 0.6, 0.6], Above = 100 },
        };
        sw.Restart();
        for (var i = 0; i < 100; i++)
            foreach (var d in defs) Triggers.Eval(d, frame, prev);
        Console.WriteLine($"5 triggers on one frame {sw.Elapsed.TotalMilliseconds / 100:0.00} ms");
    }
    return;
}

if (mode == "latency")
{
    var height = width * 9 / 16 / 2 * 2;
    var buffer = new FrameBuffer(clock.Monotonic, fps);
    var feed = new FrameFeed(buffer, f => new FfmpegSource(desktop, width, height, f), clock, null, 20, fps);
    var profile = GameProfiles.Parse("""
        {"name":"bench","title":".","hz":60,"max_actions_per_sec":30,"stale_ms":1000,"react_ms":[0,0],"start_mode":"play",
         "triggers":{"red":{"type":"color","roi":[0,0,1,1],"lo":[200,0,0],"hi":[255,90,90],"min":0.9}},
         "modes":{"play":[{"when":["red"],"do":[{"do":"tap","key":"x","hold_ms":[20,20]}]}]}}
        """);
    using var input = new XdoInput(desktop);
    using var lease = feed.Acquire();
    var runner = new ReflexRunner(profile, () =>
    {
        var f = buffer.Latest();
        return new ReflexView(f, buffer.Prior(), f == null ? 0 : buffer.AgeOf(f));
    }, () => ("bench", 0), input);
    var info = new ProcessStartInfo("xev") { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var a in new[] { "-root", "-event", "keyboard" }) info.ArgumentList.Add(a);
    foreach (var kv in desktop.Env()) info.Environment[kv.Key] = kv.Value;
    using var xev = Process.Start(info)!;
    var pressAt = new System.Collections.Concurrent.ConcurrentQueue<double>();
    _ = Task.Run(async () =>
    {
        string? line;
        while ((line = await xev.StandardOutput.ReadLineAsync()) != null)
            if (line.StartsWith("KeyPress")) pressAt.Enqueue(clock.Monotonic());
    });
    using var cts = new CancellationTokenSource();
    var run = Task.Run(() => runner.Run(clock, cts.Token));
    await Task.Delay(1500);
    var results = new List<double>();
    var missed = 0;
    async Task Paint(string color)
    {
        var p = Process.Start(new ProcessStartInfo("xsetroot", ["-solid", color]) { UseShellExecute = false, Environment = { ["DISPLAY"] = display } })!;
        await p.WaitForExitAsync();
    }
    await Paint("#101010");
    await Task.Delay(500);
    while (pressAt.TryDequeue(out _)) { }
    var trials = (int)seconds;
    for (var i = 0; i < trials; i++)
    {
        await Paint("#101010");
        await Task.Delay(400);
        while (pressAt.TryDequeue(out _)) { }
        await Paint("#ff1414");
        var t0 = clock.Monotonic();
        var deadline = t0 + 2;
        double got = 0;
        while (clock.Monotonic() < deadline)
        {
            if (pressAt.TryDequeue(out var t))
            {
                got = t;
                break;
            }
            await Task.Delay(1);
        }
        if (got > 0) results.Add((got - t0) * 1000);
        else missed++;
    }
    cts.Cancel();
    await run;
    var st = runner.Stats();
    Console.WriteLine($"latency colour change to key seen by X ({fps} fps capture, {st.Hz} Hz reflex, tick p95 {st.TickP95Ms} ms): n={results.Count} missed={missed} p50 {Pct(results, 0.5):0} ms p95 {Pct(results, 0.95):0} ms min {results.DefaultIfEmpty(0).Min():0} max {results.DefaultIfEmpty(0).Max():0}, xdotool restarts {input.Restarts}");
    xev.Kill();
    return;
}
Console.WriteLine("modes: capture <display> <xauth> <seconds> <fps> <width> | latency <display> <xauth> <trials> <fps> <width>");
