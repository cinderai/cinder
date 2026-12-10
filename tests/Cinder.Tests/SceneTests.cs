using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public sealed class SceneTests : IDisposable
{
    readonly AvatarBus bus = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly Memory memory = new(":memory:");
    double now = 1767225600.0;

    [Fact]
    public void Plates_are_served_by_exact_name_only()
    {
        var dir = Directory.CreateTempSubdirectory("cinder-plates-").FullName;
        var keep = WebUi.Here;
        try
        {
            Directory.CreateDirectory(System.IO.Path.Join(dir, "scenes"));
            File.WriteAllBytes(System.IO.Path.Join(dir, "scenes", "scene-goth-wide.webp"), "RIFFxxxxWEBP"u8.ToArray());
            File.WriteAllText(System.IO.Path.Join(dir, "scenes", "scenes.json"), "{}");
            File.WriteAllText(System.IO.Path.Join(dir, "scenes", "notes.txt"), "x");
            WebUi.Here = dir;
            Assert.NotNull(SceneRoutes.PlateReply("scene-goth-wide.webp"));
            Assert.NotNull(SceneRoutes.PlateReply("scenes.json"));
            foreach (var bad in new[] { "scene-goth-tall.webp", "notes.txt", "../scenes.json", "scene-goth-wide.webp.bak", "SCENE-GOTH-WIDE.WEBP", "scene-go..th-wide.webp", "scene--wide.webp" })
                Assert.Null(SceneRoutes.PlateReply(bad));
        }
        finally
        {
            WebUi.Here = keep;
            Directory.Delete(dir, true);
        }
    }

    public SceneTests()
    {
        Avatar.Bus = bus;
        bus.Clock = () => now;
        bus.Loop = null;
        Touches.Reset();
        Touches.Memory = null;
        Touches.Clock = () => now;
    }

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        Touches.Memory = null;
        Touches.Clock = () => Avatar.Bus.Clock();
        Touches.Reset();
        memory.Dispose();
    }

    SceneKeeper Keeper(int hour = 14, bool watching = false)
    {
        var k = Scenes.Of(bus);
        k.Hour = _ => hour;
        k.Watching = () => watching;
        return k;
    }

    List<JsonObject> Drain(AvatarSub sub)
    {
        var list = new List<JsonObject>();
        while (!sub.Empty) if (sub.Take() is { } ev) list.Add(ev);
        return list;
    }

    [Fact]
    public void Names_and_aliases()
    {
        Assert.Equal("goth", Scenes.Resolve("Goth Room"));
        Assert.Equal("cozy", Scenes.Resolve("bedroom"));
        Assert.Equal("gamer", Scenes.Resolve("gaming"));
        Assert.Equal("stage", Scenes.Resolve("streaming"));
        Assert.Equal("plain", Scenes.Resolve("chroma"));
        Assert.Null(Scenes.Resolve("banana"));
        Assert.Null(Scenes.Resolve(null));
        Assert.All(Scenes.Names, n => Assert.True(Scenes.Titles.ContainsKey(n)));
    }

    [Theory]
    [InlineData("soft", 14, false, "goth")]
    [InlineData("sleepy", 23, false, "cozy")]
    [InlineData("sleepy", 15, false, "goth")]
    [InlineData("smug", 3, false, "cozy")]
    [InlineData("hyper", 15, false, "gamer")]
    [InlineData("chaotic", 15, false, "gamer")]
    [InlineData("soft", 8, false, "morning")]
    [InlineData("soft", 18, false, "sakura")]
    [InlineData("sleepy", 23, true, "gamer")]
    [InlineData(null, 12, false, "goth")]
    public void Auto_pick_by_mood_time_and_watching(string? mood, int hour, bool watching, string want) => Assert.Equal(want, Scenes.Auto(mood, hour, watching));

    [Fact]
    public void Scene_events_are_cleaned_and_replayed_to_late_viewers()
    {
        Assert.Null(Avatar.Clean(new JsonObject { ["type"] = "scene", ["scene"] = "<script>" }));
        var ev = Avatar.Clean(new JsonObject { ["type"] = "scene", ["scene"] = "neon", ["transition"] = "boom", ["ms"] = 99999, ["source"] = "x" })!;
        Assert.Equal("fade", (string?)ev["transition"]);
        Assert.Equal(6000L, (long)ev["ms"]!);
        Assert.False(ev.ContainsKey("source"));
        var k = Keeper();
        Assert.Empty(bus.Replay().Where(e => (string?)e["type"] == "scene"));
        k.Tick();
        var replay = bus.Subscribe();
        var got = Drain(replay).Single(e => (string?)e["type"] == "scene");
        Assert.Equal("goth", (string?)got["scene"]);
        Assert.Equal("cut", (string?)got["transition"]);
    }

    [Fact]
    public void Auto_waits_ten_minutes_and_a_settled_minute_before_switching()
    {
        var k = Keeper();
        var sub = bus.Subscribe();
        Assert.True(k.Tick());
        Assert.Equal("goth", k.Current);
        bus.Mood = "hyper";
        now += 30;
        Assert.False(k.Tick());
        now += 120;
        Assert.False(k.Tick());
        Assert.Equal("goth", k.Current);
        now += Scenes.MinHold;
        Assert.True(k.Tick());
        Assert.Equal("gamer", k.Current);
        var scenes = Drain(sub).Where(e => (string?)e["type"] == "scene").Select(e => (string)e["scene"]!).ToList();
        Assert.Equal(["goth", "gamer"], scenes);
        bus.Mood = "soft";
        now += 30;
        k.Tick();
        bus.Mood = "hyper";
        now += Scenes.MinHold;
        Assert.False(k.Tick());
        Assert.Equal("gamer", k.Current);
    }

    [Fact]
    public void A_flicker_in_mood_never_switches()
    {
        var k = Keeper();
        k.Tick();
        now += Scenes.MinHold + 1;
        for (var i = 0; i < 20; i++)
        {
            bus.Mood = i % 2 == 0 ? "hyper" : "smug";
            now += 20;
            Assert.False(k.Tick());
        }
        Assert.Equal("goth", k.Current);
    }

    [Fact]
    public void Her_tool_changes_now_holds_and_has_a_cooldown()
    {
        var k = Keeper();
        k.Tick();
        var r = new ToolRig();
        var output = r.Call("set_background", """{"scene": "sakura balcony", "minutes": 20}""");
        Assert.StartsWith("done", output);
        Assert.Equal("sakura", k.Current);
        Assert.Equal("her", k.Source);
        Assert.Contains("give it a minute", r.Call("set_background", """{"scene": "neon"}"""));
        now += Scenes.HerGap + 1;
        Assert.StartsWith("done", r.Call("set_background", """{"scene": "neon"}"""));
        Assert.StartsWith("error:", r.Call("set_background", """{"scene": "banana"}"""));
        bus.Mood = "hyper";
        now += 25 * 60;
        k.Tick();
        Assert.Equal("neon", k.Current);
        now += 6 * 60;
        k.Tick();
        now += Scenes.Settle + 1;
        Assert.True(k.Tick());
        Assert.Equal("gamer", k.Current);
        Assert.Equal("auto", k.Source);
    }

    [Fact]
    public void Owner_pin_beats_her_and_auto_until_released()
    {
        var k = Keeper();
        k.Tick();
        k.Owner("stage", 0);
        Assert.True(k.Pinned);
        var r = new ToolRig();
        Assert.Contains("ned picked", r.Call("set_background", """{"scene": "cozy"}"""));
        bus.Mood = "hyper";
        now += 24 * 3600;
        k.Tick();
        now += 120;
        k.Tick();
        Assert.Equal("stage", k.Current);
        k.Owner(null, 0);
        Assert.Equal("gamer", k.Current);
        Assert.Equal("auto", k.Source);
        k.Owner("fort", 30);
        now += 31 * 60;
        Assert.False(k.Pinned);
    }

    [Fact]
    public void Owner_pin_survives_a_restart()
    {
        var k = Keeper();
        k.Memory = memory;
        k.Tick();
        k.Owner("neon", 60);
        var fresh = new AvatarBus { Clock = () => now };
        var again = Scenes.Of(fresh);
        again.Memory = memory;
        again.Hour = _ => 14;
        again.Watching = () => false;
        again.Tick();
        Assert.Equal("neon", again.Current);
        Assert.Equal("owner", again.Source);
        now += 2 * 3600;
        var later = Scenes.Of(new AvatarBus { Clock = () => now });
        later.Memory = memory;
        later.Hour = _ => 14;
        later.Watching = () => false;
        later.Tick();
        Assert.Equal("goth", later.Current);
    }

    [Fact]
    public void Tool_is_offered_on_room_words_only_and_never_spoken()
    {
        var specs = Tools.Schemas().Select(s => (string)s!["function"]!["name"]!).ToList();
        Assert.Contains("set_background", specs);
        var r = new ToolRig();
        string Names(string text) => string.Join(",", r.Tools.SchemasFor(text).Select(s => (string)s!["function"]!["name"]!));
        Assert.Contains("set_background", Names("cinder change your background to the balcony"));
        Assert.DoesNotContain("set_background", Names("hey cinder how was your day"));
        Assert.NotNull(Tools.ToolTalk.Search("i used set_background lol"));
    }

    [Fact]
    public void Dashboard_scene_api_is_owner_only()
    {
        Keeper().Tick();
        var d = Dash(memory);
        var (info, set, bad, open, auto) = Go(d, async c =>
        {
            var info = await c.Get("/cinder/api/avatar/scene", K);
            var set = await Post(c, d, "/cinder/api/avatar/scene", new Row { ["scene"] = "cozy", ["minutes"] = 30L });
            var bad = await Post(c, d, "/cinder/api/avatar/scene", new Row { ["scene"] = "nope" });
            var open = await c.Get("/cinder/api/avatar/scene?token=abc");
            var auto = await Post(c, d, "/cinder/api/avatar/scene", new Row { ["auto"] = true });
            return (info, set, bad, open, auto);
        });
        Assert.Equal(200, info.Status);
        Assert.Equal("goth", (string?)info.Obj["scene"]);
        Assert.Equal(9, info.Obj["scenes"]!.AsArray().Count);
        Assert.Equal("cozy", (string?)set.Obj["scene"]);
        Assert.Equal("owner", (string?)set.Obj["source"]);
        Assert.InRange((long)set.Obj["hold_s"]!, 1790, 1800);
        Assert.Equal(400, bad.Status);
        Assert.Equal(401, open.Status);
        Assert.Equal("auto", (string?)auto.Obj["source"]);
    }

    [Fact]
    public void Page_scripts_get_the_scene_code()
    {
        var d = Dash(memory);
        var page = Go(d, c => c.Get("/cinder/avatar", K));
        Assert.Contains("CinderScene", page.Text);
        Assert.DoesNotContain("__SCENE__", page.Text);
        Assert.DoesNotContain("__", SceneRoutes.Script());
    }

    [Fact]
    public void Touch_events_are_whitelisted()
    {
        Assert.Null(Avatar.Clean(new JsonObject { ["type"] = "touch", ["part"] = "chest", ["kind"] = "boop" }));
        Assert.Null(Avatar.Clean(new JsonObject { ["type"] = "touch", ["part"] = "nose", ["kind"] = "lick" }));
        var ev = Avatar.Clean(new JsonObject { ["type"] = "touch", ["part"] = "tail", ["kind"] = "grab", ["who"] = "mia<b>\n", ["a"] = 7.5 })!;
        Assert.Equal("miab", (string?)ev["who"]);
        Assert.Equal(1.0, (double)ev["a"]!);
    }

    [Fact]
    public void Touches_reach_viewers_her_face_and_one_note_a_minute()
    {
        var sub = bus.Subscribe();
        Assert.Null(Touches.Poke("mia", "nose", "boop"));
        Assert.Equal("slow", Touches.Poke("mia", "nose", "boop"));
        now += 1;
        Assert.Null(Touches.Poke("joe", "tail", "grab", -0.5));
        Assert.Equal("bad", Touches.Poke("joe", "chest", "boop"));
        var evs = Drain(sub);
        Assert.Equal(2, evs.Count(e => (string?)e["type"] == "touch"));
        Assert.Equal("surprised", evs.Where(e => (string?)e["type"] == "emotion").Select(e => (string?)e["emotion"]).Single());
        var note = Touches.Note(now).Single();
        Assert.Contains("mia booped your nose", note);
        Assert.Contains("joe grabbed your tail", note);
        now += 5;
        Touches.Poke("mia", "head", "pet");
        Assert.Empty(Touches.Note(now));
        now += 61;
        Assert.Contains("mia pet your head", Touches.Note(now).Single());
        Assert.Empty(Touches.Note(now + 120));
    }

    [Fact]
    public void Touch_rate_limit_per_person()
    {
        var ok = 0;
        for (var i = 0; i < 100; i++)
        {
            now += 0.4;
            if (Touches.Poke("spam", "head", "pet") == null) ok++;
        }
        Assert.Equal(Touches.PerMinute, ok);
        Assert.Null(Touches.Poke("calm", "head", "pet"));
    }

    [Fact]
    public void Activity_touch_route_needs_a_token_and_tells_everyone()
    {
        var act = new Activity(memory, Config(), Platform(), relay: new Relay(bus), env: new Dictionary<string, string>(), clock: () => now, mono: () => now);
        var token = act.Signer.Mint("42", "mia").Token;
        var d = Dash(memory, platform: Platform());
        var app = WebApp.BuildApp(d, new Dictionary<string, string>(), act);
        var c = new LocalClient(app) { RunStartup = false };
        var sub = bus.Subscribe();
        bus.Loop = null;
        try
        {
            var bearer = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token };
            Assert.Equal(401, c.Post("/activity/api/touch", new Row { ["part"] = "nose", ["kind"] = "boop" }).GetAwaiter().GetResult().Status);
            Assert.Equal(200, c.Post("/activity/api/touch", new Row { ["part"] = "nose", ["kind"] = "boop" }, bearer).GetAwaiter().GetResult().Status);
            Assert.Equal(429, c.Post("/activity/api/touch", new Row { ["part"] = "nose", ["kind"] = "boop" }, bearer).GetAwaiter().GetResult().Status);
            now += 1;
            Assert.Equal(400, c.Post("/activity/api/touch", new Row { ["part"] = "chest", ["kind"] = "boop" }, bearer).GetAwaiter().GetResult().Status);
            var touch = Drain(sub).First(e => (string?)e["type"] == "touch");
            Assert.Equal("mia", (string?)touch["who"]);
            Assert.Equal("nose", (string?)touch["part"]);
        }
        finally
        {
            c.Close().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Owner_can_turn_touching_off()
    {
        Touches.Memory = memory;
        var d = Dash(memory);
        var (off, on) = Go(d, async c =>
        {
            var off = await Post(c, d, "/cinder/api/avatar/touch", new Row { ["on"] = false });
            var refused = Touches.Poke("mia", "nose", "boop");
            Assert.Equal("off", refused);
            var on = await Post(c, d, "/cinder/api/avatar/touch", new Row { ["on"] = true });
            return (off, on);
        });
        Assert.False((bool)off.Obj["on"]!);
        Assert.True((bool)on.Obj["on"]!);
        Assert.Null(Touches.Poke("mia", "nose", "boop"));
    }
}
