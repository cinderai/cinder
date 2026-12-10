using SkiaSharp;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record PopupResult(bool Closed, string Say, int Attempts);

public sealed class PopupDeps
{
    public required Func<Task<(byte[] Png, List<Row> Lines)>> Capture { get; set; }
    public required Func<long, long, Task> Click { get; set; }
    public required Func<Task> Escape { get; set; }
    public required Func<Task<(long W, long H)>> Size { get; set; }
    public required Func<double, Task> Sleep { get; set; }
    public Func<byte[], Task<bool?>>? Covered { get; set; }
    public Func<byte[], string, Task<Spot>>? Locate { get; set; }
}

public sealed record Card(long Left, long Top, long Right, long Bottom, long W, long H)
{
    public long Width => Right - Left;
    public long Height => Bottom - Top;
    public double Area => (double)Width * Height / ((double)W * H);
}

public static class Popups
{
    const int Grid = 160;
    const double CardMin = 0.10;
    const double CardMax = 0.75;
    const double CardFill = 0.55;
    static readonly double[] Corner = [0.026, 0.045, 0.012];

    public static Card? FindCard(byte[] png)
    {
        SKBitmap? bmp;
        try
        {
            bmp = SKBitmap.Decode(png);
        }
        catch (Exception err) when (err is ArgumentException or InvalidOperationException)
        {
            return null;
        }
        if (bmp == null) return null;
        using (bmp)
        {
            if (bmp.Width < 64 || bmp.Height < 64) return null;
            var gh = Math.Max(1, (int)Math.Round((double)Grid * bmp.Height / bmp.Width));
            using var small = bmp.Resize(new SKImageInfo(Grid, gh, SKColorType.Rgba8888, SKAlphaType.Unpremul), SKSamplingOptions.Default);
            if (small == null) return null;
            var mask = new bool[Grid * gh];
            for (var y = 0; y < gh; y++)
                for (var x = 0; x < Grid; x++)
                {
                    var c = small.GetPixel(x, y);
                    mask[y * Grid + x] = Math.Min(c.Red, Math.Min(c.Green, c.Blue)) >= 205;
                }
            var seen = new bool[mask.Length];
            Card? best = null;
            var bestArea = 0;
            var stack = new Stack<int>();
            for (var start = 0; start < mask.Length; start++)
            {
                if (!mask[start] || seen[start]) continue;
                int minX = Grid, minY = gh, maxX = 0, maxY = 0, count = 0;
                stack.Push(start);
                seen[start] = true;
                while (stack.Count > 0)
                {
                    var i = stack.Pop();
                    var x = i % Grid;
                    var y = i / Grid;
                    count++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (x > 0 && mask[i - 1] && !seen[i - 1]) { seen[i - 1] = true; stack.Push(i - 1); }
                    if (x < Grid - 1 && mask[i + 1] && !seen[i + 1]) { seen[i + 1] = true; stack.Push(i + 1); }
                    if (y > 0 && mask[i - Grid] && !seen[i - Grid]) { seen[i - Grid] = true; stack.Push(i - Grid); }
                    if (y < gh - 1 && mask[i + Grid] && !seen[i + Grid]) { seen[i + Grid] = true; stack.Push(i + Grid); }
                }
                var box = (maxX - minX + 1) * (maxY - minY + 1);
                var share = (double)box / (Grid * gh);
                if (share < CardMin || share > CardMax || (double)count / box < CardFill) continue;
                if (minX <= 1 || minY <= 1 || maxX >= Grid - 2 || maxY >= gh - 2) continue;
                if (box <= bestArea) continue;
                bestArea = box;
                var sx = (double)bmp.Width / Grid;
                var sy = (double)bmp.Height / gh;
                best = new Card((long)(minX * sx), (long)(minY * sy), (long)((maxX + 1) * sx), (long)((maxY + 1) * sy), bmp.Width, bmp.Height);
            }
            return best;
        }
    }

    public static (long X, long Y) CornerSpot(Card card, int index)
    {
        var f = Corner[Math.Min(index, Corner.Length - 1)];
        return (card.Right - (long)(f * card.Width), card.Top + (long)(f * card.Height));
    }

    public const int MaxAttempts = 6;
    public const double Settle = 1.0;
    public const string Failed = "I couldn't close that popup safely";
    public const string CloseX = "the small round close X button in the top-right corner of the popup card, not any big button inside the card";

    static readonly string[] Dismiss =
    [
        "close", "x", "skip", "not now", "no thanks", "maybe later", "later", "dismiss", "got it", "cancel", "ok", "continue", "done", "back", "exit",
    ];

    static readonly string[] Confirms = ["ok", "continue", "done", "got it"];

