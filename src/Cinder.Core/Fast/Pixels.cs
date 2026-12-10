using System.Numerics;

namespace Cinder.Core;

public static class Hash
{
    public static ulong Dhash(Frame f, Roi? roi = null)
    {
        var (x0, y0, x1, y1) = (roi ?? Roi.Full).Rect(f.W, f.H);
        var grid = new double[8, 9];
        for (var r = 0; r < 8; r++)
            for (var c = 0; c < 9; c++)
            {
                var sx0 = x0 + (x1 - x0) * c / 9;
                var sx1 = Math.Max(sx0 + 1, x0 + (x1 - x0) * (c + 1) / 9);
                var sy0 = y0 + (y1 - y0) * r / 8;
                var sy1 = Math.Max(sy0 + 1, y0 + (y1 - y0) * (r + 1) / 8);
                long sum = 0;
                var n = 0;
                var stepX = Math.Max(1, (sx1 - sx0) / 3);
                var stepY = Math.Max(1, (sy1 - sy0) / 3);
                for (var y = sy0; y < sy1; y += stepY)
                    for (var x = sx0; x < sx1; x += stepX)
                    {
                        sum += f.Luma(x, y);
                        n++;
                    }
                grid[r, c] = n == 0 ? 0 : (double)sum / n;
            }
        ulong bits = 0;
        for (var r = 0; r < 8; r++)
            for (var c = 0; c < 8; c++)
                if (grid[r, c] > grid[r, c + 1]) bits |= 1UL << (r * 8 + c);
        return bits;
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
}

public sealed record Change(double Fraction, string Where);

public static class Diff
{
    static readonly string[] Names = ["top left", "top", "top right", "left", "center", "right", "bottom left", "bottom", "bottom right"];

    public static Change Between(Frame a, Frame b, int threshold = 24)
    {
        if (a.W != b.W || a.H != b.H) return new Change(1, "everywhere");
        var cells = new int[9];
        var counts = new int[9];
        var total = 0;
        var sampled = 0;
        for (var y = 0; y < a.H; y += 3)
            for (var x = 0; x < a.W; x += 3)
            {
                var cell = Math.Min(2, y * 3 / a.H) * 3 + Math.Min(2, x * 3 / a.W);
                counts[cell]++;
                sampled++;
                if (Math.Abs(a.Luma(x, y) - b.Luma(x, y)) > threshold)
                {
                    cells[cell]++;
                    total++;
                }
            }
        var frac = sampled == 0 ? 0 : (double)total / sampled;
        if (total == 0) return new Change(0, "");
        var best = Enumerable.Range(0, 9).OrderByDescending(i => counts[i] == 0 ? 0 : (double)cells[i] / counts[i]).First();
        var spread = Enumerable.Range(0, 9).Count(i => counts[i] > 0 && (double)cells[i] / counts[i] > 0.05);
        return new Change(frac, spread >= 6 ? "everywhere" : Names[best]);
    }
}

public static class Px
{
    public static bool In(byte r, byte g, byte b, int[] lo, int[] hi) =>
        r >= lo[0] && r <= hi[0] && g >= lo[1] && g <= hi[1] && b >= lo[2] && b <= hi[2];

    public static double Fraction(Frame f, Roi roi, int[] lo, int[] hi, int step = 2)
    {
        var (x0, y0, x1, y1) = roi.Rect(f.W, f.H);
        long hit = 0, all = 0;
        for (var y = y0; y < y1; y += step)
            for (var x = x0; x < x1; x += step)
            {
                var i = (y * f.W + x) * 3;
                all++;
                if (In(f.Rgb[i], f.Rgb[i + 1], f.Rgb[i + 2], lo, hi)) hit++;
            }
        return all == 0 ? 0 : (double)hit / all;
    }

    public static double MeanLuma(Frame f, Roi roi, int step = 2)
    {
        var (x0, y0, x1, y1) = roi.Rect(f.W, f.H);
        long sum = 0, n = 0;
        for (var y = y0; y < y1; y += step)
            for (var x = x0; x < x1; x += step)
            {
                sum += f.Luma(x, y);
                n++;
            }
        return n == 0 ? 0 : (double)sum / n;
    }
}
