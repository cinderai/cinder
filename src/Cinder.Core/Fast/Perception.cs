using System.Runtime.InteropServices;
using SkiaSharp;

namespace Cinder.Core;

public static class Jpeg
{
    public static byte[] Of(Frame f, int edge = 704, int quality = 72)
    {
        var rgba = new byte[f.W * f.H * 4];
        for (int i = 0, j = 0; i < f.Rgb.Length; i += 3, j += 4)
        {
            rgba[j] = f.Rgb[i];
            rgba[j + 1] = f.Rgb[i + 1];
            rgba[j + 2] = f.Rgb[i + 2];
            rgba[j + 3] = 255;
        }
        using var bmp = new SKBitmap(f.W, f.H, SKColorType.Rgba8888, SKAlphaType.Opaque);
        Marshal.Copy(rgba, 0, bmp.GetPixels(), rgba.Length);
        var longest = Math.Max(f.W, f.H);
        SKBitmap shown = bmp;
        if (longest > edge)
        {
            var k = (double)edge / longest;
            shown = bmp.Resize(new SKImageInfo(Math.Max(1, (int)(f.W * k)), Math.Max(1, (int)(f.H * k))), new SKSamplingOptions(SKFilterMode.Linear)) ?? bmp;
        }
        try
        {
            using var img = SKImage.FromBitmap(shown);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(shown, bmp)) shown.Dispose();
        }
    }
}

public sealed class Ocr(Func<Roi, Task<byte[]>> grab, Func<byte[], Task<string>> tsv, IClock clock)
{
    const double KeepS = 30;
    const int SameBits = 2;
    readonly Dictionary<string, (ulong Hash, double At, string Text)> cache = [];

    public long Hits { get; private set; }
    public long Runs { get; private set; }

    public async Task<string> Read(Roi roi, Frame live)
    {
        var key = $"{roi.X0:0.000},{roi.Y0:0.000},{roi.X1:0.000},{roi.Y1:0.000}";
        var h = Hash.Dhash(live, roi);
        var now = clock.Monotonic();
        if (cache.TryGetValue(key, out var hit) && now - hit.At <= KeepS && Hash.Distance(h, hit.Hash) <= SameBits)
        {
            Hits++;
            return hit.Text;
        }
        Runs++;
        var png = await grab(roi);
        var lines = Desktop.ParseTsv(await tsv(png));
        var text = string.Join(" / ", lines.Take(12).Select(l => Desktop.Short(l.Str("text"), 60)));
        cache[key] = (h, now, text);
        return text;
    }
}

public sealed class PerceptionOptions
{
    public double StaleS { get; set; } = 1.5;
    public int DedupeBits { get; set; } = 6;
    public double KeepS { get; set; } = 20;
    public int Edge { get; set; } = 704;
    public double VisionWaitS { get; set; } = 12;
}

public sealed record Seen(string Text, bool Fresh, double AgeS, bool Described);

public sealed class Perception(FrameFeed feed, VisionQueue vision, Ocr? ocr, Func<Task<IReadOnlyList<string>>> titles, Func<Task<string>> focused, IClock clock, PerceptionOptions? options = null)
{
    readonly PerceptionOptions opt = options ?? new();
    ulong lastHash;
    double lastAt = double.NegativeInfinity;
    string lastText = "";
    Frame? reported;

    public PerceptionOptions Options => opt;
    public FrameFeed Feed => feed;
    public VisionQueue Vision => vision;
    public Ocr? Text => ocr;

