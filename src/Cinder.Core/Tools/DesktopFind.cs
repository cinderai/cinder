using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Cinder.Core;

public sealed record Spot(bool Found, long X, long Y, string Why = "");

public static class Screens
{
    public const int Cols = 24;
    public const int Rows = 14;
    public const double SameBelow = 3.0;
    static readonly Regex Hex = new("^[0-9A-Fa-f]+$", RegexOptions.Compiled);

    public static string Print(byte[] image)
    {
        try
        {
            using var bmp = SKBitmap.Decode(image);
            if (bmp == null) return Fallback(image);
            using var small = bmp.Resize(new SKImageInfo(Cols, Rows, SKColorType.Gray8), SKSamplingOptions.Default);
            if (small == null) return Fallback(image);
            return Convert.ToHexString(small.Bytes);
        }
        catch (Exception err) when (err is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return Fallback(image);
        }
    }

    static string Fallback(byte[] image) => "h" + Convert.ToHexString(SHA1.HashData(image));

    public static bool Same(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a[0] == 'h' || b[0] == 'h' || a.Length != b.Length) return a == b;
        if (!Hex.IsMatch(a) || !Hex.IsMatch(b) || a.Length % 2 != 0) return a == b;
        var x = Convert.FromHexString(a);
        var y = Convert.FromHexString(b);
        var sum = 0.0;
        for (var i = 0; i < x.Length; i++) sum += Math.Abs(x[i] - y[i]);
        return sum / x.Length < SameBelow;
    }
}

public partial class Desktop
{
    public const int SendWidth = 1280;
    public const double SettleSeconds = 1.2;
    static readonly Regex SearchText = new(@"^[\p{L}\p{N} '!:&.,\-]{1,60}$", RegexOptions.Compiled);

    public Func<byte[], string, Task<string>>? Locate { get; set; }

    public static string LocateAsk(string what, long w, long h) =>
        Py.F("This is a screenshot, %d pixels wide and %d tall. Find this on it: %s. Reply with ONLY JSON like {\"found\":true,\"x\":640,\"y\":360} where x and y are the pixel coordinates of the middle of that thing in this picture, or {\"found\":false} if you cannot see it. Never guess a spot for something that is not visible.", w, h, what);

