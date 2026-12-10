using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Web;
using SkiaSharp;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class FavsDashTests : IDisposable
{
    static readonly Dictionary<string, string> H = new() { ["X-Cinder-Key"] = Key };

    readonly Memory memory = new(":memory:");
    readonly List<Tabs> made = new();

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    Tabs Make()
    {
        var t = Build(memory);
        made.Add(t);
        return t;
    }

    public static byte[] Pic((byte R, byte G, byte B)? color = null, (int W, int H)? size = null, string fmt = "PNG")
    {
        var (r, g, b) = color ?? (200, 40, 40);
        var (w, h) = size ?? (800, 600);
        using var bmp = new SKBitmap(w, h, SKColorType.Rgb888x, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(r, g, b));
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint { Color = SKColors.White })
            canvas.DrawRect(0, 0, w / 2, h, paint);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(fmt == "PNG" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 75);
        return data.ToArray();
    }

    static (int W, int H, string Format) Info(byte[] blob)
    {
        using var codec = SKCodec.Create(new MemoryStream(blob));
        return (codec.Info.Width, codec.Info.Height, codec.EncodedFormat.ToString().ToUpperInvariant());
    }

    static async Task<Answered> Fetch(LocalClient c, string path) => await c.Get("/cinder" + path, H);

    [Fact]
    public void Heart_dedupe_sources_and_thumbs()
    {
        var t = Make();
        var d = t.D;
        var a = Pic((10, 120, 200));
        d.KeepImage(a, "a fox in snow " + new string('x', 400), false);
        t.Clock.Now += 1;
        var nameTest = d.Gallery.Add(Pic((0, 200, 0), fmt: "JPEG"), "ref test: selfie", true, "test");
        var nameA = d.Gallery.Names()[1];
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, object?>();
            var first = await Post(c, d, "/api/favs/add", new Row { ["name"] = nameA });
            o["a"] = first.Json;
            o["again"] = (await Post(c, d, "/api/favs/add", new Row { ["name"] = nameA })).Json;
            o["test"] = (await Post(c, d, "/api/favs/add", new Row { ["name"] = nameTest })).Json;
            var fid = (string)first.Json!["item"]!["id"]!;
            o["thumb"] = await Fetch(c, "/api/favs/thumb/" + fid);
            o["file"] = await Fetch(c, "/api/favs/file/" + fid);
            o["dl"] = await Fetch(c, Py.F("/api/favs/file/%s?download=1", fid));
            o["list"] = await GetJson(c, "/api/favs");
            o["gthumb"] = await Fetch(c, "/api/gallery/thumb/" + nameA);
            return o;
        });
        var item = ((JsonNode)o["a"]!)["item"]!;
        var again = (JsonNode)o["again"]!;
        Assert.True((bool)((JsonNode)o["a"]!)["new"]! && !(bool)again["new"]! && (string?)again["item"]!["id"] == (string?)item["id"]);
        Assert.True((string?)item["source"] == "discord" && (string?)((JsonNode)o["test"]!)["item"]!["source"] == "test");
        Assert.True(((string)item["prompt"]!).StartsWith("a fox in snow") && ((string)item["prompt"]!).Length == 200);
        var list = (JsonNode)o["list"]!;
        Assert.True((long)list["count"]! == 2 && (long)list["total"]! == 2);
        var index = JsonNode.Parse(File.ReadAllText(Path.Join(t.Data, "favorites", "index.json")))!.AsArray();
        Assert.True((string?)index[0]!["sha256"] == Convert.ToHexStringLower(SHA256.HashData(a)) && index.Select(r => (string?)r!["sha256"]).Distinct().Count() == 2);
        Assert.All(list["items"]!.AsArray(), r => Assert.True(!r!.AsObject().ContainsKey("file") && !r.AsObject().ContainsKey("sha256")));
        var thumb = (Answered)o["thumb"]!;
        Assert.True(thumb.Status == 200 && thumb.ContentType == "image/jpeg" && thumb.Header("X-Content-Type-Options") == "nosniff");
        var ti = Info(thumb.Body);
        Assert.True(ti.Format == "JPEG" && Math.Max(ti.W, ti.H) == 360);
        Assert.True(File.Exists(Path.Join(t.Data, "favorites", "thumbs", (string)item["id"]! + ".jpg")));
        var file = (Answered)o["file"]!;
        Assert.True(file.Status == 200 && file.Body.SequenceEqual(a) && file.ContentType == "image/png");
        Assert.Equal("inline", file.Header("Content-Disposition"));
        Assert.Equal(Py.F("attachment; filename=\"cinder-%s.png\"", (string)item["id"]!), ((Answered)o["dl"]!).Header("Content-Disposition"));
        var gthumb = (Answered)o["gthumb"]!;
        var gi = Info(gthumb.Body);
        Assert.True(gthumb.Status == 200 && Math.Max(gi.W, gi.H) == 360);
    }

    [Fact]
    public void Undecodable_refused()
    {
        var t = Make();
        t.D.Gallery.Add(Png, "fake");
        var (status, _, _) = Run(t.D, c => Post(c, t.D, "/api/favs/add", new Row { ["name"] = t.D.Gallery.Names()[0] }));
        Assert.True(status == 415 && !File.Exists(Path.Join(t.Data, "favorites", "index.json")));
    }

    [Fact]
    public void Caps()
    {
        var t = Make();
        var d = t.D;
        for (var i = 0; i < 3; i++)
        {
            t.Clock.Now += 1;
            d.Gallery.Add(Pic(((byte)(i * 60), 10, 10), (64, 64)), Py.F("p%d", i));
        }
        var names = d.Gallery.Names();
        d.Favs.MaxCount = 2;
        var o = Run(d, async c =>
        {
            var o = new List<(int Status, JsonNode? Json, byte[] Raw)>();
            foreach (var n in names) o.Add(await Post(c, d, "/api/favs/add", new Row { ["name"] = n }));
            o.Add(await Post(c, d, "/api/favs/add", new Row { ["name"] = names[0] }));
            d.Favs.MaxCount = 10;
            d.Favs.MaxBytes = d.Favs.Used() + 10;
            o.Add(await Post(c, d, "/api/favs/add", new Row { ["name"] = names[2] }));
            return o;
        });
        Assert.Equal([200, 200, 409, 200, 413], o.Select(x => x.Status));
        var e2 = (string)o[2].Json!["error"]!;
        Assert.True(e2.Contains("full") && !e2.Contains("500") && ((string)o[4].Json!["error"]!).Contains("GB"));
        Assert.True(!(bool)o[3].Json!["new"]! && d.Favs.Load().Count == 2);
    }

    [Fact]
    public void Default_caps()
    {
        var t = Make();
        Assert.True(t.D.Favs.MaxCount == 500 && t.D.Favs.MaxBytes == 2L * 1024 * 1024 * 1024);
    }

    [Fact]
    public void Traversal_and_bad_ids()
    {
        var t = Make();
        var d = t.D;
        d.Gallery.Add(Pic(), "ok");
        File.WriteAllText(Path.Join(t.Data, "c.db"), "secret");
        var o = Run(d, async c =>
        {
            var fid = (string)(await Post(c, d, "/api/favs/add", new Row { ["name"] = d.Gallery.Names()[0] })).Json!["item"]!["id"]!;
            var o = new Dictionary<string, int>();
            foreach (var path in new[] { "..%2Findex.json", "index.json", "..%2F..%2Fc.db", fid.ToUpperInvariant(), fid + ".png", new string('0', 16), "%00" + fid, "thumbs" })
            {
                o["f" + path] = (await Fetch(c, "/api/favs/file/" + path)).Status;
                o["t" + path] = (await Fetch(c, "/api/favs/thumb/" + path)).Status;
            }
            o["gt"] = (await Fetch(c, "/api/gallery/thumb/..%2Fc.db")).Status;
            o["add"] = (await Post(c, d, "/api/favs/add", new Row { ["name"] = "../../c.db" })).Status;
            o["add2"] = (await Post(c, d, "/api/favs/add", new Row { ["name"] = new List<object?> { "x" } })).Status;
            o["rm"] = (await Post(c, d, "/api/favs/remove", new Row { ["id"] = "../index.json" })).Status;
            o["rm2"] = (await Post(c, d, "/api/favs/remove", new Row { ["id"] = 5 })).Status;
            o["note"] = (await Post(c, d, "/api/favs/note", new Row { ["id"] = "../x", ["note"] = "hi" })).Status;
            o["badp"] = (await Fetch(c, "/api/favs?page=abc")).Status;
            o["bads"] = (await Fetch(c, "/api/favs?sort=size")).Status;
            return o;
        });
        foreach (var (k, v) in o)
            if (k[0] is 'f' or 't') Assert.True(v is 404 or 400, k);
        Assert.True(o["gt"] == 404 && o["add"] == 404 && o["add2"] == 404);
        Assert.True(o["rm"] == 404 && o["rm2"] == 404 && o["note"] == 404);
        Assert.True(o["badp"] == 400 && o["bads"] == 400);
        Assert.True(File.ReadAllText(Path.Join(t.Data, "c.db")) == "secret" && d.Favs.Load().Count == 1);
    }

    [Fact]
    public void Pages_sort_search()
    {
        var t = Make();
        var d = t.D;
        for (var i = 0; i < 130; i++)
        {
            t.Clock.Now += 1;
            var (it, _) = d.Favs.Add(Pic(((byte)i, (byte)(255 - i), (byte)(i % 7)), (8, 8)), "gallery", Py.F("pic %d", i));
            if (i % 10 == 3) d.Favs.Note(it["id"], Py.F("Beach day %d", i));
        }
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, JsonNode>();
            foreach (var (k, q) in new[] { ("p1", ""), ("p3", "?page=3"), ("p9", "?page=9"), ("old", "?sort=old"), ("q", "?q=beach"), ("qn", "?q=DAY%2013") })
                o[k] = (await GetJson(c, "/api/favs" + q))!;
            return o;
        });
        Assert.True(o["p1"]["items"]!.AsArray().Count == 60 && (long)o["p1"]["pages"]! == 3 && (long)o["p1"]["total"]! == 130 && (long)o["p1"]["per"]! == 60);
        Assert.True(o["p3"]["items"]!.AsArray().Count == 10 && o["p9"]["items"]!.AsArray().Count == 0);
        var ts = o["p1"]["items"]!.AsArray().Select(r => (double)r!["ts"]!).ToList();
        Assert.Equal(ts.OrderDescending(), ts);
        Assert.True((string?)o["old"]["items"]![0]!["prompt"] == "pic 0" && (string?)o["old"]["items"]![1]!["prompt"] == "pic 1" && (string?)o["p1"]["items"]![0]!["prompt"] == "pic 129");
        Assert.True((long)o["q"]["total"]! == 13 && (long)o["qn"]["total"]! == 1 && (string?)o["qn"]["items"]![0]!["note"] == "Beach day 13");
    }

    [Fact]
    public void Note_remove_and_csrf()
    {
        var t = Make();
        var d = t.D;
        d.Gallery.Add(Pic(), "ok");
        var folder = Path.Join(t.Data, "favorites");
        var o = Run(d, async c =>
        {
            var fid = (string)(await Post(c, d, "/api/favs/add", new Row { ["name"] = d.Gallery.Names()[0] })).Json!["item"]!["id"]!;
            await Fetch(c, "/api/favs/thumb/" + fid);
            var refused = new List<(int, int, int)>();
            foreach (var (path, body) in new[] { ("/api/favs/add", new Row { ["name"] = d.Gallery.Names()[0] }), ("/api/favs/remove", new Row { ["id"] = fid }), ("/api/favs/note", new Row { ["id"] = fid, ["note"] = "x" }) })
            {
                var r = await c.Post("/cinder" + path, body, new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1", ["X-Cinder-Csrf"] = "a.b", ["Cookie"] = "cinder_csrf=a.b" });
                var r2 = await c.Post("/cinder" + path, body, new Dictionary<string, string> { ["X-Cinder-Key"] = Key });
                var r3 = await c.Post("/cinder" + path, body, new Dictionary<string, string> { ["X-Cinder-Key"] = "nope", ["X-Cinder-Ask"] = "1" });
                refused.Add((r.Status, r2.Status, r3.Status));
            }
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["note"] = await Post(c, d, "/api/favs/note", new Row { ["id"] = fid, ["note"] = "  sunset one  " });
            o["long"] = await Post(c, d, "/api/favs/note", new Row { ["id"] = fid, ["note"] = new string('x', 301) });
            o["clear"] = await Post(c, d, "/api/favs/note", new Row { ["id"] = fid, ["note"] = "" });
            o["rm"] = await Post(c, d, "/api/favs/remove", new Row { ["id"] = fid });
            o["rm2"] = await Post(c, d, "/api/favs/remove", new Row { ["id"] = fid });
            o["file"] = ((await Fetch(c, "/api/favs/file/" + fid)).Status, null, []);
            return (refused, o);
        });
        Assert.Equal(Enumerable.Repeat((403, 403, 401), 3), o.refused);
        var r = o.o;
        Assert.True((string?)r["note"].Json!["item"]!["note"] == "sunset one" && r["long"].Status == 400 && (string?)r["clear"].Json!["item"]!["note"] == "");
        Assert.True(r["rm"].Status == 200 && r["rm2"].Status == 404 && r["file"].Status == 404);
        Assert.True(Directory.GetFiles(folder, "*.png").Length == 0 && Directory.GetFileSystemEntries(Path.Join(folder, "thumbs")).Length == 0);
        Assert.Equal("[]", JsonNode.Parse(File.ReadAllText(Path.Join(folder, "index.json")))!.ToJsonString());
        var rows = memory.AuditRows(200).Select(x => ((string?)x.Get("action"), x.Long("ok"))).ToList();
        Assert.True(rows.Count(x => x == ("/api/favs/add", 0)) == 2 && rows.Count(x => x == ("/api/favs/add", 1)) == 1);
        Assert.True(rows.Count(x => x == ("/api/favs/note", 1)) == 2 && rows.Count(x => x == ("/api/favs/note", 0)) == 3);
        Assert.True(rows.Count(x => x == ("/api/favs/remove", 1)) == 1 && rows.Count(x => x == ("/api/favs/remove", 0)) == 3);
    }
}