    static readonly Regex Deny = new(@"\b(sign ?up|subscribe|buy|purchase|robux|premium|get|upgrade|shop|store|gift|verify|allow|enable|add friend|chat|voice|install|download|log ?in|sign ?in|accept|confirm|claim|redeem)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Money = new(@"\b(purchase|buy|robux|premium|checkout|price)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex SceneHint = new(@"\b(pop-?up|overlay|dialog(ue)?|modal|news|advert(isement)?|banner|covering|covers|blocks? the|rate us|daily reward|tutorial)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool Unsafe(string text) => Deny.IsMatch(Desktop.Squeeze(text));

    public static bool SceneSaysPopup(string scene) => SceneHint.IsMatch(scene);

    static string Words(Row l) => l.Str("text");

    static List<Row> WordsOf(Row line) => line.TryGetValue("words", out var w) && w is List<Row> { Count: > 0 } list ? list : [line];

    public static string NearText(IReadOnlyList<Row> lines, long x, long y, long radius = 60)
    {
        var parts = new List<string>();
        foreach (var line in lines)
            foreach (var w in WordsOf(line))
            {
                long cx, cy;
                if (w.ContainsKey("left") && w.ContainsKey("right"))
                {
                    cx = (w.Long("left") + w.Long("right")) / 2;
                    cy = (w.Long("top") + w.Long("bottom")) / 2;
                }
                else
                {
                    cx = w.Long("x");
                    cy = w.Long("y");
                }
                if (Math.Abs(cx - x) <= radius && Math.Abs(cy - y) <= radius) parts.Add(w.Str("text"));
            }
        return string.Join(" ", parts);
    }

    public static bool SafeSpot(IReadOnlyList<Row> lines, long x, long y, long radius = 60) => !Unsafe(NearText(lines, x, y, radius));

    static readonly string[] Weak = ["cancel", "ok", "continue", "done", "back", "exit"];

    public static List<(string Word, long X, long Y)> Candidates(IReadOnlyList<Row> lines, bool vision = true)
    {
        var all = string.Join(" ", lines.Select(Words));
        var money = Money.IsMatch(all);
        var found = new List<(string Word, long X, long Y, int Rank)>();
        foreach (var line in lines)
        {
            var words = WordsOf(line);
            var tokens = words.Select(w => Desktop.Squeeze(w.Str("text"))).ToList();
            for (var rank = 0; rank < Dismiss.Length; rank++)
            {
                var phrase = Dismiss[rank];
                if (money && Confirms.Contains(phrase)) continue;
                if (!vision && Weak.Contains(phrase)) continue;
                var size = phrase.Split(' ').Length;
                for (var i = 0; i + size <= words.Count; i++)
                {
                    if (string.Join(" ", tokens.GetRange(i, size)) != phrase) continue;
                    if (phrase == "x" && words[i].Str("text").Length > 2) continue;
                    var part = words.GetRange(i, size);
                    var label = string.Join(" ", part.Select(w => w.Str("text")));
                    if (Unsafe(label)) continue;
                    long x, y;
                    if (part[0].ContainsKey("left") && part[0].ContainsKey("right"))
                    {
                        x = (part.Min(w => w.Long("left")) + part.Max(w => w.Long("right"))) / 2;
                        y = (part.Min(w => w.Long("top")) + part.Max(w => w.Long("bottom"))) / 2;
                    }
                    else
                    {
                        x = part[0].Long("x");
                        y = part[0].Long("y");
                    }
                    found.Add((label, x, y, rank));
                }
            }
        }
        return found.OrderBy(f => f.Rank).ThenBy(f => f.Y).Select(f => (f.Word, f.X, f.Y)).ToList();
    }

    public static async Task<PopupResult> Close(PopupDeps d, Func<bool>? stop = null)
    {
        var (png, lines) = await d.Capture();
        var vision = d.Covered != null;
        var card = FindCard(png);
        var corners = 0;
        if (card == null && vision && await d.Covered!(png) != true) return new PopupResult(false, "no popup is covering the game", 0);
        var tried = new HashSet<string>();
        var escaped = false;
        var located = false;
        var outside = false;
        var attempts = 0;
        while (attempts < MaxAttempts)
        {
            if (stop?.Invoke() == true) break;
            var before = Screens.Print(png);
            string what;
            var next = Candidates(lines, vision).FirstOrDefault(c => !tried.Contains(c.X / 40 + "," + c.Y / 40));
            if (next.Word != null)
            {
                tried.Add(next.X / 40 + "," + next.Y / 40);
                await d.Click(next.X, next.Y);
                what = "clicked " + next.Word;
            }
            else if (card != null && corners < Corner.Length)
            {
                var (cx, cy) = CornerSpot(card, corners++);
                if (!SafeSpot(lines, cx, cy, 30))
                {
                    attempts++;
                    continue;
                }
                await d.Click(cx, cy);
                what = "clicked the card's corner X";
            }
            else if (!escaped)
            {
                escaped = true;
                await d.Escape();
                what = "pressed Escape";
            }
            else if (vision && !located && d.Locate != null)
            {
                located = true;
                Spot spot;
                try
                {
                    spot = await d.Locate(png, CloseX);
                }
                catch (ValueError)
                {
                    spot = new Spot(false, 0, 0);
                }
                attempts++;
                if (!spot.Found || !SafeSpot(lines, spot.X, spot.Y, 45)) continue;
                await d.Click(spot.X, spot.Y);
                what = "clicked the X by sight";
            }
            else if (vision && !outside)
            {
                outside = true;
                var (w, h) = await d.Size();
                long ox = Math.Max(4, w / 25), oy = h / 2;
                if (!SafeSpot(lines, ox, oy, 45))
                {
                    attempts++;
                    continue;
                }
                await d.Click(ox, oy);
                what = "clicked outside the card";
            }
            else break;
            attempts++;
            await d.Sleep(Settle);
            (png, lines) = await d.Capture();
            var after = FindCard(png);
            if (card != null && after == null) return new PopupResult(true, what + ", the popup is gone", attempts);
            card = after;
            if (Screens.Same(before, Screens.Print(png))) continue;
            if (card != null) continue;
            if (!vision) return new PopupResult(true, what + ", the screen changed", attempts);
            if (await d.Covered!(png) != true) return new PopupResult(true, what + ", the popup is gone", attempts);
        }
        return new PopupResult(false, Failed + ", press Escape or ask ned", attempts);
    }
}