    public async Task<Seen> Look(bool forceVision = false, IReadOnlyList<Roi>? rois = null, string before = "", Prio prio = Prio.High)
    {
        var frame = feed.Latest(opt.StaleS);
        if (frame == null)
        {
            var why = feed.Buffer.Blocked.Length > 0 ? "capture is paused: " + feed.Buffer.Blocked : "no fresh picture of the screen yet";
            return new Seen("screen: " + why, false, -1, false);
        }
        var age = feed.Buffer.AgeOf(frame);
        var lines = new List<string> { Py.F("frame %d, %.1f s old, %dx%d", frame.Id, age, frame.W, frame.H) };
        var focus = await focused();
        var open = await titles();
        lines.Add("focused window: " + (focus.Length > 0 ? Desktop.Short(focus, 50) : "none"));
        if (open.Count > 0) lines.Add("windows: " + string.Join(" | ", open.Take(6).Select(t => Desktop.Short(t, 40))));
        if (reported != null && reported.W == frame.W)
        {
            var c = Diff.Between(reported, frame);
            lines.Add(c.Fraction < 0.01 ? Py.F("nothing moved in the %.1f s since I last looked", frame.Ts - reported.Ts) : Py.F("%d%% of the screen changed since %.1f s ago, mostly %s", (long)Math.Round(c.Fraction * 100), frame.Ts - reported.Ts, c.Where));
        }
        reported = frame;
        var read = 0;
        if (ocr != null && rois != null)
            foreach (var roi in rois)
            {
                var text = await ocr.Read(roi, frame);
                if (text.Length > 0)
                {
                    lines.Add("text on screen: " + text);
                    read += text.Length;
                }
            }
        var h = Hash.Dhash(frame);
        var now = clock.Monotonic();
        var same = lastText.Length > 0 && Hash.Distance(h, lastHash) <= opt.DedupeBits && now - lastAt <= opt.KeepS;
        var described = false;
        if (same && !forceVision) lines.Add(Py.F("scene (same picture as %.1f s ago): %s", now - lastAt, lastText));
        else if (read < 20 || forceVision || !same)
        {
            var jpeg = Jpeg.Of(frame, opt.Edge);
            var job = vision.Submit(jpeg, before, "look", prio, frame.Ts, opt.StaleS + opt.VisionWaitS);
            VisionOut? got = null;
            try
            {
                got = await clock.WaitFor(async ct => await job.WaitAsync(ct), opt.VisionWaitS);
            }
            catch (PyTimeoutError)
            {
            }
            if (got != null)
            {
                lastHash = h;
                lastAt = now;
                lastText = got.Text;
                described = true;
                lines.Add(Py.F("scene (looked %.1f s ago, took %.1f s): %s", Math.Max(0, clock.Monotonic() - got.FrameTs), got.LatencyS, got.Text));
            }
            else if (lastText.Length > 0) lines.Add(Py.F("scene (old, %.0f s ago, my eyes are busy): %s", now - lastAt, lastText));
            else lines.Add("scene: my eyes are busy, no description yet");
        }
        return new Seen(string.Join("\n", lines), true, age, described);
    }

    public Row Health(ReflexStats? reflex = null)
    {
        var f = feed.Health();
        var v = vision.Health();
        var row = new Row
        {
            ["capture_on"] = f.Running,
            ["capture_fps"] = f.Fps,
            ["frame_age_ms"] = f.AgeMs,
            ["frames"] = f.Total,
            ["dropped"] = f.Dropped,
            ["blocked"] = f.Blocked,
            ["vision_p50_ms"] = v.P50Ms,
            ["vision_p95_ms"] = v.P95Ms,
            ["vision_done"] = v.Done,
            ["vision_superseded"] = v.Superseded,
            ["vision_stale"] = v.StaleDropped,
            ["vision_failed"] = v.Failed,
            ["vision_waiting"] = (long)v.Waiting,
            ["ocr_runs"] = ocr?.Runs ?? 0,
            ["ocr_cached"] = ocr?.Hits ?? 0,
        };
        if (reflex != null)
        {
            row["reflex_hz"] = reflex.Hz;
            row["reflex_tick_p95_ms"] = reflex.TickP95Ms;
            row["reflex_mode"] = reflex.Mode;
            row["reflex_actions"] = reflex.Actions;
            row["reflex_throttled"] = reflex.Throttled;
            row["reflex_paused"] = reflex.Paused;
            row["reflex_stopped"] = reflex.Stopped;
            row["reflex_pause"] = reflex.Pause;
        }
        return row;
    }
}