    public static Spot ParseSpot(string reply, long imgW, long imgH, long screenW, long screenH)
    {
        var a = reply.IndexOf('{');
        var b = reply.LastIndexOf('}');
        if (a < 0 || b <= a) return new Spot(false, 0, 0, "no answer");
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(reply[a..(b + 1)]);
        }
        catch (System.Text.Json.JsonException)
        {
            return new Spot(false, 0, 0, "unreadable answer");
        }
        if (node is not JsonObject o) return new Spot(false, 0, 0, "unreadable answer");
        if (o["found"] is JsonValue fv && fv.TryGetValue<bool>(out var found) && !found) return new Spot(false, 0, 0, "not visible");
        double x, y;
        var box = o["bbox"] as JsonArray ?? o["bbox_2d"] as JsonArray ?? o["box"] as JsonArray;
        if (box is { Count: 4 })
        {
            var n = box.Select(Number).ToList();
            if (n.Any(double.IsNaN)) return new Spot(false, 0, 0, "bad box");
            x = (n[0] + n[2]) / 2;
            y = (n[1] + n[3]) / 2;
        }
        else
        {
            x = Number(o["x"]);
            y = Number(o["y"]);
        }
        if (double.IsNaN(x) || double.IsNaN(y)) return new Spot(false, 0, 0, "no coordinates");
        if (x <= 1 && y <= 1)
        {
            x *= imgW;
            y *= imgH;
        }
        if ((x > imgW || y > imgH) && x <= screenW && y <= screenH)
        {
            return new Spot(true, (long)Math.Round(x), (long)Math.Round(y));
        }
        if (x < 0 || y < 0 || x > imgW * 1.02 || y > imgH * 1.02) return new Spot(false, 0, 0, "off the picture");
        var px = (long)Math.Round(x * screenW / Math.Max(1, imgW));
        var py = (long)Math.Round(y * screenH / Math.Max(1, imgH));
        return new Spot(true, Math.Clamp(px, 0, screenW - 1), Math.Clamp(py, 0, screenH - 1));
    }

    static double Number(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d) && !double.IsInfinity(d)) return d;
            if (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p)) return p;
        }
        return double.NaN;
    }

    static (byte[] Jpeg, long W, long H) Prepare(byte[] png, long screenW, long screenH)
    {
        try
        {
            using var bmp = SKBitmap.Decode(png);
            if (bmp == null) return (png, screenW, screenH);
            var w = Math.Min(SendWidth, bmp.Width);
            var h = Math.Max(1, bmp.Height * w / Math.Max(1, bmp.Width));
            using var small = w == bmp.Width ? bmp.Copy() : bmp.Resize(new SKImageInfo(w, h), SKSamplingOptions.Default);
            using var image = SKImage.FromBitmap(small);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            return (data.ToArray(), w, h);
        }
        catch (Exception err) when (err is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return (png, screenW, screenH);
        }
    }

    public async Task<Spot> FindSpot(byte[] png, string what)
    {
        if (Locate == null) throw new ValueError("I can't look at pictures right now, use desktop_look and click text instead");
        var (sw, sh) = await ScreenSize();
        var (jpeg, w, h) = Prepare(png, sw, sh);
        string reply;
        try
        {
            reply = await Locate(jpeg, LocateAsk(what, w, h));
        }
        catch (Exception err) when (err is PyError or HttpRequestException or TaskCanceledException)
        {
            throw new ValueError("the picture model didn't answer: " + Short(err is PyError p ? p.PyStr : err.Message, 80));
        }
        return ParseSpot(reply, w, h, sw, sh);
    }

    public async Task<(Spot Spot, string How)> Find(byte[] png, List<Row> lines, string what)
    {
        var hits = what.Length <= 40 ? FindText(lines, what) : [];
        if (hits.Count == 1) return (new Spot(true, hits[0].Long("x"), hits[0].Long("y")), "its text");
        return (await FindSpot(png, what), "the picture model");
    }

    public async Task<string> ClickDescribed(string what, string button = "left")
    {
        var (png, lines) = await Capture();
        var (spot, how) = await Find(png, lines, what);
        if (!spot.Found) throw new ValueError(Py.F("couldn't see %r on the screen (%s). Look again, scroll, or open the right page first", Short(what, 60), spot.Why));
        await Press(spot.X, spot.Y, button);
        await sleep(SettleSeconds);
        var after = await Shot();
        var changed = !Screens.Same(Screens.Print(png), Screens.Print(after));
        return Py.F("clicked %r at %d,%d (found by %s), the screen %s", Short(what, 60), spot.X, spot.Y, how, changed ? "changed" : "did NOT change, it may have missed, try another way");
    }

    public async Task<string?> ClickDesc(RunContext ctx, object? description, object? button = null)
    {
        var what = Py.Strip(Py.Str(description));
        if (what.Length == 0) return "say what to click, like the green Play button";
        var refused = Gate(ctx, "desktop_click_desc", Short(what, 60));
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        return await ClickDescribed(what, Py.Str(button ?? "left"));
    }

    public async Task<string?> FindDesc(RunContext ctx, object? description)
    {
        var what = Py.Strip(Py.Str(description));
        if (what.Length == 0) return "say what to find";
        var refused = Gate(ctx, "desktop_find", Short(what, 60));
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        var (png, lines) = await Capture();
        var (spot, how) = await Find(png, lines, what);
        return spot.Found ? Py.F("%r is at %d,%d (found by %s), nothing clicked", Short(what, 60), spot.X, spot.Y, how) : Py.F("%r is not visible (%s)", Short(what, 60), spot.Why);
    }

    public static string? SearchBlocked()
    {
        if (Launchers.OtherKind == "roblox") return "I don't use the search bar in roblox, use roblox_play with the game's name, it finds it and asks ned if it's new";
        if (Steam.Playing) return "I'm not typing while I'm in a game, chat stays off";
        return null;
    }

    public string CheckSearch(string text)
    {
        if (SearchBlocked() is { } blocked) throw new ValueError(blocked);
        if (!SearchText.IsMatch(text)) throw new ValueError("a search is up to 60 letters, numbers and spaces");
        CheckTyping(text);
        return text;
    }

    public async Task<string?> SearchBox(RunContext ctx, object? query)
    {
        var text = Py.Strip(Py.Str(query));
        try
        {
            CheckSearch(text);
        }
        catch (ValueError err)
        {
            return Refuse(ctx, "desktop_search", "<blocked>", Py.F("error: %s", err.PyStr));
        }
        var refused = Gate(ctx, "desktop_search", text);
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        return await DoSearch(text);
    }

    public Task<string> DoSearchChecked(string text) => DoSearch(CheckSearch(text));

    public async Task<string> DoSearch(string text)
    {
        var (png, lines) = await Capture();
        var hits = FindText(lines, "search");
        Spot spot;
        if (hits.Count > 0) spot = new Spot(true, hits[0].Long("x"), hits[0].Long("y"));
        else spot = await FindSpot(png, "the search box or search field");
        if (!spot.Found) throw new ValueError("I can't see a search box here. Open the launcher's home or library first and look again");
        await Press(spot.X, spot.Y);
        await sleep(0.4);
        await Xdo(["key", "ctrl+a"]);
        await Xdo(["type", "--delay", "20", "--", text], timeout: 20);
        await Xdo(["key", "Return"]);
        await sleep(2.5);
        var (_, after) = await Capture();
        var seen = string.Join("; ", after.Take(25).Select(l => Py.F("(%d,%d) %s", l.Long("x"), l.Long("y"), Short(l.Str("text"), 50))));
        return Py.F("searched %r. %s\nnow on screen: %s\nnext click the result with desktop_click_text or desktop_click_desc", text, Py.RStrip(Untrusted, "\n"), seen.Length > 0 ? seen : "no readable text yet, wait and look");
    }

    public async Task<string?> ScrollTo(RunContext ctx, object? text, object? direction = null, object? click = null)
    {
        var want = Py.Strip(Py.Str(text));
        if (want.Length == 0) return "say which text to scroll to";
        var dir = Py.Lower(Py.Str(direction ?? "down"));
        if (!Scrolls.TryGetValue(dir, out var number)) throw new ValueError("direction is up, down, left or right");
        var refused = Gate(ctx, "desktop_scroll_to", Short(want, 60));
        if (!string.IsNullOrEmpty(refused)) return refused;
        if (await SteamGuard.Blocked() is { } login) return login;
        var (w, h) = await ScreenSize();
        await Xdo(["mousemove", "--sync", Py.Str(w / 2), Py.Str(h / 2)]);
        for (var i = 0; i < 8; i++)
        {
            var (_, lines) = await Capture();
            var hits = FindText(lines, want);
            if (hits.Count > 0)
            {
                var hit = hits[0];
                if (!Py.Truthy(click)) return Py.F("found %r at %d,%d after %d scrolls", Short(want, 60), hit.Long("x"), hit.Long("y"), i);
                await Press(hit.Long("x"), hit.Long("y"));
                return Py.F("found and clicked %r at %d,%d after %d scrolls", Short(want, 60), hit.Long("x"), hit.Long("y"), i);
            }
            await Xdo(["click", "--repeat", "5", Py.Str(number)]);
            await sleep(0.8);
        }
        return Py.F("scrolled %s 8 times and never saw %r, try another direction or a search", dir, Short(want, 60));
    }

    public async Task<string> ClickScreenCenter()
    {
        var (w, h) = await ScreenSize();
        await Press(w / 2, h / 2);
        return "clicked the middle";
    }
}
