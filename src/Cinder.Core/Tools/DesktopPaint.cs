using System.Text.Json.Nodes;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record PaintUi(int Left = 104, int Top = 103, int Right = 248, int Bottom = 49, int SwatchX = 20, int SwatchFromBottom = 34, string ColorTitle = "Color Picker", double HexX = 0.662, double HexY = 0.215, double OkX = 0.913, double OkY = 0.102, double Fit = 0.98, int ToolX = 26, int WidthX = 200, int WidthY = 69, int FillX = 420, int FillY = 69, string NewImageTitle = "New Image", int FontX = 205, int FontY = 69, string FontTitle = "Pick a Font", double FontSizeX = 0.745, double FontSizeY = 0.804, double FontOkX = 0.8675, double FontOkY = 0.894, int TextSize = 28)
{
    public static readonly IReadOnlyDictionary<string, int> ToolY = new Dictionary<string, int>
    {
        ["brush"] = 461, ["pencil"] = 504, ["eraser"] = 547, ["fill"] = 590, ["picker"] = 676, ["text"] = 719, ["line"] = 762, ["rectangle"] = 805, ["ellipse"] = 891, ["pan"] = 246,
    };

    public static readonly IReadOnlyList<int> FillRows = [53, 85, 117];
}

public static class PaintMap
{
    public static Box Canvas(Box window, PaintUi ui) => new(window.X + ui.Left, window.Y + ui.Top, Math.Max(1, window.W - ui.Left - ui.Right), Math.Max(1, window.H - ui.Top - ui.Bottom));

    public static Box Image(Box window, PaintUi ui, int imageW, int imageH)
    {
        var canvas = Canvas(window, ui);
        var scale = Math.Min(1.0, Math.Min((double)canvas.W / imageW, (double)canvas.H / imageH) * ui.Fit);
        var w = Math.Max(1, (int)Math.Round(imageW * scale));
        var h = Math.Max(1, (int)Math.Round(imageH * scale));
        return new Box(canvas.X + (canvas.W - w) / 2, canvas.Y + (canvas.H - h) / 2, w, h);
    }

