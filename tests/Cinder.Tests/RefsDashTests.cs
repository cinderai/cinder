using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class RefsDashTests : IDisposable
{
    static readonly byte[] RefPng = [.. new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }, .. Enumerable.Repeat((byte)'p', 3000)];
    static readonly byte[] Jpeg = [0xff, 0xd8, 0xff, 0xe0, .. Enumerable.Repeat((byte)'j', 3000)];
    static readonly byte[] Webp = [.. "RIFF\0\0\0\0WEBPVP8 "u8.ToArray(), .. Enumerable.Repeat((byte)'w', 3000)];
    static readonly byte[] Gif = [.. "GIF89a"u8.ToArray(), .. Enumerable.Repeat((byte)'g', 3000)];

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

    static string B64(byte[] data, bool url = false)
    {
        var raw = Convert.ToBase64String(data);
        return url ? "data:image/png;base64," + raw : raw;
    }

    [Fact]
    public void Upload_validation_and_listing()
    {
        var t = Make();
        var d = t.D;
        var folder = Path.Join(t.Data, "refs");
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["png"] = await Post(c, d, "/api/refs/upload", new Row { ["filename"] = "../../me.png", ["data"] = B64(RefPng, true) });
            o["jpeg"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = B64(Jpeg) });
            o["webp"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = B64(Webp) });
            o["gif"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = B64(Gif) });
            o["junk"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = B64(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("<script>alert(1)</script>", 10)))) });
            o["notb64"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = "!!!" });
            o["nodata"] = await Post(c, d, "/api/refs/upload", new Row());
            o["wrongtype"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = 5 });
            o["big"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = B64([.. RefPng, .. new byte[4 * 1024 * 1024].Select(_ => (byte)'x')]) });
            o["huge"] = await Post(c, d, "/api/refs/upload", new Row { ["data"] = new string('A', 7 * 1024 * 1024) });
            o["list"] = (200, await GetJson(c, "/api/refs"), []);
            return o;
        });
        Assert.Equal([200, 200, 200], new[] { "png", "jpeg", "webp" }.Select(k => o[k].Status));
        Assert.True(o["gif"].Status == 415 && o["junk"].Status == 415);
        Assert.True(o["notb64"].Status == 400 && o["nodata"].Status == 400 && o["wrongtype"].Status == 400);
        Assert.True(o["big"].Status == 413 && o["huge"].Status == 413);
        var saved = Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => Path.GetExtension(n) != ".json").Order(StringComparer.Ordinal).ToList();
        Assert.True(saved.Count == 3 && !File.Exists(Path.Join(t.Tmp, "me.png")));
        var listed = o["list"].Json!;
        Assert.Equal(saved, listed["refs"]!.AsArray().Select(r => (string?)r!["name"]).Order(StringComparer.Ordinal));
        Assert.True((long)listed["max_files"]! == Refs.MaxFiles && listed["refs"]!.AsArray().All(r => (long)r!["size"]! > 0));
        var rows = memory.AuditRows().Select(r => ((string?)r.Get("action"), r.Long("ok"))).ToList();
        Assert.True(rows.Count(r => r == ("/api/refs/upload", 1)) == 3 && rows.Count(r => r == ("/api/refs/upload", 0)) == 7);
    }

    [Fact]
    public void Upload_stops_when_full()
    {
        var t = Make();
        for (var i = 0; i < Refs.MaxFiles; i++) Refs.SaveRef(RefPng, Path.Join(t.Data, "refs"));
        var (status, data, _) = Run(t.D, c => Post(c, t.D, "/api/refs/upload", new Row { ["data"] = B64(RefPng) }));
        Assert.True(status == 400 && ((string)data!["error"]!).Contains("delete one"));
    }

    [Fact]
    public void File_serving_and_traversal()
    {
        var t = Make();
        var d = t.D;
        var folder = Path.Join(t.Data, "refs");
        var name = Refs.SaveRef(Jpeg, folder);
        File.WriteAllBytes(Path.Join(folder, "sneaky.png"), "<html>hi</html>"u8.ToArray());
        File.WriteAllText(Path.Join(t.Data, "c.db"), "secret");
        var (files, nokey, delBad, delMissing, del) = Run(d, async c =>
        {
            var files = new Dictionary<string, Answered>();
            foreach (var (key, path) in new[] { ("ok", name), ("dots", "..%2Fc.db"), ("dots2", "..."), ("hidden", ".env"), ("missing", "nope.png"), ("sniffed", "sneaky.png"), ("settings", "settings.json") })
                files[key] = await c.Get("/cinder/api/refs/file/" + path, DashKit.K);
            var nokey = (await c.Get("/cinder/api/refs/file/" + name)).Status;
            var delBad = await Post(c, d, "/api/refs/delete", new Row { ["name"] = "../refs/" + name });
            var delMissing = await Post(c, d, "/api/refs/delete", new Row { ["name"] = "nope.png" });
            var del = await Post(c, d, "/api/refs/delete", new Row { ["name"] = name });
            return (files, nokey, delBad, delMissing, del);
        });
        var ok = files["ok"];
        Assert.True(ok.Status == 200 && ok.Body.SequenceEqual(Jpeg) && ok.ContentType == "image/jpeg");
        Assert.True(ok.Header("X-Content-Type-Options") == "nosniff" && ok.Header("Cache-Control") == "no-store");
        Assert.True(files["dots"].Status is 400 or 404 && files["dots2"].Status == 400 && files["hidden"].Status == 400);
        Assert.True(files["missing"].Status == 404 && files["sniffed"].Status == 415 && files["settings"].Status == 404 && nokey == 401);
        Assert.True(delBad.Status == 400 && delMissing.Status == 404);
        Assert.True(del.Status == 200 && !File.Exists(Path.Join(folder, name)) && File.Exists(Path.Join(t.Data, "c.db")));
    }

    [Fact]
    public void Settings()
    {
        var t = Make();
        var bodies = new[]
        {
            new Row { ["enabled"] = false }, new Row { ["scale"] = 0.35 }, new Row { ["enabled"] = "yes" }, new Row { ["scale"] = 1.5 }, new Row { ["scale"] = -0.1 },
            new Row { ["scale"] = true }, new Row { ["scale"] = "0.5" }, new Row(), new Row { ["enabled"] = true, ["scale"] = 1 },
        };
        var o = Run(t.D, async c =>
        {
            var o = new List<(int Status, JsonNode? Json, byte[] Raw)>();
            foreach (var body in bodies) o.Add(await Post(c, t.D, "/api/refs/settings", body));
            return o;
        });
        Assert.Equal([200, 200, 400, 400, 400, 400, 400, 400, 200], o.Select(x => x.Status));
        Assert.True((double)o[1].Json!["scale"]! == 0.35 && (bool)o[1].Json!["enabled"]! == false);
        Assert.Equal("{\"enabled\":true,\"scale\":1.0}", Py.JsonDumps(Refs.Settings(Path.Join(t.Data, "refs"))).Replace(" ", ""));
    }

    [Fact]
    public void Test_render()
    {
        var t = Make();
        var d = t.D;
        var drawer = t.Image;
        drawer.Result = RefPng;
        var folder = Path.Join(t.Data, "refs");
        var (empty, callsBefore, ok, fast) = Run(d, async c =>
        {
            var empty = await Post(c, d, "/api/refs/test", new Row());
            var callsBefore = drawer.Prompts.Count;
            Refs.SaveRef(RefPng, folder);
            Refs.SaveSettings(enabled: false, scale: 0.4, folder: folder);
            var ok = await Post(c, d, "/api/refs/test", new Row { ["prompt"] = "waving" });
            var fast = await Post(c, d, "/api/refs/test", new Row());
            return (empty, callsBefore, ok, fast);
        });
        Assert.True(empty.Status == 409 && callsBefore == 0);
        var data = ok.Json!;
        Assert.True(ok.Status == 200 && (long)data["used"]! == 1 && (double)data["scale"]! == 0.4 && (bool)data["enabled"]! == false);
        Assert.True(drawer.Portraits[0] && drawer.Refs[0].Scale == 0.4 && drawer.Prompts[0].Contains("waving"));
        Assert.Equal(RefPng, Convert.FromBase64String(drawer.Refs[0].Refs![0]));
        Assert.Equal(["image"], t.Gpu.Ensured);
        Assert.True((string?)d.Gallery.List()[0].Get("name") == (string?)data["name"] && Py.Truthy(d.Gallery.List()[0].Get("mine")));
        Assert.Equal(429, fast.Status);
    }
}
