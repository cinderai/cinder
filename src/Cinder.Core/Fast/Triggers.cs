using System.Text.Json.Serialization;

namespace Cinder.Core;

public sealed class Tpl(int w, int h, byte[] rgb)
{
    public int W { get; } = w;
    public int H { get; } = h;
    public byte[] Rgb { get; } = rgb;
}

public sealed class TriggerDef
{
    public string Type { get; set; } = "";
    public double[] Roi { get; set; } = [0, 0, 1, 1];
    public int[] Lo { get; set; } = [0, 0, 0];
    public int[] Hi { get; set; } = [255, 255, 255];
    public double Min { get; set; } = 0.02;
    public double Max { get; set; } = 1;
    public double? Above { get; set; }
    public double? Below { get; set; }
    public double Diff { get; set; } = 0.12;
    public double Radius { get; set; }
    public string Template { get; set; } = "";
    public string Dir { get; set; } = "right";
    public double Gap { get; set; } = 0.06;

    [JsonIgnore]
    public Tpl? Bitmap { get; set; }

    [JsonIgnore]
    public Roi Area => new(Roi.Length > 0 ? Roi[0] : 0, Roi.Length > 1 ? Roi[1] : 0, Roi.Length > 2 ? Roi[2] : 1, Roi.Length > 3 ? Roi[3] : 1);
}

public sealed record TriggerResult(bool On, double Value, double Dx = 0, double Dy = 0, bool Seen = false)
{
    public static readonly TriggerResult Off = new(false, 0);
}

public static class Triggers
{
    public static TriggerResult Eval(TriggerDef t, Frame cur, Frame? prev)
    {
        var roi = t.Area;
        switch (t.Type)
        {
            case "color":
            {
                var v = Px.Fraction(cur, roi, t.Lo, t.Hi);
                return new TriggerResult(v >= t.Min && v <= t.Max, v);
            }
            case "bright":
            {
                var v = Px.MeanLuma(cur, roi);
                var on = (t.Above == null || v >= t.Above) && (t.Below == null || v <= t.Below);
                return new TriggerResult(on, v / 255);
            }
            case "motion":
            {
                if (prev == null || prev.W != cur.W || prev.H != cur.H) return TriggerResult.Off;
                var (x0, y0, x1, y1) = roi.Rect(cur.W, cur.H);
                long hit = 0, all = 0;
                for (var y = y0; y < y1; y += 2)
                    for (var x = x0; x < x1; x += 2)
                    {
                        all++;
                        if (Math.Abs(cur.Luma(x, y) - prev.Luma(x, y)) > 24) hit++;
                    }
                var v = all == 0 ? 0 : (double)hit / all;
                return new TriggerResult(v >= t.Min, v);
            }
            case "bar":
                return Bar(t, cur, roi);
            case "blob":
                return Blob(t, cur, roi);
            case "template":
                return Match(t, cur, roi);
        }
        return TriggerResult.Off;
    }

    static TriggerResult Bar(TriggerDef t, Frame f, Roi roi)
    {
        var (x0, y0, x1, y1) = roi.Rect(f.W, f.H);
        var vertical = t.Dir is "up" or "down";
        var len = vertical ? y1 - y0 : x1 - x0;
        var cross = vertical ? x1 - x0 : y1 - y0;
        var reverse = t.Dir is "left" or "down";
        var gap = 0;
        var allowed = Math.Max(1, (int)(len * t.Gap));
        var lastGood = 0;
        for (var i = 0; i < len; i++)
        {
            var pos = reverse ? len - 1 - i : i;
            var hits = 0;
            for (var j = 0; j < cross; j++)
            {
                var x = vertical ? x0 + j : x0 + pos;
                var y = vertical ? y0 + pos : y0 + j;
                var (r, g, b) = f.At(x, y);
                if (Px.In((byte)r, (byte)g, (byte)b, t.Lo, t.Hi)) hits++;
            }
            if (hits * 2 >= cross)
            {
                lastGood = i + 1;
                gap = 0;
            }
            else if (++gap > allowed) break;
        }
        if (lastGood == 0) return TriggerResult.Off;
        var v = (double)lastGood / len;
        var on = (t.Below == null || v <= t.Below) && (t.Above == null || v >= t.Above);
        return new TriggerResult(on, v);
    }

    static TriggerResult Blob(TriggerDef t, Frame f, Roi roi)
    {
        var (x0, y0, x1, y1) = roi.Rect(f.W, f.H);
        long n = 0, sx = 0, sy = 0, all = 0;
        for (var y = y0; y < y1; y += 2)
            for (var x = x0; x < x1; x += 2)
            {
                all++;
                var (r, g, b) = f.At(x, y);
                if (!Px.In((byte)r, (byte)g, (byte)b, t.Lo, t.Hi)) continue;
                n++;
                sx += x;
                sy += y;
            }
        var area = all == 0 ? 0 : (double)n / all;
        if (n == 0 || area < t.Min) return new TriggerResult(false, area);
        var cx = (double)sx / n;
        var cy = (double)sy / n;
        var dx = (cx - f.W / 2.0) / (f.W / 2.0);
        var dy = (cy - f.H / 2.0) / (f.H / 2.0);
        var near = t.Radius <= 0 || Math.Sqrt(dx * dx + dy * dy) <= t.Radius;
        return new TriggerResult(near, area, dx, dy, true);
    }

    static TriggerResult Match(TriggerDef t, Frame f, Roi roi)
    {
        var tp = t.Bitmap;
        if (tp == null) return TriggerResult.Off;
        var (x0, y0, x1, y1) = roi.Rect(f.W, f.H);
        if (x1 - x0 < tp.W || y1 - y0 < tp.H) return TriggerResult.Off;
        var best = double.MaxValue;
        for (var oy = y0; oy + tp.H <= y1; oy += 2)
            for (var ox = x0; ox + tp.W <= x1; ox += 2)
            {
                long sum = 0;
                var n = 0;
                for (var y = 0; y < tp.H; y += 2)
                    for (var x = 0; x < tp.W; x += 2)
                    {
                        var i = ((oy + y) * f.W + ox + x) * 3;
                        var j = (y * tp.W + x) * 3;
                        sum += Math.Abs(f.Rgb[i] - tp.Rgb[j]) + Math.Abs(f.Rgb[i + 1] - tp.Rgb[j + 1]) + Math.Abs(f.Rgb[i + 2] - tp.Rgb[j + 2]);
                        n += 3;
                    }
                var d = n == 0 ? 1 : sum / (255.0 * n);
                if (d < best) best = d;
            }
        return new TriggerResult(best <= t.Diff, 1 - best);
    }
}
