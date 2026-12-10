using Cinder.Core;

namespace Cinder.Tests;

public class PaintMapTests
{
    [Fact]
    public void Image_is_the_canvas_fitted_and_centered()
    {
        var ui = new PaintUi();
        var win = new Box(0, 0, 1920, 1080);
        Assert.Equal(new Box(104, 103, 1568, 928), PaintMap.Canvas(win, ui));
        var image = PaintMap.Image(win, ui, 800, 600);
        Assert.Equal(new Box(488, 267, 800, 600), image);
        Assert.Equal((488, 267), PaintMap.Screen(image, 0, 0));
        Assert.Equal((1287, 866), PaintMap.Screen(image, 1000, 1000));
        Assert.Equal((888, 567), PaintMap.Screen(image, 500, 500));
        Assert.Equal((1287, 267), PaintMap.Screen(image, 5000, -4));
        var big = PaintMap.Image(win, ui, 1600, 1200);
        Assert.Equal((1213, 909), (big.W, big.H));
    }

    [Fact]
    public void Insets_are_configurable_and_follow_the_window_position()
    {
        var ui = new PaintUi(Left: 0, Top: 0, Right: 0, Bottom: 0, Fit: 1.0);
        var image = PaintMap.Image(new Box(100, 50, 400, 400), ui, 800, 400);
        Assert.Equal(new Box(100, 150, 400, 200), image);
    }

    static byte[] Frame(int w, int h, int x, int y, int iw, int ih)
    {
        using var bitmap = new SkiaSharp.SKBitmap(w, h);
        bitmap.Erase(new SkiaSharp.SKColor(250, 250, 250));
        for (var j = y; j < y + ih; j++)
            for (var i = x; i < x + iw; i++) bitmap.SetPixel(i, j, SkiaSharp.SKColors.White);
        using var data = SkiaSharp.SKImage.FromBitmap(bitmap).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void Detect_finds_the_white_image_and_refuses_odd_shapes()
    {
        var ui = new PaintUi();
        var win = new Box(0, 27, 1920, 1053);
        Assert.Equal(new Box(298, 131, 1180, 885), PaintMap.Detect(Frame(1920, 1080, 298, 131, 1180, 885), win, ui, 1600, 1200));
        Assert.Null(PaintMap.Detect(Frame(1920, 1080, 298, 131, 1180, 400), win, ui, 1600, 1200));
        Assert.Null(PaintMap.Detect("not a png"u8.ToArray(), win, ui, 800, 600));
    }
}

public partial class DesktopTests
{
    const string PintaBox = "  Absolute upper-left X:  0\n  Absolute upper-left Y:  0\n  Width: 1920\n  Height: 1080\n";

    (ToolRig Rig, Cinder.Core.Desktop Desk, FakeDesktopRunner Runner) MakePaint()
    {
        var (r, d, runner) = Make();
        d.Rng = () => 0.5;
        d.PicturesFolder = Path.Join(tmp, "Pictures");
        var dialogs = 0;
        runner.Hook = a => a[0] == "xwininfo" && a[2] == "0x00000010" ? PintaBox : a[0] == "xdotool" && a[1] == "search" && a[^1] == "New Image" ? (dialogs++ % 2 == 0 ? "55\n" : "") : null;
        return (r, d, runner);
    }

    static void Open(ToolRig r) => Assert.StartsWith("opened a new 800x600 picture in Pinta", Do(r, "paint_open", new { }));

    [Fact]
    public void Paint_do_takes_the_names_a_small_model_guesses()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        Assert.Equal("using the brush", Do(r, "paint_do", new { action = "brush" }));
        Assert.Equal("using the line", Do(r, "paint_do", new { action = "tool", tool = "line" }));
    }

    [Fact]
    public void Paint_do_opens_pinta_and_a_picture_by_itself()
    {
        var (r, _, runner) = MakePaint();
        Assert.Equal("undid 1", Do(r, "paint_do", new { action = "undo" }));
        Assert.Equal([["pinta"]], runner.Spawned);
        Assert.Contains(["xdotool", "key", "ctrl+n"], runner.Did("xdotool"));
    }

