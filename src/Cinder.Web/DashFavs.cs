using System.Text.Json.Nodes;
using Cinder.Core;
using SkiaSharp;

namespace Cinder.Web;

public static class Favs
{
    public static readonly PyRegex FavId = Py.Re(@"^[0-9a-f]{16}$");
    public static readonly Dictionary<string, string> FavTypes = new() { ["png"] = "image/png", ["jpg"] = "image/jpeg" };
    public const int PerPage = 60;
    public const int ThumbSet = 360;
    public static readonly string[] Sources = ["discord", "gallery", "test"];

    public static SKBitmap OpenImage(byte[] blob)
    {
        SKBitmap? img;
        try
        {
            img = SKBitmap.Decode(blob);
        }
        catch (Exception)
        {
            img = null;
        }
        if (img == null) throw new ValueError("can't read that picture");
        using (img)
        {
            var flat = new SKBitmap(new SKImageInfo(img.Width, img.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(flat);
            canvas.Clear(new SKColor(14, 16, 20));
            canvas.DrawBitmap(img, 0, 0);
            return flat;
        }
    }

    public static byte[] Encode(SKBitmap img, SKEncodedImageFormat format, int quality)
    {
        using var image = SKImage.FromBitmap(img);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    public static byte[] Jpeg(SKBitmap img, int quality = 70) => Encode(img, SKEncodedImageFormat.Jpeg, quality);

    static int RoundAspect(double number, Func<int, double> key)
    {
        var low = (int)Math.Floor(number);
        var high = (int)Math.Ceiling(number);
        var pick = key(high) < key(low) ? high : low;
        return Math.Max(pick, 1);
    }

    public static (int W, int H)? ThumbSize(int width, int height, int x = ThumbSet, int y = ThumbSet)
    {
        if (x >= width && y >= height) return null;
        var aspect = (double)width / height;
        if ((double)x / y >= aspect)
            x = RoundAspect(y * aspect, n => Math.Abs(aspect - (double)n / y));
        else
        {
            var fx = x;
            y = RoundAspect(fx / aspect, n => n == 0 ? 0 : Math.Abs(aspect - (double)fx / n));
        }
        return (x, y);
    }

    static SKBitmap Resize(SKBitmap img, int w, int h)
    {
        var output = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        img.ScalePixels(output, new SKSamplingOptions(SKCubicResampler.CatmullRom));
        return output;
    }

    public static byte[] Thumb(byte[] blob)
    {
        var img = OpenImage(blob);
        try
        {
            if (ThumbSize(img.Width, img.Height) is { } size && (size.W != img.Width || size.H != img.Height))
            {
                var small = Resize(img, size.W, size.H);
                img.Dispose();
                img = small;
            }
            return Jpeg(img);
        }
        finally
        {
            img.Dispose();
        }
    }

    public static (byte[] Data, string Ext) CleanCopy(byte[] blob)
    {
        var kind = WebTools.Sniff(blob);
        using var img = OpenImage(blob);
        if (kind == "jpeg") return (Encode(img, SKEncodedImageFormat.Jpeg, 95), "jpg");
        return (Encode(img, SKEncodedImageFormat.Png, 100), "png");
    }
}

public sealed class Favorites
{
    public Favorites(string folder, int maxCount = 500, long maxBytes = 2L * 1024 * 1024 * 1024, Func<double>? clock = null, ISecrets? secrets = null)
    {
        Folder = folder;
        Thumbs = Path.Join(folder, "thumbs");
        MaxCount = maxCount;
        MaxBytes = maxBytes;
        Clock = clock ?? SystemClock.Instance.Time;
        Secrets = secrets ?? SystemSecrets.Instance;
    }

    public string Folder { get; }
    public string Thumbs { get; }
    public int MaxCount { get; set; }
    public long MaxBytes { get; set; }
    public Func<double> Clock { get; set; }
    public ISecrets Secrets { get; }
    public List<JsonObject>? Items { get; set; }

    static string S(JsonObject it, string key) => it.TryGetPropertyValue(key, out var n) && PyJson.ToPlain(n) is { } v ? Py.Str(v) : "";

    public List<JsonObject> Load()
    {
        if (Items == null)
        {
            try
            {
                var rows = PyJson.Loads(File.ReadAllText(Path.Join(Folder, "index.json"), new System.Text.UTF8Encoding(false, true)));
                Items = (rows as JsonArray ?? throw new TypeError("not a list")).OfType<JsonObject>()
                    .Where(r => Favs.FavId.Match(r.TryGetPropertyValue("id", out var id) ? Py.Str(PyJson.ToPlain(id) ?? "") : "") != null).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValueError or System.Text.DecoderFallbackException)
            {
                Items = [];
            }
        }
        return Items;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = Path.Join(Folder, Py.F("index.json.%s", Secrets.TokenHex(4)));
        File.WriteAllText(tmp, Py.JsonDumps(Items));
        File.Move(tmp, Path.Join(Folder, "index.json"), true);
    }

    public JsonObject Find(object? fid)
    {
        var id = Py.Truthy(fid) ? Py.Str(fid) : "";
        if (Favs.FavId.Match(id) != null)
            foreach (var it in Load())
                if (S(it, "id") == id) return it;
        throw new Fail(404, "no such favorite");
    }

    public long Used() => Load().Sum(it => it.TryGetPropertyValue("bytes", out var b) && Py.Truthy(PyJson.ToPlain(b)) ? Py.Int(PyJson.ToPlain(b)) : 0);

    public (JsonObject Item, bool New) Add(byte[] blob, string? source, string? prompt = "")
    {
        var sha = Py.Sha256Hex(blob);
        foreach (var it in Load())
            if (S(it, "sha256") == sha) return (it, false);
        if (Items!.Count >= MaxCount) throw new Fail(409, Py.F("favorites are full (%d pictures), remove some first", MaxCount));
        var kind = WebTools.Sniff(blob);
        byte[] data;
        string ext;
        if (kind is not ("png" or "jpeg"))
            (data, ext) = Favs.CleanCopy(blob);
        else
        {
            Favs.OpenImage(blob).Dispose();
            (data, ext) = (blob, kind == "jpeg" ? "jpg" : "png");
        }
        if (Used() + data.Length > MaxBytes) throw new Fail(413, Py.F("favorites are full (%.0f GB), remove some first", MaxBytes / Math.Pow(1024, 3)));
        var fid = Secrets.TokenHex(8);
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Join(Folder, fid + "." + ext), data);
        var item = new JsonObject
        {
            ["id"] = fid,
            ["file"] = fid + "." + ext,
            ["sha256"] = sha,
            ["source"] = source != null && Favs.Sources.Contains(source) ? source : "gallery",
            ["prompt"] = Py.Head(prompt ?? "", 200),
            ["ts"] = Clock(),
            ["note"] = "",
            ["bytes"] = (long)data.Length,
        };
        Items.Add(item);
        Save();
        return (item, true);
    }

    public JsonObject Remove(object? fid)
    {
        var it = Find(fid);
        Items!.Remove(it);
        Save();
        foreach (var p in new[] { Path.Join(Folder, S(it, "file")), Path.Join(Thumbs, S(it, "id") + ".jpg") })
            if (File.Exists(p)) File.Delete(p);
        return it;
    }

    public JsonObject Note(object? fid, string text)
    {
        var it = Find(fid);
        it["note"] = text;
        Save();
        return it;
    }

    public (byte[] Data, string Type) Read(JsonObject it)
    {
        var file = S(it, "file");
        var path = Path.Join(Folder, file);
        if ((file != S(it, "id") + ".png" && file != S(it, "id") + ".jpg") || !File.Exists(path)) throw new Fail(404, "no such favorite");
        return (File.ReadAllBytes(path), Favs.FavTypes[Py.RSplit(file, ".", 1)[1]]);
    }

    public byte[] Thumb(JsonObject it)
    {
        var path = Path.Join(Thumbs, S(it, "id") + ".jpg");
        if (File.Exists(path)) return File.ReadAllBytes(path);
        var (blob, _) = Read(it);
        byte[] data;
        try
        {
            data = Favs.Thumb(blob);
        }
        catch (ValueError)
        {
            throw new Fail(415, "can't make a preview");
        }
        Directory.CreateDirectory(Thumbs);
        File.WriteAllBytes(path, data);
        return data;
    }

    public (List<JsonObject> Rows, int Total, int Pages) Page(string order = "new", string q = "", int page = 1, int per = Favs.PerPage)
    {
        var rows = Load().ToList();
        q = Py.Lower(Py.Strip(q));
        if (q.Length > 0) rows = rows.Where(r => Py.Lower(S(r, "note")).Contains(q, StringComparison.Ordinal)).ToList();
        rows = Py.Sorted(rows, r => (Py.Float(PyJson.ToPlain(r["ts"])), S(r, "id")), order != "old", Comparer<(double, string)>.Create((a, b) =>
        {
            var c = a.Item1.CompareTo(b.Item1);
            return c != 0 ? c : Py.Compare(a.Item2, b.Item2);
        }));
        var pages = Math.Max(1, (rows.Count + per - 1) / per);
        var start = Math.Min(rows.Count, (page - 1) * per);
        var stop = Math.Min(rows.Count, page * per);
        return (rows.GetRange(start, Math.Max(0, stop - start)), rows.Count, pages);
    }
}

public partial class Dash
{
    Favorites? favs;
    readonly Dictionary<string, byte[]> thumbCache = new();
    readonly List<string> thumbOrder = new();

    public Favorites Favs => favs ??= FavSetup();

    public Favorites FavSetup()
    {
        thumbCache.Clear();
        thumbOrder.Clear();
        return favs = new Favorites(System.IO.Path.Join(Data, "favorites"), clock: Clock, secrets: Platform.Secrets);
    }

    public Row FavRow(JsonObject it)
    {
        return new Row
        {
            ["id"] = PyJson.ToPlain(it["id"]), ["source"] = PyJson.ToPlain(it["source"]), ["ts"] = PyJson.ToPlain(it["ts"]),
            ["note"] = it.TryGetPropertyValue("note", out var note) ? PyJson.ToPlain(note) : "",
            ["prompt"] = it.TryGetPropertyValue("prompt", out var p) ? PyJson.ToPlain(p) : "",
            ["bytes"] = it.TryGetPropertyValue("bytes", out var b) ? PyJson.ToPlain(b) : null,
        };
    }

    public Task<Reply> FavsTab(Req req)
    {
        var order = req.Query.GetValueOrDefault("sort", "new");
        if (order is not ("new" or "old")) throw new Fail(400, "bad sort");
        long page;
        try
        {
            page = Math.Max(1, Math.Min(10000, Py.Int(req.Query.GetValueOrDefault("page", "1"))));
        }
        catch (ValueError)
        {
            throw new Fail(400, "bad page");
        }
        var (rows, total, pages) = Favs.Page(order, Py.Head(req.Query.GetValueOrDefault("q", ""), 100), (int)page);
        return Task.FromResult(Answer(new Row
        {
            ["items"] = rows.Select(FavRow).ToList(),
            ["total"] = (long)total, ["page"] = page, ["pages"] = (long)pages, ["per"] = (long)Web.Favs.PerPage,
            ["count"] = (long)Favs.Load().Count, ["used"] = Favs.Used(),
            ["max_count"] = (long)Favs.MaxCount, ["max_bytes"] = Favs.MaxBytes,
        }));
    }

    public Reply Picture(byte[] blob, string kind, string? name = null) =>
        Reply.Bytes(blob, kind).With("Content-Disposition", name != null ? Py.F("attachment; filename=\"%s\"", name) : "inline");

    public Task<Reply> FavFile(Req req)
    {
        var it = Favs.Find(req.Match.GetValueOrDefault("id"));
        var (blob, kind) = Favs.Read(it);
        var file = (string)it["file"]!;
        var name = req.Query.GetValueOrDefault("download") == "1" ? Py.F("cinder-%s.%s", (string)it["id"]!, Py.RSplit(file, ".", 1)[1]) : null;
        return Task.FromResult(Picture(blob, kind, name));
    }

    public Task<Reply> FavThumb(Req req)
    {
        var it = Favs.Find(req.Match.GetValueOrDefault("id"));
        return Task.FromResult(Picture(Favs.Thumb(it), "image/jpeg"));
    }

    public Task<Reply> GalleryThumb(Req req)
    {
        var name = req.Match.GetValueOrDefault("name");
        var (blob, _) = Gallery.Read(name);
        var key = name!;
        if (!thumbCache.TryGetValue(key, out var data))
        {
            try
            {
                data = Web.Favs.Thumb(blob);
            }
            catch (ValueError)
            {
                return Task.FromResult(Picture(blob, Gallery.Types[Py.RSplit(name!, ".", 1)[1]]));
            }
            if (thumbCache.Count >= 120)
            {
                thumbCache.Remove(thumbOrder[0]);
                thumbOrder.RemoveAt(0);
            }
            thumbCache[key] = data;
            thumbOrder.Add(key);
        }
        return Task.FromResult(Picture(data, "image/jpeg"));
    }

    public Task<Reply> FavAdd(Req req)
    {
        var data = Body(req);
        var name = Field(data, "name");
        var (blob, _) = Gallery.Read(name);
        var meta = Gallery.Meta(Py.Str(name));
        (JsonObject Item, bool New) got;
        try
        {
            var source = meta.GetValueOrDefault("source") is { } s && Py.Truthy(s) ? Py.Str(s) : "gallery";
            got = Favs.Add(blob, source, meta.GetValueOrDefault("prompt") is { } p ? Py.Str(p) : "");
        }
        catch (ValueError err)
        {
            throw new Fail(415, err.PyStr);
        }
        Platform.Out.Print(Py.F("web: %s favorite %s", got.New ? "added" : "already had", (string)got.Item["id"]!));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["new"] = got.New, ["item"] = FavRow(got.Item), ["count"] = (long)Favs.Load().Count }));
    }

    public Task<Reply> FavRemove(Req req)
    {
        var data = Body(req);
        var it = Favs.Remove(Field(data, "id"));
        Platform.Out.Print(Py.F("web: removed favorite %s", (string)it["id"]!));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["id"] = PyJson.ToPlain(it["id"]), ["count"] = (long)Favs.Load().Count }));
    }

    public Task<Reply> FavNote(Req req)
    {
        var data = Body(req);
        var note = Text(data, "note", 0, 300);
        var it = Favs.Note(Field(data, "id"), note);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["item"] = FavRow(it) }));
    }
}
