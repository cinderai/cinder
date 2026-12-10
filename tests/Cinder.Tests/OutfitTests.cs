using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class OutfitTests : IDisposable
{
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly Memory memory = new(":memory:");
    double now = 1767225600.0;

    public OutfitTests()
    {
        Avatar.Bus = bus;
        bus.Clock = () => now;
        bus.Loop = null;
    }

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        memory.Dispose();
    }

    OutfitKeeper Keeper(int hour = 14)
    {
        var k = Outfits.Of(bus);
        k.Hour = _ => hour;
        return k;
    }

    static List<JsonObject> Drain(AvatarSub sub)
    {
        var list = new List<JsonObject>();
        while (!sub.Empty) if (sub.Take() is { } ev) list.Add(ev);
        return list;
    }

    [Fact]
    public void Names_and_aliases()
    {
        Assert.Equal("pajamas", Outfits.Resolve("my PJs"));
        Assert.Equal("midnight", Outfits.Resolve("black"));
        Assert.Equal("wine", Outfits.Resolve("red hoodie"));
        Assert.Equal("sweater", Outfits.Resolve("cream knit"));
        Assert.Equal("turtleneck", Outfits.Resolve("black turtleneck"));
        Assert.Equal("leather", Outfits.Resolve("black leather jacket"));
        Assert.Equal("robe", Outfits.Resolve("cozy robe"));
        Assert.Equal("wintercoat", Outfits.Resolve("winter coat"));
        Assert.Equal("denim", Outfits.Resolve("denim jacket"));
        Assert.Equal("sleepshirt", Outfits.Resolve("pajama shirt"));
        Assert.Equal("yukata", Outfits.Resolve("kimono"));
        Assert.Equal("hoodie", Outfits.Resolve("hoodie"));
        Assert.Null(Outfits.Resolve("tuxedo"));
        Assert.Null(Outfits.Resolve(null));
        Assert.All(Outfits.Names, n => Assert.True(Outfits.Titles.ContainsKey(n)));
    }

    [Theory]
    [InlineData("soft", 14, null, "flannel")]
    [InlineData(null, 23, null, "pajamas")]
    [InlineData("hyper", 3, null, "pajamas")]
    [InlineData("sleepy", 21, null, "pajamas")]
    [InlineData("sleepy", 21, "fort", "robe")]
    [InlineData("sleepy", 14, null, "hoodie")]
    [InlineData("hyper", 15, null, "maid")]
    [InlineData("hyper", 21, null, "wine")]
    [InlineData("chaotic", 15, null, "cathoodie")]
    [InlineData("sassy", 15, null, "leather")]
    [InlineData("sassy", 9, null, "midnight")]
    [InlineData("smug", 22, null, "witch")]
    [InlineData("smug", 14, null, "denim")]
    [InlineData("soft", 8, null, "sweater")]
    [InlineData("soft", 18, null, "sweater")]
    [InlineData("curious", 9, null, "blazer")]
    [InlineData("curious", 15, null, "turtleneck")]
    [InlineData(null, 12, null, "hoodie")]
    [InlineData(null, 14, "sakura", "yukata")]
    [InlineData(null, 14, "gamer", "trackjacket")]
    [InlineData("hyper", 14, "gamer", "zipjacket")]
    [InlineData(null, 14, "neon", "leather")]
    [InlineData(null, 1, "cozy", "sleepshirt")]
    [InlineData(null, 8, "morning", "blazer")]
    public void Auto_pick_by_mood_time_and_room(string? mood, int hour, string? scene, string want) => Assert.Equal(want, Outfits.Auto(mood, hour, scene));

    [Fact]
    public void Events_are_cleaned_and_replayed_to_late_viewers()
    {
        Assert.Null(Avatar.Clean(new JsonObject { ["type"] = "outfit", ["outfit"] = "<script>" }));
        var ev = Avatar.Clean(new JsonObject { ["type"] = "outfit", ["outfit"] = "wine", ["ms"] = 99999, ["source"] = "x" })!;
        Assert.Equal(4000L, (long)ev["ms"]!);
        Assert.False(ev.ContainsKey("source"));
        var k = Keeper();
        Assert.Empty(bus.Replay().Where(e => (string?)e["type"] == "outfit"));
        k.Tick();
        var got = Drain(bus.Subscribe()).Single(e => (string?)e["type"] == "outfit");
        Assert.Equal("hoodie", (string?)got["outfit"]);
        Assert.Equal(0L, (long)got["ms"]!);
    }

    [Fact]
    public void Auto_needs_hold_and_a_settled_stretch_before_switching()
    {
        var k = Keeper();
        var sub = bus.Subscribe();
        Assert.True(k.Tick());
        bus.Mood = "hyper";
        now += 30;
        Assert.False(k.Tick());
        now += Outfits.Settle + 1;
        Assert.False(k.Tick());
        Assert.Equal("hoodie", k.Current);
        now += Outfits.MinHold;
        Assert.True(k.Tick());
        Assert.Equal("maid", k.Current);
        Assert.Equal(["hoodie", "maid"], Drain(sub).Where(e => (string?)e["type"] == "outfit").Select(e => (string)e["outfit"]!).ToList());
    }

    [Fact]
    public void A_flicker_in_mood_never_switches()
    {
        var k = Keeper();
        k.Tick();
        now += Outfits.MinHold + 1;
        for (var i = 0; i < 20; i++)
        {
            bus.Mood = i % 2 == 0 ? "hyper" : "soft";
            now += 20;
            Assert.False(k.Tick());
        }
        Assert.Equal("hoodie", k.Current);
    }

    [Fact]
    public void Her_tool_changes_now_holds_and_owner_pin_beats_it()
    {
        var k = Keeper();
        k.Tick();
        var r = new ToolRig();
        Assert.StartsWith("done", r.Call("set_outfit", """{"outfit": "pajamas", "minutes": 20}"""));
        Assert.Equal("pajamas", k.Current);
        Assert.Equal("her", k.Source);
        Assert.Contains("give it a minute", r.Call("set_outfit", """{"outfit": "wine"}"""));
        Assert.StartsWith("error:", r.Call("set_outfit", """{"outfit": "banana"}"""));
        k.Owner("forest", 0);
        Assert.True(k.Pinned);
        now += Outfits.HerGap + 1;
        Assert.Contains("ned picked", r.Call("set_outfit", """{"outfit": "wine"}"""));
        bus.Mood = "hyper";
        now += 24 * 3600;
        k.Tick();
        now += 300;
        k.Tick();
        Assert.Equal("forest", k.Current);
        k.Owner(null, 0);
        Assert.Equal("maid", k.Current);
        Assert.Equal("auto", k.Source);
    }

    [Fact]
    public void Owner_pin_survives_a_restart_until_it_runs_out()
    {
        var k = Keeper();
        k.Memory = memory;
        k.Tick();
        k.Owner("midnight", 60);
        var again = Outfits.Of(new AvatarBus { Clock = () => now });
        again.Memory = memory;
        again.Hour = _ => 14;
        again.Tick();
        Assert.Equal("midnight", again.Current);
        Assert.Equal("owner", again.Source);
        now += 2 * 3600;
        var later = Outfits.Of(new AvatarBus { Clock = () => now });
        later.Memory = memory;
        later.Hour = _ => 14;
        later.Tick();
        Assert.Equal("hoodie", later.Current);
    }

    [Fact]
    public void Tool_is_offered_on_clothes_words_only_and_never_spoken()
    {
        Assert.Contains("set_outfit", Tools.Schemas().Select(s => (string)s!["function"]!["name"]!));
        var r = new ToolRig();
        string Names(string text) => string.Join(",", r.Tools.SchemasFor(text).Select(s => (string)s!["function"]!["name"]!));
        Assert.Contains("set_outfit", Names("cinder put on your pajamas"));
        Assert.Contains("set_outfit", Names("wear the witch costume cinder"));
        Assert.Contains("set_outfit", Names("do you own a leather jacket"));
        Assert.DoesNotContain("set_outfit", Names("hey cinder how was your day"));
        Assert.NotNull(Tools.ToolTalk.Search("i used set_outfit lol"));
    }

    [Fact]
    public void Atlas_whitelist_includes_outfit_art_and_thumbs_are_exact_names()
    {
        var atlas = PyJson.ToPlain(PyJson.Loads("""{"base":"base.png","outfits":{"hoodie":"base.png","wine":"base-wine.png","bad":"../x.png"}}"""));
        var files = Avatar.Files(atlas);
        Assert.Contains("base-wine.png", files);
        Assert.DoesNotContain("../x.png", files);
        var dir = Directory.CreateTempSubdirectory("cinder-outfits-").FullName;
        var keep = WebUi.Here;
        try
        {
            Directory.CreateDirectory(System.IO.Path.Join(dir, "outfits"));
            File.WriteAllBytes(System.IO.Path.Join(dir, "outfits", "wine.webp"), "RIFFxxxxWEBP"u8.ToArray());
            WebUi.Here = dir;
            Assert.NotNull(SceneRoutes.PlateReply("outfit-wine.webp"));
            foreach (var bad in new[] { "outfit-forest.webp", "outfit-wine.webp.bak", "outfit-..wine.webp", "outfit-banana.webp", "OUTFIT-WINE.WEBP" })
                Assert.Null(SceneRoutes.PlateReply(bad));
        }
        finally
        {
            WebUi.Here = keep;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Dashboard_menu_api_is_owner_only_and_validates()
    {
        Keeper().Tick();
        var d = Dash(memory);
        var (menu, set, bad, mood, express, badEmo, reset, anon) = Go(d, async c =>
        {
            var menu = await c.Get("/cinder/api/avatar/menu", K);
            var set = await Post(c, d, "/cinder/api/avatar/outfit", new Row { ["outfit"] = "wine", ["minutes"] = 30L });
            var bad = await Post(c, d, "/cinder/api/avatar/outfit", new Row { ["outfit"] = "tux" });
            var mood = await Post(c, d, "/cinder/api/avatar/mood", new Row { ["mood"] = "hyper", ["minutes"] = 20L });
            var express = await Post(c, d, "/cinder/api/avatar/express", new Row { ["emotion"] = "smug", ["seconds"] = 10L });
            var badEmo = await Post(c, d, "/cinder/api/avatar/express", new Row { ["emotion"] = "grumpy?" });
            var reset = await Post(c, d, "/cinder/api/avatar/reset", new Row());
            var anon = await c.Get("/cinder/api/avatar/menu");
            return (menu, set, bad, mood, express, badEmo, reset, anon);
        });
        Assert.Equal(200, menu.Status);
        Assert.Equal("hoodie", (string?)menu.Obj["outfit"]!["outfit"]);
        Assert.Equal(Outfits.Names.Length, menu.Obj["outfit"]!["outfits"]!.AsArray().Count);
        Assert.Equal("wine", (string?)set.Obj["outfit"]);
        Assert.Equal("owner", (string?)set.Obj["source"]);
        Assert.Equal(400, bad.Status);
        Assert.Equal("hyper", (string?)mood.Obj["mood"]);
        Assert.Equal("smug", (string?)express.Obj["pin"]!["emotion"]);
        Assert.Equal(400, badEmo.Status);
        Assert.Equal("auto", (string?)reset.Obj["outfit"]!["source"]);
        Assert.Null(reset.Obj["pin"]!["emotion"]);
        Assert.Equal(401, anon.Status);
        Assert.Equal("hyper", memory.GetState("mood"));
    }
}
