using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class GuardVectorTests
{
    static readonly Lazy<JsonObject> data = new(() => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "p1.json")))!);

    static JsonObject V => data.Value;

    static IEnumerable<JsonArray> Cases(string key) => V[key]!.AsArray().Select(n => n!.AsArray());

    [Fact]
    public void Constants_match_python()
    {
        var c = V["constants"]!.AsObject();
        Assert.Equal((string)c["prompt"]!, Mind.Prompt);
        Assert.Equal((string)c["secret"]!, Mind.Secret.Pattern);
        Assert.Equal((string)c["inject"]!, Mind.Inject.Pattern);
        Assert.Equal((string)c["how"]!, Feedback.How);
        Assert.Equal((string)c["liked"]!, Feedback.Liked);
        Assert.Equal((string)c["disliked"]!, Feedback.Disliked);
        Assert.Equal((string)c["schema"]!, Feedback.Schema);
        Assert.Equal((string)c["selfie"]!, Cinder.Web.Dash.Selfie);
        Assert.Equal(c["good"]!.AsArray().Select(v => (string)v!), Py.Sorted(Feedback.Good));
        Assert.Equal(c["bad"]!.AsArray().Select(v => (string)v!), Py.Sorted(Feedback.Bad));
        Assert.Equal(c["moods"]!.AsArray().Select(v => ((string)v![0]!, (string)v[1]!)), Vibe.Moods);
        Assert.Equal(c["lengths"]!.AsArray().Select(v => ((double)Py.Int(PyJson.ToPlain(v![0])), (string)v[1]!)), Vibe.Lengths);
        Assert.Equal(c["bits"]!.AsArray().Select(v => (string)v!), Vibe.Bits);
    }

    [Fact]
    public void Guards_match_python()
    {
        foreach (var c in Cases("guards"))
        {
            var text = (string)c[0]!;
            Assert.True((bool)c[1]! == Mind.Private(text), "private " + text);
            Assert.True((bool)c[2]! == Mind.Injected(text), "injected " + text);
        }
    }

    [Fact]
    public void Summaries_match_python()
    {
        foreach (var c in Cases("summaries")) Assert.Equal((string)c[1]!, Mind.CleanSummary((string)c[0]!));
    }

    [Fact]
    public void Parse_matches_python()
    {
        foreach (var c in Cases("parse"))
        {
            var text = (string)c[0]!;
            if ((string)c[1]! == "ok")
            {
                var (ops, summary) = Mind.Parse(text);
                var shown = Py.JsonDumps(new JsonObject { ["ops"] = new JsonArray(ops.Select(o => (JsonNode)o.DeepClone()).ToArray()), ["summary"] = summary });
                Assert.Equal((string)c[2]!, shown);
            }
            else
            {
                var err = Assert.ThrowsAny<ValueError>(() => Mind.Parse(text));
                Assert.Equal((string)c[2]!, err.PyRepr);
            }
        }
    }

    [Fact]
    public void Emoji_and_cut_match_python()
    {
        foreach (var c in Cases("emoji"))
        {
            Assert.Equal((string)c[1]!, Feedback.PlainEmoji((string)c[0]!));
            Assert.Equal((int)(long)c[2]!, Feedback.RatingOf((string)c[0]!));
        }
        foreach (var c in Cases("cut"))
        {
            Assert.Equal((string)c[1]!, Feedback.Cut((string)c[0]!));
            Assert.Equal((string)c[2]!, Feedback.Squash((string)c[0]!));
        }
    }

    [Fact]
    public void Safe_names_match_python()
    {
        foreach (var c in Cases("safe_name"))
        {
            var name = (string)c[0]!;
            if (c[1] is null) Assert.Throws<ValueError>(() => Refs.SafeName(name));
            else Assert.Equal((string)c[1]!, Refs.SafeName(name));
        }
    }
}

public class FavoritesExtraTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-favs-").FullName;

    public void Dispose() => Directory.Delete(tmp, true);

    static byte[] Pic(int w, int h, SkiaSharp.SKEncodedImageFormat format = SkiaSharp.SKEncodedImageFormat.Png)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h);
        bmp.Erase(new SkiaSharp.SKColor(200, 40, 40));
        return Cinder.Web.Favs.Encode(bmp, format, 90);
    }

    [Fact]
    public void Thumb_sizes_match_pillow()
    {
        var v = (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "p1.json")))!;
        foreach (var c in v["thumb_sizes"]!.AsArray().Select(n => n!.AsArray().Select(x => (int)(long)x!).ToArray()))
        {
            var size = Cinder.Web.Favs.ThumbSize(c[0], c[1]) ?? (c[0], c[1]);
            Assert.Equal((c[2], c[3]), size);
        }
    }

    [Fact]
    public void Add_dedupes_pages_and_removes()
    {
        var now = 100.0;
        var favs = new Cinder.Web.Favorites(tmp, clock: () => now);
        var (first, fresh) = favs.Add(Pic(800, 600), "discord", "a cat");
        Assert.True(fresh);
        Assert.False(favs.Add(Pic(800, 600), "discord").New);
        now += 1;
        var (second, _) = favs.Add(Pic(10, 10, SkiaSharp.SKEncodedImageFormat.Jpeg), "weird", "plain");
        Assert.Equal("gallery", (string)second["source"]!);
        Assert.Equal("plain", (string)second["prompt"]!);
        Assert.EndsWith(".jpg", (string)second["file"]!);
        Assert.Throws<ValueError>(() => favs.Add("not a picture"u8.ToArray(), "gallery"));
        favs.Note((string)first["id"]!, "Beach Day");
        var (rows, total, pages) = favs.Page(q: "beach");
        Assert.Equal((1, 1), (total, pages));
        Assert.Equal((string)first["id"]!, (string)rows[0]["id"]!);
        Assert.Equal((string)second["id"]!, (string)favs.Page().Rows[0]["id"]!);
        var thumb = favs.Thumb(first);
        using var img = SkiaSharp.SKBitmap.Decode(thumb);
        Assert.Equal((360, 270), (img.Width, img.Height));
        favs.Remove((string)first["id"]!);
        var again = new Cinder.Web.Favorites(tmp);
        Assert.Single(again.Load());
        Assert.Equal(404, Assert.Throws<Cinder.Web.Fail>(() => again.Find("zz")).Status);
    }
}