    [Fact]
    public void Pen_and_marker_are_tools_too()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("using the pencil", Do(r, "paint_do", new { action = "pen" }));
        Assert.Equal("using the brush", Do(r, "paint_do", new { action = "tool", name = "marker" }));
        Assert.Equal("using the pencil", Do(r, "paint_do", new { action = "tool", tool = "pen" }));
        Assert.Equal([Click(26, 504), Click(26, 461), Click(26, 504)], runner.Did("xdotool"));
    }

    static byte[] Blank()
    {
        using var bitmap = new SkiaSharp.SKBitmap(1920, 1080);
        bitmap.Erase(SkiaSharp.SKColors.White);
        using var data = SkiaSharp.SKImage.FromBitmap(bitmap).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void A_shape_is_confirmed_finalized_before_the_next_step()
    {
        var (r, d, runner) = MakePaint();
        d.PaintShot = () => Task.FromResult(Blank());
        Open(r);
        var inner = runner.Hook;
        var reads = 0;
        runner.Hook = a => a[0] == "tesseract" ? (++reads < 3 ? "New Image\nOpen Curve Shape Added\n" : "New Image\nOpen Curve Shape Added\nFinalized\n") : inner?.Invoke(a);
        runner.Calls.Clear();
        Assert.Equal("drew a line", Do(r, "paint_do", new { action = "shape", kind = "line", x1 = 0, y1 = 0, x2 = 1000, y2 = 1000 }));
        Assert.Equal(3, reads);
        Assert.Equal(1, runner.Did("xdotool").Count(c => c.SequenceEqual(["xdotool", "key", "Return"])));
    }

    static byte[] Swatch(int r, int g, int b)
    {
        using var bitmap = new SkiaSharp.SKBitmap(1920, 1080);
        bitmap.Erase(SkiaSharp.SKColors.White);
        for (var x = 12; x < 30; x++)
            for (var y = 1038; y < 1054; y++) bitmap.SetPixel(x, y, new SkiaSharp.SKColor((byte)r, (byte)g, (byte)b));
        using var data = SkiaSharp.SKImage.FromBitmap(bitmap).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void Color_is_checked_on_the_swatch_and_retried()
    {
        var (r, d, runner) = MakePaint();
        d.PaintShot = () => Task.FromResult(Swatch(255, 255, 255));
        Open(r);
        var inner = runner.Hook!;
        runner.Hook = a => a[0] == "xdotool" && a[1] == "search" && a[^1] == "Color Picker" ? "77\n" : a[0] == "xwininfo" && a[2] != "0x00000010" ? "  Absolute upper-left X:  600\n  Absolute upper-left Y:  300\n  Width: 690\n  Height: 460\n" : inner(a);
        runner.Calls.Clear();
        Assert.Contains("couldn't set the color to #ff0000", Do(r, "paint_do", new { action = "color", hex = "ff0000" }));
    }

    [Fact]
    public void Color_passes_when_the_swatch_shows_it()
    {
        var (r, d, runner) = MakePaint();
        d.PaintShot = () => Task.FromResult(Swatch(255, 0, 0));
        Open(r);
        var n = 0;
        var inner = runner.Hook!;
        runner.Hook = a => a[0] == "xdotool" && a[1] == "search" && a[^1] == "Color Picker" ? (n++ % 2 == 0 ? "77\n" : "") : a[0] == "xwininfo" && a[2] != "0x00000010" ? "  Absolute upper-left X:  600\n  Absolute upper-left Y:  300\n  Width: 690\n  Height: 460\n" : inner(a);
        Assert.Equal("color is #ff0000 now", Do(r, "paint_do", new { action = "color", hex = "ff0000" }));
    }

    [Fact]
    public void An_unconfirmed_shape_is_committed_again_before_the_color_changes()
    {
        var (r, d, runner) = MakePaint();
        d.PaintShot = () => Task.FromResult(Blank());
        Open(r);
        var inner = runner.Hook;
        runner.Hook = a => a[0] == "tesseract" ? "Open Curve Shape Added\n" : inner?.Invoke(a);
        Do(r, "paint_do", new { action = "shape", kind = "line", x1 = 0, y1 = 0, x2 = 1000, y2 = 1000 });
        runner.Calls.Clear();
        runner.Hook = a => a[0] == "tesseract" ? "Finalized\n" : inner?.Invoke(a);
        Do(r, "paint_do", new { action = "tool", name = "brush" });
        Assert.Equal(["xdotool", "key", "Return"], runner.Did("xdotool")[0]);
    }

    [Fact]
    public void Paint_open_launches_pinta_and_makes_a_new_picture()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        Assert.Equal([["pinta"]], runner.Spawned);
        Assert.Equal([
            ["wmctrl", "-i", "-r", "0x00000010", "-b", "add,maximized_vert,maximized_horz"],
            ["wmctrl", "-i", "-a", "0x00000010"],
        ], runner.Did("wmctrl"));
        Assert.Equal([
            ["xdotool", "key", "ctrl+n"],
            ["xdotool", "search", "--name", "New Image"],
            ["xdotool", "key", "ctrl+a"],
            ["xdotool", "type", "--delay", "12", "--", "800"],
            ["xdotool", "key", "Tab"],
            ["xdotool", "key", "ctrl+a"],
            ["xdotool", "type", "--delay", "12", "--", "600"],
            ["xdotool", "key", "Return"],
            ["xdotool", "search", "--name", "New Image"],
            ["xdotool", "key", "ctrl+b"],
            Click(26, 504),
        ], runner.Did("xdotool"));
    }

    [Fact]
    public void Paint_open_closes_old_scratch_tabs_and_discards_changes()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        var titles = new Queue<string>(["Unsaved Image 4* - Pinta", "Unsaved Image 3 - Pinta", "Pinta"]);
        var inner = runner.Hook;
        runner.Hook = a => a[0] == "xdotool" && a[1] == "getactivewindow" && a.Count == 3 ? titles.Dequeue() : inner?.Invoke(a);
        runner.Calls.Clear();
        Open(r);
        Assert.Equal([
            ["xdotool", "key", "ctrl+w"],
            ["xdotool", "key", "Tab"],
            ["xdotool", "key", "Return"],
            ["xdotool", "key", "ctrl+w"],
            ["xdotool", "key", "ctrl+n"],
        ], runner.Did("xdotool").Take(5).ToList());
    }

    [Fact]
    public void Paint_open_reuses_a_running_pinta_and_takes_a_size()
    {
        var (r, _, runner) = MakePaint();
        runner.GeometryText += "0x00000010  0 0 0 1000 700 pinta.Pinta  cinder-host Unsaved Image 1 - Pinta\n";
        Assert.StartsWith("opened a new 300x200 picture", Do(r, "paint_open", new { width = 300, height = 200 }));
        Assert.Empty(runner.Spawned);
        Assert.Contains(["xdotool", "type", "--delay", "12", "--", "300"], runner.Did("xdotool"));
    }

    [Fact]
    public void Paint_open_says_so_when_pinta_never_shows_up()
    {
        var runner = new FakeDesktopRunner();
        var rig = new ToolRig();
        rig.Add(new Cinder.Core.Desktop(rig.Memory, rig.Platform, runner, Path.Join(tmp, "missing.json"), sleep: _ => Task.CompletedTask, launch: _ => Task.CompletedTask));
        Assert.Contains("Pinta didn't open", Do(rig, "paint_open", new { }));
        Assert.Empty(runner.Did("xdotool"));
    }

    static List<string> Click(int x, int y) => ["xdotool", "mousemove", Py.Str(x + 3), Py.Str(y + 3), "sleep", "0.1", "mousemove", Py.Str(x), Py.Str(y), "sleep", "0.25", "click", "1"];

    [Fact]
    public void Tools_are_picked_by_clicking_their_buttons()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        foreach (var (name, y) in new[] { ("pencil", 504), ("brush", 461), ("eraser", 547), ("line", 762), ("rectangle", 805), ("ellipse", 891), ("fill", 590), ("text", 719), ("picker", 676), ("paintbrush", 461), ("circle", 891) })
        {
            runner.Calls.Clear();
            Assert.StartsWith("using the", Do(r, "paint_do", new { action = "tool", name }));
            Assert.Equal([Click(26, y)], runner.Did("xdotool"));
        }
        Assert.Contains("tool is one of", Do(r, "paint_do", new { action = "tool", name = "laser" }));
    }

    [Fact]
    public void Picker_can_click_a_spot()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("picked the color at 500,500", Do(r, "paint_do", new { action = "tool", name = "picker", x = 500, y = 500 }));
        Assert.Equal([Click(26, 676), Click(888, 567)], runner.Did("xdotool"));
    }

    [Fact]
    public void Size_types_into_the_width_box()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        Do(r, "paint_do", new { action = "tool", name = "brush" });
        runner.Calls.Clear();
        Assert.Equal("brush size 5", Do(r, "paint_do", new { action = "size", n = 5 }));
        Assert.Equal([Click(200, 69), ["xdotool", "key", "ctrl+a"], ["xdotool", "type", "--delay", "12", "--", "5"], ["xdotool", "key", "Tab"]], runner.Did("xdotool"));
        Assert.Equal("brush size 50", Do(r, "paint_do", new { action = "size", n = 900 }));
        Do(r, "paint_do", new { action = "tool", name = "pencil" });
        runner.Calls.Clear();
        Assert.Contains("switched to the brush", Do(r, "paint_do", new { action = "size", n = 3 }));
        Assert.Equal(Click(26, 461), runner.Did("xdotool")[0]);
    }

    [Fact]
    public void Stroke_drags_slowly_through_the_mapped_points()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("drew a stroke through 3 points", Do(r, "paint_do", new { action = "stroke", points = new[] { new[] { 0, 0 }, new[] { 500, 500 }, new[] { 1000, 0 } } }));
        var drag = Assert.Single(runner.Did("xdotool"));
        Assert.Equal(["xdotool", "mousemove", "491", "270", "sleep", "0.1", "mousemove", "488", "267", "sleep", "0.2", "mousedown", "1"], drag.Take(13));
        Assert.Equal(["mouseup", "1"], drag.TakeLast(2));
        var moves = Enumerable.Range(0, drag.Count - 2).Where(i => drag[i] == "mousemove").Select(i => (int.Parse(drag[i + 1]), int.Parse(drag[i + 2]))).ToList();
        Assert.True(moves.Count > 20);
        Assert.Equal((488, 267), moves[1]);
        Assert.Contains((888, 567), moves);
        Assert.Equal((1287, 267), moves[^1]);
        Assert.All(moves, m => Assert.True(m.Item1 >= 488 && m.Item1 <= 1290 && m.Item2 >= 267 && m.Item2 <= 870));
        Assert.All(Enumerable.Range(0, drag.Count).Where(i => drag[i] == "sleep" && i > 15 && i < drag.Count - 4), i => Assert.Equal("0.06", drag[i + 1]));
    }

    [Fact]
    public void Stroke_switches_off_shape_tools_and_checks_its_points()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        Do(r, "paint_do", new { action = "tool", name = "fill" });
        runner.Calls.Clear();
        Assert.EndsWith("(switched to the pencil)", Do(r, "paint_do", new { action = "stroke", points = new[] { new[] { 10, 10 }, new[] { 20, 20 } } }));
        Assert.Equal(Click(26, 504), runner.Did("xdotool")[0]);
        runner.Calls.Clear();
        Assert.Contains("0 to 1000", Do(r, "paint_do", new { action = "stroke", points = new[] { new[] { 10, 10 }, new[] { 2000, 20 } } }));
        Assert.Contains("points is a list", Do(r, "paint_do", new { action = "stroke" }));
        Assert.Contains("each point is a pair", Do(r, "paint_do", new { action = "stroke", points = new[] { 5 } }));
        Assert.Empty(runner.Did("xdotool"));
    }

    [Fact]
    public void A_single_point_is_a_dot()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Do(r, "paint_do", new { action = "stroke", points = new[] { new[] { 500, 500 } } });
        var drag = Assert.Single(runner.Did("xdotool"));
        Assert.Equal(2, drag.Count(x => x == "mousemove"));
        Assert.Contains("mousedown", drag);
        Assert.Equal("mouseup", drag[^2]);
    }

    [Fact]
    public void Human_strokes_glide_to_the_start_first()
    {
        var (r, d, runner) = MakePaint();
        d.Human = true;
        Open(r);
        runner.Hook = a => a[0] == "xdotool" && a[1] == "getmouselocation" ? "x:900 y:900 screen:0 window:0" : a[0] == "xwininfo" ? PintaBox : null;
        runner.Calls.Clear();
        Do(r, "paint_do", new { action = "stroke", points = new[] { new[] { 0, 0 }, new[] { 1000, 1000 } } });
        var calls = runner.Did("xdotool").Where(c => c[1] != "getmouselocation").ToList();
        Assert.Equal(2, calls.Count);
        Assert.DoesNotContain("mousedown", calls[0]);
        Assert.Equal(["mousemove", "488", "267"], calls[0].TakeLast(3));
        Assert.Contains("mousedown", calls[1]);
    }

    [Fact]
    public void Shapes_set_the_fill_style_drag_then_confirm_with_return()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("drew a rectangle", Do(r, "paint_do", new { action = "shape", kind = "rectangle", x1 = 0, y1 = 0, x2 = 1000, y2 = 1000 }));
        var calls = runner.Did("xdotool");
        Assert.Equal([Click(26, 805), Click(420, 69), Click(395, 122)], calls.Take(3));
        Assert.Contains("mousedown", calls[3]);
        Assert.Equal(["xdotool", "key", "Return"], calls[4]);
        Assert.Equal(Click(26, 246), calls[5]);
        Assert.Equal(6, calls.Count);
        runner.Calls.Clear();
        Assert.Equal("drew a filled ellipse", Do(r, "paint_do", new { action = "shape", kind = "oval", x1 = 100, y1 = 100, x2 = 900, y2 = 900, filled = true }));
        calls = runner.Did("xdotool");
        Assert.Equal([Click(26, 891), Click(420, 69), Click(395, 154)], calls.Take(3));
        Assert.Equal(["xdotool", "key", "Return"], calls[4]);
        runner.Calls.Clear();
        Do(r, "paint_do", new { action = "shape", kind = "line", x1 = 0, y1 = 0, x2 = 1000, y2 = 1000, filled = true });
        var line = runner.Did("xdotool");
        Assert.Equal(Click(26, 762), line[0]);
        Assert.Equal(4, line.Count);
        Assert.Contains("kind is line, rectangle or ellipse", Do(r, "paint_do", new { action = "shape", kind = "star", x1 = 0, y1 = 0, x2 = 1, y2 = 1 }));
    }

    [Fact]
    public void Fill_and_text_click_then_type()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("filled the area at 500,500", Do(r, "paint_do", new { action = "fill", x = 500, y = 500 }));
        Assert.Equal([Click(26, 590), Click(888, 567)], runner.Did("xdotool"));
        runner.Calls.Clear();
        Assert.Equal("wrote 'hi mom'", Do(r, "paint_do", new { action = "text", x = 500, y = 500, text = "hi\nmom" }));
        Assert.Equal([
            Click(26, 719),
            Click(205, 69),
            ["xdotool", "mousemove", "891", "570", "sleep", "0.1", "mousemove", "888", "567", "sleep", "0.5", "click", "1"],
            ["xdotool", "type", "--delay", "40", "--", "hi mom"],
            ["xdotool", "key", "Escape"],
        ], runner.Did("xdotool").Where(c => c[1] != "search").ToList());
        runner.Calls.Clear();
        Assert.Contains("secret", Do(r, "paint_do", new { action = "text", x = 1, y = 1, text = "hunter2-real-token" }));
        Assert.Empty(runner.Did("xdotool"));
    }

    [Fact]
    public void Undo_and_clear()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Equal("undid 3", Do(r, "paint_do", new { action = "undo", n = 3 }));
        Assert.Equal([["xdotool", "key", "--repeat", "3", "--delay", "60", "ctrl+z"]], runner.Did("xdotool"));
        runner.Calls.Clear();
        Assert.StartsWith("cleared the picture", Do(r, "paint_do", new { action = "clear" }));
        Assert.Contains(["xdotool", "key", "ctrl+n"], runner.Did("xdotool"));
        Assert.Contains(["xdotool", "type", "--delay", "12", "--", "800"], runner.Did("xdotool"));
    }

    [Fact]
    public void Color_opens_the_dialog_types_the_hex_and_clicks_ok()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        var searches = 0;
        runner.Hook = a =>
        {
            if (a[0] == "xwininfo") return a[2] == "0x00000010" ? PintaBox : "  Absolute upper-left X:  600\n  Absolute upper-left Y:  300\n  Width: 690\n  Height: 460\n";
            if (a[0] == "xdotool" && a[1] == "search") return ++searches == 1 ? "77\n" : "";
            return null;
        };
        runner.Calls.Clear();
        Assert.Equal("color is #ff8800 now", Do(r, "paint_do", new { action = "color", hex = "#FF8800" }));
        Assert.Equal([
            Click(20, 1046),
            ["xdotool", "search", "--onlyvisible", "--name", "Color Picker"],
            Click(1056, 398),
            ["xdotool", "key", "ctrl+a"],
            ["xdotool", "type", "--delay", "80", "--", "ff8800"],
            Click(1229, 346),
            ["xdotool", "search", "--onlyvisible", "--name", "Color Picker"],
            Click(26, 504),
        ], runner.Calls.Where(c => c[0] == "xdotool" && c[1] is not ("getdisplaygeometry" or "getactivewindow")).ToList());
        searches = 0;
        Assert.Equal("color is #aabbcc now", Do(r, "paint_do", new { action = "color", hex = "abc" }));
        Assert.Contains("hex is a color", Do(r, "paint_do", new { action = "color", hex = "red" }));
    }

    [Fact]
    public void Color_gives_up_honestly_when_the_dialog_does_not_open_or_close()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Contains("couldn't set the color to #112233", Do(r, "paint_do", new { action = "color", hex = "112233" }));
        runner.Hook = a => a[0] == "xwininfo" ? PintaBox : a[0] == "xdotool" && a[1] == "search" ? "77\n" : null;
        runner.Calls.Clear();
        Assert.Contains("couldn't set the color", Do(r, "paint_do", new { action = "color", hex = "112233" }));
        Assert.Equal(["xdotool", "key", "Escape"], runner.Did("xdotool")[^1]);
    }

    [Fact]
    public void Save_copies_the_picture_through_the_clipboard_into_a_file()
    {
        var (r, d, runner) = MakePaint();
        Open(r);
        var inner = runner.Hook;
        runner.Hook = a =>
        {
            if (a[0] == "sh") File.WriteAllText(a[2].Split('\'')[1], "png");
            return inner?.Invoke(a);
        };
        runner.Calls.Clear();
        var folder = Path.Join(tmp, "Pictures");
        var path = Path.Join(folder, "my-heart.png");
        Assert.Equal(Py.F("saved the picture as %s", path), Do(r, "paint_do", new { action = "save", name = "my heart.PNG" }));
        Assert.Equal([["xdotool", "key", "ctrl+a"], ["xdotool", "key", "ctrl+c"], ["xdotool", "key", "ctrl+shift+a"]], runner.Did("xdotool"));
        Assert.Equal([["sh", "-c", Py.F("xclip -selection clipboard -t image/png -o > '%s' || rm -f '%s'", path, path)]], runner.Did("sh"));
        Assert.EndsWith("my-heart-2.png", Do(r, "paint_do", new { action = "save", name = "my heart" }));
        Assert.EndsWith("drawing.png", Do(r, "paint_do", new { action = "save" }));
        _ = d;
    }

    [Fact]
    public void Save_reports_a_missing_file()
    {
        var (r, _, runner) = MakePaint();
        Open(r);
        runner.Calls.Clear();
        Assert.Contains("couldn't confirm the save", Do(r, "paint_do", new { action = "save", name = "ghost" }));
        Assert.Equal(4, runner.Did("sh").Count);
    }

    [Fact]
    public void Paint_respects_the_off_switch_and_bad_actions()
    {
        var (r, _, runner) = MakePaint();
        Assert.Contains("action is one of", Do(r, "paint_do", new { action = "teleport" }));
        Cinder.Core.Desktop.DesktopCommand(r.Memory, true, "off");
        Assert.Contains("off right now", Do(r, "paint_open", new { }));
        Assert.Contains("off right now", Do(r, "paint_do", new { action = "undo" }));
        Assert.Empty(runner.Spawned);
        Assert.Empty(runner.Did("xdotool"));
    }

    [Fact]
    public void Paint_tools_are_offered_on_paint_words_or_when_pinta_is_open()
    {
        var names = (string text, bool open) => Tools.Offered(text, false, open).Select(t => (string)t!["function"]!["name"]!).ToHashSet();
        Assert.Subset(names("draw me a heart", false), Tools.Paint);
        Assert.Subset(names("lets do some art", false), Tools.Paint);
        Assert.Contains("desktop_look", names("sketch something", false));
        Assert.Empty(Tools.Paint.Intersect(names("what's for dinner", false)));
        Assert.Subset(names("what's for dinner", true), Tools.Paint);
        Assert.Contains("generate_image", names("draw me a heart", false));
    }
}