    public static Box? Detect(byte[] png, Box window, PaintUi ui, int imageW, int imageH)
    {
        SkiaSharp.SKBitmap? bitmap = null;
        try
        {
            bitmap = SkiaSharp.SKBitmap.Decode(png);
            if (bitmap == null) return null;
            var canvas = Canvas(window, ui);
            var x0 = Math.Max(0, canvas.X);
            var x1 = Math.Min(bitmap.Width, canvas.X + canvas.W);
            var y0 = Math.Max(0, canvas.Y);
            var y1 = Math.Min(bitmap.Height, canvas.Y + canvas.H);
            if (x1 - x0 < 20 || y1 - y0 < 20) return null;
            bool White(int x, int y)
            {
                var c = bitmap.GetPixel(x, y);
                return c.Red >= 254 && c.Green >= 254 && c.Blue >= 254;
            }
            (int Start, int Length) Longest(int from, int to, Func<int, bool> white)
            {
                var best = (0, 0);
                var start = -1;
                for (var i = from; i <= to; i++)
                {
                    var on = i < to && white(i);
                    if (on && start < 0) start = i;
                    if (!on && start >= 0)
                    {
                        if (i - start > best.Item2) best = (start, i - start);
                        start = -1;
                    }
                }
                return best;
            }
            var row = (y0 + y1) / 2;
            var across = Longest(x0, x1, x => White(x, row));
            if (across.Length < 20) return null;
            var col = across.Start + across.Length / 2;
            var down = Longest(y0, y1, y => White(col, y));
            if (down.Length < 20) return null;
            var wanted = (double)imageW / imageH;
            var got = (double)across.Length / down.Length;
            if (Math.Abs(got - wanted) / wanted > 0.04) return null;
            return new Box(across.Start, down.Start, across.Length, down.Length);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    public static (int X, int Y) Screen(Box image, double nx, double ny) => (
        image.X + (int)Math.Round(Math.Clamp(nx, 0, 1000) / 1000.0 * (image.W - 1)),
        image.Y + (int)Math.Round(Math.Clamp(ny, 0, 1000) / 1000.0 * (image.H - 1)));
}

public partial class Desktop
{
    static readonly HashSet<string> ToolAliases = ["pencil", "pen", "marker", "brush", "paintbrush", "eraser", "rubber", "line", "rectangle", "rect", "square", "ellipse", "circle", "oval", "picker", "eyedropper", "bucket"];

    public static readonly IReadOnlyList<string> PaintActions = ["tool", "color", "size", "stroke", "shape", "fill", "text", "undo", "clear", "save"];
    public static readonly IReadOnlyList<string> PaintTools = ["pencil", "brush", "eraser", "line", "rectangle", "ellipse", "fill", "text", "picker"];

    static readonly IReadOnlyDictionary<string, string> PaintAlias = new Dictionary<string, string>
    {
        ["paintbrush"] = "brush", ["bucket"] = "fill", ["paint bucket"] = "fill", ["rect"] = "rectangle", ["square"] = "rectangle", ["circle"] = "ellipse", ["oval"] = "ellipse",
        ["color picker"] = "picker", ["colour picker"] = "picker", ["eyedropper"] = "picker", ["pen"] = "pencil", ["marker"] = "brush", ["rubber"] = "eraser", ["eyedrop"] = "picker", ["bucket fill"] = "fill", ["paint"] = "brush",
    };

    static readonly Regex HexColor = new("^#?([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$");
    static readonly Regex NotFileSafe = new("[^A-Za-z0-9_-]+");

    public const int PaintMinSide = 64;
    public const int PaintMaxSide = 4000;
    public const int PaintMaxPoints = 200;
    public const int PaintWaits = 12;
    public const int SizeMax = 50;

    public PaintUi Ui { get; set; } = new();

    (int W, int H)? paintImage;
    Box paintImageBox;
    Box paintWindow;
    string paintTool = "";
    bool pendingShape;
    bool fontSet;

    public Func<Task<byte[]>>? PaintShot { get; set; }

    public string? PicturesFolder { get; set; }

    string PicturesDir => PicturesFolder ?? Path.Join(platform.Env.Values.GetValueOrDefault("HOME") is { Length: > 0 } home ? home : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");

    async Task<WinInfo?> FindPinta() => (await AllWindows()).Where(IsPinta).OrderByDescending(w => w.Box.Area).FirstOrDefault();

    static int Side(object? value, int fallback, string name)
    {
        if (value == null) return fallback;
        try
        {
            return (int)Math.Clamp(Py.Int(value), PaintMinSide, PaintMaxSide);
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            throw new ValueError(Py.F("%s has to be a number", name));
        }
    }

    static double Norm(object? value, string name)
    {
        try
        {
            var n = Py.Float(value ?? throw new ValueError(Py.F("%s is missing", name)));
            if (double.IsFinite(n) && n >= 0 && n <= 1000) return n;
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
        }
        throw new ValueError(Py.F("%s has to be a number from 0 to 1000, the whole picture is 1000 wide and 1000 tall", name));
    }

    async Task Say(string text)
    {
        await Xdo(["type", "--delay", "12", "--", text], timeout: 20);
    }

    async Task<string?> LastHistory()
    {
        SkiaSharp.SKBitmap? bitmap = null;
        SkiaSharp.SKBitmap? piece = null;
        var folder = Path.Join(Path.GetTempPath(), "cinder-paint-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            bitmap = SkiaSharp.SKBitmap.Decode(await (PaintShot ?? Shot)());
            if (bitmap == null) return null;
            var w = paintWindow;
            var area = new SkiaSharp.SKRectI(Math.Max(0, w.Right - 220), Math.Max(0, w.Y + 575), Math.Min(bitmap.Width, w.Right), Math.Min(bitmap.Height, w.Bottom - 90));
            if (area.Width < 20 || area.Height < 20) return null;
            piece = new SkiaSharp.SKBitmap(area.Width * 2, area.Height * 2);
            using (var canvas = new SkiaSharp.SKCanvas(piece))
                canvas.DrawBitmap(bitmap, area, new SkiaSharp.SKRect(0, 0, piece.Width, piece.Height));
            var pixels = piece.Pixels;
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = (pixels[i].Red * 3 + pixels[i].Green * 6 + pixels[i].Blue) / 10 < 150 ? SkiaSharp.SKColors.Black : SkiaSharp.SKColors.White;
            piece.Pixels = pixels;
            platform.Files.MakeDirs(folder);
            var path = Path.Join(folder, "history.png");
            using (var image = SkiaSharp.SKImage.FromBitmap(piece))
            using (var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
                platform.Files.WriteBytes(path, data.ToArray());
            var (code, text, _) = await Runner.Run(["tesseract", path, "stdout", "--psm", "6"], 20);
            if (code != 0) return null;
            return Py.SplitLines(text).Select(l => Py.Strip(l)).LastOrDefault(l => l.Length > 0);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            bitmap?.Dispose();
            piece?.Dispose();
            platform.Files.RemoveTree(folder);
        }
    }

    async Task Commit()
    {
        if (!pendingShape) return;
        await Xdo(["key", "Return"]);
        await sleep(1);
        await Click(paintWindow.X + Ui.ToolX, paintWindow.Y + PaintUi.ToolY["pan"]);
        await sleep(2.5);
        pendingShape = false;
        for (var i = 0; i < 10; i++)
        {
            await sleep(1);
            var last = await LastHistory();
            if (last == null || last.Contains("Finalized", StringComparison.OrdinalIgnoreCase)) return;
            if (i == 4) await Xdo(["key", "Return"]);
        }
        pendingShape = true;
    }

    async Task Click(int x, int y, double settle = 0.25)
    {
        await Xdo(["mousemove", Py.Str(x + 3), Py.Str(y + 3), "sleep", "0.1", "mousemove", Py.Str(x), Py.Str(y), "sleep", Py.Str(settle), "click", "1"]);
    }

    async Task<bool> Waited(Func<Task<bool>> ready)
    {
        for (var i = 0; i < 2 * PaintWaits; i++)
        {
            if (await ready()) return true;
            await sleep(0.5);
        }
        return await ready();
    }

    async Task<bool> NewImageOpen() => Py.Split(await Quiet(["xdotool", "search", "--name", Ui.NewImageTitle])).Any();

    async Task CloseScratchTabs()
    {
        for (var i = 0; i < 8; i++)
        {
            var title = await Focused();
            if (!title.Contains("Unsaved Image")) return;
            await Xdo(["key", "ctrl+w"]);
            await sleep(1.5);
            if (title.Contains('*'))
            {
                await Xdo(["key", "Tab"]);
                await Xdo(["key", "Return"]);
                await sleep(1.5);
            }
        }
    }

    public async Task<string?> PaintOpen(RunContext ctx, object? width, object? height)
    {
        var w = Side(width, 800, "width");
        var h = Side(height, 600, "height");
        var refused = Gate(ctx, "paint_open", Py.F("%dx%d", w, h));
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        var pinta = await FindPinta();
        if (pinta == null)
        {
            fontSet = false;
            await launch(Apps.TryGetValue("paint", out var cmd) ? cmd.ToList() : ["pinta"]);
            for (var i = 0; i < PaintWaits && pinta == null; i++)
            {
                await sleep(1);
                pinta = await FindPinta();
            }
            if (pinta == null)
            {
                paintImage = null;
                return "Pinta didn't open, it might not be installed";
            }
            await sleep(1.5);
        }
        await Wm("-i", "-r", pinta.IdText, "-b", "add,maximized_vert,maximized_horz");
        await Wm("-i", "-a", pinta.IdText);
        await sleep(0.4);
        await CloseScratchTabs();
        await Xdo(["key", "ctrl+n"]);
        if (!await Waited(NewImageOpen)) throw new ValueError("the new picture window didn't open");
        await Xdo(["key", "ctrl+a"]);
        await Say(Py.Str(w));
        await Xdo(["key", "Tab"]);
        await Xdo(["key", "ctrl+a"]);
        await Say(Py.Str(h));
        await sleep(1);
        await Xdo(["key", "Return"]);
        await Waited(async () => !await NewImageOpen());
        await sleep(1);
        await Xdo(["key", "ctrl+b"]);
        await sleep(2);
        paintImage = (w, h);
        await Frame(pinta);
        await Pick("pencil");
        return Py.F("opened a new %dx%d picture in Pinta with the pencil, now use paint_do. my drawing area is 1000 by 1000 whatever the shape", w, h);
    }

    async Task Frame(WinInfo pinta)
    {
        paintWindow = WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", pinta.IdText])) ?? pinta.Box;
        var size = paintImage ?? (800, 600);
        Box? seen = null;
        try
        {
            seen = PaintMap.Detect(await (PaintShot ?? Shot)(), paintWindow, Ui, size.Item1, size.Item2);
        }
        catch (Exception err) when (err is DesktopError or ValueError)
        {
        }
        paintImageBox = seen ?? PaintMap.Image(paintWindow, Ui, size.Item1, size.Item2);
    }

    async Task<(WinInfo Win, Box Image)> PaintView()
    {
        var pinta = await FindPinta();
        if (pinta == null)
        {
            paintImage = null;
            throw new ValueError("Pinta isn't open, use paint_open first");
        }
        if (paintImage is not { } size) throw new ValueError("there's no picture yet, use paint_open to start one");
        await Wm("-i", "-a", pinta.IdText);
        var box = WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", pinta.IdText])) ?? pinta.Box;
        if (box != paintWindow) await Frame(pinta);
        return (pinta, paintImageBox);
    }

    async Task Pick(string name)
    {
        await Commit();
        await Click(paintWindow.X + Ui.ToolX, paintWindow.Y + PaintUi.ToolY[name]);
        await sleep(0.5);
        paintTool = name;
    }

    async Task Draw(IReadOnlyList<(int X, int Y)> points)
    {
        if (Human && await MouseAt() is { } from)
        {
            var path = HumanMouse.Path(from.X, from.Y, points[0].X, points[0].Y, Rng ?? Random.Shared.NextDouble);
            await Xdo(HumanMouse.Moves(path), timeout: 15);
        }
        var line = HumanMouse.Spline(points, 10, 120);
        var args = new List<string> { "mousemove", Py.Str(line[0].X + 3), Py.Str(line[0].Y + 3), "sleep", "0.1", "mousemove", Py.Str(line[0].X), Py.Str(line[0].Y), "sleep", "0.2", "mousedown", "1", "sleep", "0.15" };
        for (var i = 1; i < line.Count; i++) args.AddRange(["mousemove", Py.Str(line[i].X), Py.Str(line[i].Y), "sleep", "0.06"]);
        args.AddRange(["sleep", "0.3", "mouseup", "1"]);
        await Xdo(args, timeout: 30);
    }

    static List<(double X, double Y)> Points(object? raw)
    {
        if (raw is not List<object?> list || list.Count == 0) throw new ValueError("points is a list like [[100,200],[300,250]]");
        if (list.Count > PaintMaxPoints) throw new ValueError(Py.F("too many points, max %d", PaintMaxPoints));
        var output = new List<(double, double)>();
        foreach (var item in list)
        {
            if (item is not List<object?> { Count: >= 2 } pair) throw new ValueError("each point is a pair like [100,200]");
            output.Add((Norm(pair[0], "x"), Norm(pair[1], "y")));
        }
        return output;
    }

    static string Canon(object? name)
    {
        var s = Py.Lower(Py.Strip(Py.Str(name ?? "")));
        s = PaintAlias.GetValueOrDefault(s, s);
        if (!PaintTools.Contains(s)) throw new ValueError(Py.F("tool is one of %s", string.Join(", ", PaintTools)));
        return s;
    }

    static readonly (string From, string To)[] ArgAliases = [("tool", "name"), ("color", "hex"), ("colour", "hex"), ("size", "n"), ("stroke", "points"), ("shape", "kind")];

    static ToolArgs Tidy(ToolArgs a)
    {
        var raw = (JsonObject)a.Raw.DeepClone();
        foreach (var (from, to) in ArgAliases)
        {
            if (raw.TryGetPropertyValue(from, out var v) && !raw.ContainsKey(to))
            {
                raw.Remove(from);
                raw[to] = v;
            }
            else raw.Remove(from);
        }
        return new ToolArgs(raw);
    }

    public async Task<string?> PaintDo(RunContext ctx, ToolArgs a)
    {
        a = Tidy(a);
        var act = Py.Lower(Py.Strip(Py.Str(a.Get("action") ?? "")));
        object? toolName = a.Get("name");
        if (!PaintActions.Contains(act) && ToolAliases.Contains(act))
        {
            toolName = act;
            act = "tool";
        }
        if (!PaintActions.Contains(act)) throw new ValueError(Py.F("action is one of %s", string.Join(", ", PaintActions)));
        var refused = Gate(ctx, "paint_do", act);
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (Launchers.TypingBlocked() is { } inGame) return inGame;
        if (await SteamGuard.Blocked() is { } login) return login;
        if (paintImage == null || await FindPinta() == null)
        {
            var opened = await PaintOpen(ctx, null, null);
            if (opened == null || !opened.StartsWith("opened")) return opened;
        }
        if (act is "shape" or "stroke" or "fill" or "text" && a.Has("hex"))
        {
            var done = await PaintDo(ctx, new ToolArgs(new JsonObject { ["action"] = "color", ["hex"] = a.Raw["hex"]?.DeepClone() }));
            if (done != null && !done.Contains("now", StringComparison.Ordinal)) return done;
        }
        if (act is "shape" or "stroke" && a.Has("n"))
            await PaintDo(ctx, new ToolArgs(new JsonObject { ["action"] = "size", ["n"] = a.Raw["n"]?.DeepClone() }));
        var (_, image) = await PaintView();
        switch (act)
        {
            case "tool":
            {
                var name = Canon(toolName);
                await Pick(name);
                if (name == "picker" && a.Has("x") && a.Has("y"))
                {
                    var (sx, sy) = PaintMap.Screen(image, Norm(a.Get("x"), "x"), Norm(a.Get("y"), "y"));
                    await Click(sx, sy);
                    return Py.F("picked the color at %d,%d", Py.Int(a.Get("x")), Py.Int(a.Get("y")));
                }
                return Py.F("using the %s", name);
            }
            case "color":
                return await PaintColor(a.Get("hex"));
            case "size":
            {
                var n = (int)Math.Clamp(Py.Int(a.Get("n") ?? throw new ValueError("size needs n, 1 to 50")), 1, SizeMax);
                var note = "";
                await Commit();
                if (paintTool is not ("brush" or "eraser" or "line" or "rectangle" or "ellipse"))
                {
                    await Pick("brush");
                    note = " (switched to the brush, the pencil is always 1 pixel)";
                }
                await Click(paintWindow.X + Ui.WidthX, paintWindow.Y + Ui.WidthY);
                await Xdo(["key", "ctrl+a"]);
                await Say(Py.Str(n));
                await Xdo(["key", "Tab"]);
                await sleep(0.5);
                return Py.F("brush size %d%s", n, note);
            }
            case "stroke":
            {
                var pts = Points(a.Get("points")).Select(p => PaintMap.Screen(image, p.X, p.Y)).ToList();
                var note = "";
                if (paintTool is not ("pencil" or "brush" or "eraser"))
                {
                    await Pick("pencil");
                    note = " (switched to the pencil)";
                }
                await Draw(pts);
                return Py.F("drew a stroke through %d points%s", pts.Count, note);
            }
            case "shape":
                return await PaintShape(image, a);
            case "fill":
            {
                var (sx, sy) = PaintMap.Screen(image, Norm(a.Get("x"), "x"), Norm(a.Get("y"), "y"));
                await Pick("fill");
                await Click(sx, sy);
                return Py.F("filled the area at %d,%d", Py.Int(a.Get("x")), Py.Int(a.Get("y")));
            }
            case "text":
            {
                var typed = CheckTyping(a.Get("text"));
                if (typed.Length == 0) throw new ValueError("text is empty");
                var (sx, sy) = PaintMap.Screen(image, Norm(a.Get("x"), "x"), Norm(a.Get("y"), "y"));
                await Pick("text");
                await SetFontSize();
                await Click(sx, sy, 0.5);
                await sleep(3);
                await Xdo(["type", "--delay", "40", "--", typed], timeout: 30);
                await sleep(1.5);
                await Xdo(["key", "Escape"]);
                await sleep(1);
                return Py.F("wrote %r", Short(typed, 60));
            }
            case "undo":
            {
                var n = (int)Math.Clamp(Py.Int(a.Get("n") ?? 1L), 1, 10);
                await Xdo(["key", "--repeat", Py.Str(n), "--delay", "60", "ctrl+z"]);
                return Py.F("undid %d", n);
            }
            case "clear":
            {
                var (w, h) = paintImage ?? (800, 600);
                await PaintOpen(ctx, w, h);
                return "cleared the picture, it's a fresh white one now";
            }
            default:
                return await PaintSave(a.Get("name"));
        }
    }

    async Task<string> PaintShape(Box image, ToolArgs a)
    {
        var kind = Py.Lower(Py.Strip(Py.Str(a.Get("kind") ?? "")));
        kind = PaintAlias.GetValueOrDefault(kind, kind);
        if (kind is not ("line" or "rectangle" or "ellipse")) throw new ValueError("kind is line, rectangle or ellipse");
        var from = PaintMap.Screen(image, Norm(a.Get("x1"), "x1"), Norm(a.Get("y1"), "y1"));
        var to = PaintMap.Screen(image, Norm(a.Get("x2"), "x2"), Norm(a.Get("y2"), "y2"));
        var solid = kind != "line" && Py.Truthy(a.Get("filled"));
        await Pick(kind);
        if (kind != "line")
        {
            await Click(paintWindow.X + Ui.FillX, paintWindow.Y + Ui.FillY);
            await sleep(0.8);
            await Click(paintWindow.X + Ui.FillX - 25, paintWindow.Y + Ui.FillY + PaintUi.FillRows[solid ? 1 : 0]);
            await sleep(0.8);
        }
        await Draw([from, to]);
        await sleep(0.8);
        pendingShape = true;
        await Commit();
        return Py.F("drew a %s%s", solid ? "filled " : "", kind);
    }

    async Task<string> PaintColor(object? hex)
    {
        var m = HexColor.Match(Py.Strip(Py.Str(hex ?? "")));
        if (!m.Success) throw new ValueError("hex is a color like ff8800");
        var digits = m.Groups[1].Value.ToLowerInvariant();
        if (digits.Length == 3) digits = string.Concat(digits.Select(c => new string(c, 2)));
        var pinta = await FindPinta() ?? throw new ValueError("Pinta isn't open, use paint_open first");
        var box = WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", pinta.IdText])) ?? pinta.Box;
        await Commit();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (!await ColorOnce(box, digits, attempt)) continue;
            for (var look = 0; look < 3; look++)
            {
                await sleep(0.5 * attempt);
                var seen = await SwatchIs(box, digits);
                if (seen != false)
                {
                    if (paintTool.Length > 0) await Pick(paintTool);
                    return Py.F("color is #%s now", digits);
                }
            }
        }
        throw new ValueError(Py.F("couldn't set the color to #%s, the swatch never changed, so don't draw with it yet", digits));
    }

    async Task<bool> ColorOnce(Box box, string digits, int attempt)
    {
        await Click(box.X + Ui.SwatchX, box.Bottom - Ui.SwatchFromBottom, 0.25 * attempt);
        (string Id, Box Box)? dialog = null;
        await Waited(async () => (dialog = await ColorDialog()) != null);
        if (dialog == null) return false;
        var d = dialog.Value.Box;
        await sleep(0.5 * attempt);
        await Click(d.X + (int)(d.W * Ui.HexX), d.Y + (int)(d.H * Ui.HexY));
        await sleep(0.5 * attempt);
        await Xdo(["key", "ctrl+a"]);
        await sleep(0.3);
        await Xdo(["type", "--delay", "80", "--", digits], timeout: 20);
        await sleep(1.5 * attempt);
        await Click(d.X + (int)(d.W * Ui.OkX), d.Y + (int)(d.H * Ui.OkY));
        var closed = await Waited(async () => await ColorDialog() == null);
        if (!closed) await Xdo(["key", "Escape"]);
        await sleep(0.5);
        return closed;
    }

    async Task<bool?> SwatchIs(Box box, string digits)
    {
        SkiaSharp.SKBitmap? bitmap = null;
        try
        {
            bitmap = SkiaSharp.SKBitmap.Decode(await (PaintShot ?? Shot)());
            if (bitmap == null) return null;
            var cx = box.X + Ui.SwatchX;
            var cy = box.Bottom - Ui.SwatchFromBottom;
            if (cx < 3 || cy < 3 || cx + 3 >= bitmap.Width || cy + 3 >= bitmap.Height) return null;
            long r = 0, g = 0, b = 0;
            for (var dx = -2; dx <= 2; dx++)
                for (var dy = -2; dy <= 2; dy++)
                {
                    var c = bitmap.GetPixel(cx + dx, cy + dy);
                    r += c.Red;
                    g += c.Green;
                    b += c.Blue;
                }
            var want = Convert.ToInt32(digits, 16);
            var diff = Math.Abs(r / 25 - (want >> 16 & 255)) + Math.Abs(g / 25 - (want >> 8 & 255)) + Math.Abs(b / 25 - (want & 255));
            return diff <= 45;
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    async Task<bool> FontOpen() => Py.Split(await Quiet(["xdotool", "search", "--onlyvisible", "--name", Ui.FontTitle])).Any();

    async Task SetFontSize()
    {
        if (fontSet) return;
        await Click(paintWindow.X + Ui.FontX, paintWindow.Y + Ui.FontY);
        (string Id, Box Box)? dialog = null;
        await Waited(async () =>
        {
            var id = Py.Split(await Quiet(["xdotool", "search", "--onlyvisible", "--name", Ui.FontTitle])).FirstOrDefault();
            var box = id == null ? null : WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", id]));
            dialog = box == null ? null : (id!, box.Value);
            return dialog != null;
        });
        if (dialog == null) return;
        await sleep(2);
        var d = WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", dialog.Value.Id])) ?? dialog.Value.Box;
        await Click(d.X + (int)(d.W * Ui.FontSizeX), d.Y + (int)(d.H * Ui.FontSizeY));
        await sleep(1);
        await Xdo(["key", "ctrl+a"]);
        await Say(Py.Str(Ui.TextSize));
        await sleep(0.5);
        await Xdo(["key", "Tab"]);
        await sleep(1.5);
        await Click(d.X + (int)(d.W * Ui.FontOkX), d.Y + (int)(d.H * Ui.FontOkY));
        if (!await Waited(async () => !await FontOpen()))
        {
            await Xdo(["key", "Escape"]);
            await sleep(1.5);
        }
        await sleep(2);
        if (await FindPinta() is { } back) await Wm("-i", "-a", back.IdText);
        await sleep(1);
        fontSet = true;
    }

    async Task<(string Id, Box Box)?> ColorDialog()
    {
        var found = await Quiet(["xdotool", "search", "--onlyvisible", "--name", Ui.ColorTitle]);
        var id = Py.Split(found).FirstOrDefault();
        if (id == null) return null;
        var box = WindowLayout.ParseXwininfo(await Quiet(["xwininfo", "-id", id]));
        return box == null ? null : (id, box.Value);
    }

    async Task<string> PaintSave(object? name)
    {
        var stem = NotFileSafe.Replace(Py.Strip(Py.Str(name ?? "")).Replace(".png", "", StringComparison.OrdinalIgnoreCase), "-").Trim('-');
        if (stem.Length == 0) stem = "drawing";
        if (stem.Length > 40) stem = stem[..40];
        var folder = PicturesDir;
        platform.Files.MakeDirs(folder);
        var path = Path.Join(folder, stem + ".png");
        for (var n = 2; platform.Files.Exists(path); n++) path = Path.Join(folder, Py.F("%s-%d.png", stem, n));
        await Xdo(["key", "ctrl+a"]);
        await sleep(0.5);
        await Xdo(["key", "ctrl+c"]);
        await sleep(2);
        await Xdo(["key", "ctrl+shift+a"]);
        var quoted = "'" + path.Replace("'", "'\\''") + "'";
        for (var i = 0; i < 4; i++)
        {
            await Runner.Run(["sh", "-c", Py.F("xclip -selection clipboard -t image/png -o > %s || rm -f %s", quoted, quoted)], 20);
            if (platform.Files.Exists(path)) return Py.F("saved the picture as %s", path);
            await sleep(1);
        }
        throw new ValueError("I couldn't confirm the save, the file isn't there");
    }
}
