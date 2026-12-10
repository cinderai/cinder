using System.Globalization;

namespace Cinder.Core;

public readonly record struct MousePoint(int X, int Y, int DelayMs);

public static class HumanMouse
{
    public const int MinMoveMs = 150;
    public const int MaxMoveMs = 560;
    public const int FixMs = 60;
    public const int StepMs = 16;

    public static int MoveMs(double distance) => (int)Math.Clamp(MinMoveMs + 95 * Math.Log2(1 + distance / 40), MinMoveMs, MaxMoveMs);

    public static int PauseMs(Func<double> rnd) => 40 + (int)(rnd() * 100);

    public static int HoldMs(Func<double> rnd) => 50 + (int)(rnd() * 70);

    public static (int X, int Y) Aim(int x, int y, int reach, Func<double> rnd)
    {
        var spread = Math.Clamp(reach, 0, 2);
        return spread == 0 ? (x, y) : (x + (int)Math.Round((rnd() * 2 - 1) * spread), y + (int)Math.Round((rnd() * 2 - 1) * spread));
    }

    static double Ease(double t) => t * t * t * (t * (6 * t - 15) + 10);

    public static List<MousePoint> Path(int x0, int y0, int x1, int y1, Func<double> rnd)
    {
        double dx = x1 - x0, dy = y1 - y0;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 3) return [new(x1, y1, 0)];
        var far = dist > 400;
        double ux = dx / dist, uy = dy / dist;
        var over = far ? dist * (0.02 + rnd() * 0.03) : 0;
        double tx = x1 + ux * over, ty = y1 + uy * over;
        var side = rnd() < 0.5 ? -1 : 1;
        var bend = side * dist * (0.08 + rnd() * 0.17);
        double cx = x0 + dx * (0.3 + rnd() * 0.4) - uy * bend, cy = y0 + dy * (0.3 + rnd() * 0.4) + ux * bend;
        var total = MoveMs(dist);
        var steps = Math.Max(4, total / StepMs);
        var each = Math.Max(1, total / steps);
        var points = new List<MousePoint>();
        for (var i = 1; i <= steps; i++)
        {
            var t = Ease((double)i / steps);
            var u = 1 - t;
            var x = u * u * x0 + 2 * u * t * cx + t * t * tx;
            var y = u * u * y0 + 2 * u * t * cy + t * t * ty;
            if (i < steps)
            {
                x += (rnd() - 0.5) * 1.6;
                y += (rnd() - 0.5) * 1.6;
            }
            points.Add(new((int)Math.Round(x), (int)Math.Round(y), each));
        }
        if (far)
        {
            points[^1] = new((int)Math.Round(tx), (int)Math.Round(ty), each);
            var mid = new MousePoint((int)Math.Round((tx + x1) / 2), (int)Math.Round((ty + y1) / 2), FixMs / 2);
            points.Add(mid);
        }
        points.Add(new(x1, y1, far ? FixMs / 2 : 0));
        return points;
    }

    static string Sec(int ms) => (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    public static List<string> Script(IReadOnlyList<MousePoint> path, string button, bool twice, Func<double> rnd)
    {
        var args = new List<string>();
        var last = path[^1];
        foreach (var p in path)
        {
            args.AddRange(["mousemove", p.X.ToString(CultureInfo.InvariantCulture), p.Y.ToString(CultureInfo.InvariantCulture)]);
            if (p.DelayMs > 0 && !p.Equals(last)) args.AddRange(["sleep", Sec(p.DelayMs)]);
        }
        args.AddRange(["sleep", Sec(PauseMs(rnd))]);
        for (var i = 0; i < (twice ? 2 : 1); i++)
        {
            if (i > 0) args.AddRange(["sleep", Sec(60 + (int)(rnd() * 50))]);
            args.AddRange(["mousedown", button, "sleep", Sec(HoldMs(rnd)), "mouseup", button]);
        }
        return args;
    }

    public static List<(int X, int Y)> Spline(IReadOnlyList<(int X, int Y)> points, int step = 6, int cap = 400)
    {
        if (points.Count == 1) return [points[0]];
        var length = 0.0;
        for (var i = 1; i < points.Count; i++) length += Math.Sqrt(Math.Pow(points[i].X - points[i - 1].X, 2) + Math.Pow(points[i].Y - points[i - 1].Y, 2));
        var each = Math.Max(step, length / cap);
        var output = new List<(int X, int Y)> { points[0] };
        for (var i = 0; i < points.Count - 1; i++)
        {
            var p0 = points[Math.Max(i - 1, 0)];
            var p1 = points[i];
            var p2 = points[i + 1];
            var p3 = points[Math.Min(i + 2, points.Count - 1)];
            var span = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
            var n = Math.Max(1, (int)Math.Ceiling(span / each));
            for (var k = 1; k <= n; k++)
            {
                var t = (double)k / n;
                var x = 0.5 * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t * t + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t * t * t);
                var y = 0.5 * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t * t + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t * t * t);
                output.Add(k == n ? p2 : ((int)Math.Round(x), (int)Math.Round(y)));
            }
        }
        return output;
    }

    public static List<string> Moves(IReadOnlyList<MousePoint> path)
    {
        var args = new List<string>();
        var last = path[^1];
        foreach (var p in path)
        {
            args.AddRange(["mousemove", p.X.ToString(CultureInfo.InvariantCulture), p.Y.ToString(CultureInfo.InvariantCulture)]);
            if (p.DelayMs > 0 && !p.Equals(last)) args.AddRange(["sleep", Sec(p.DelayMs)]);
        }
        return args;
    }

    public static List<string> Drag(IReadOnlyList<(int X, int Y)> points, string button, Func<double> rnd)
    {
        var line = Spline(points);
        var args = new List<string> { "mousemove", line[0].X.ToString(CultureInfo.InvariantCulture), line[0].Y.ToString(CultureInfo.InvariantCulture), "sleep", Sec(PauseMs(rnd)), "mousedown", button, "sleep", Sec(HoldMs(rnd))};
        for (var i = 1; i < line.Count; i++)
        {
            var wobble = i < line.Count - 1;
            var x = line[i].X + (wobble ? (int)Math.Round((rnd() - 0.5) * 1.4) : 0);
            var y = line[i].Y + (wobble ? (int)Math.Round((rnd() - 0.5) * 1.4) : 0);
            args.AddRange(["mousemove", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture), "sleep", Sec(8 + (int)(rnd() * 8))]);
        }
        args.AddRange(["sleep", Sec(HoldMs(rnd) / 2), "mouseup", button]);
        return args;
    }
}
