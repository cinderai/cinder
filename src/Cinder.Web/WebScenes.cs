using Cinder.Core;

namespace Cinder.Web;

public sealed class SceneRoutes(Dash dash, AvatarBus? bus = null)
{
    public Dash Dash { get; } = dash;
    public AvatarBus Bus { get; } = bus ?? Avatar.Bus;
    SceneKeeper Keeper => Scenes.Of(Bus);
    OutfitKeeper Closet => Outfits.Of(Bus);

    public static string Script() => WebUi.Read("avatar-scene.js");

    static readonly System.Text.RegularExpressions.Regex Plate = new("^(scene-[a-z]+-(wide|tall)\\.webp|scenes\\.json)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string? PlatePath(string name)
    {
        if (!Plate.IsMatch(name)) return null;
        var path = System.IO.Path.Join(WebUi.Here, "scenes", name);
        var info = new FileInfo(path);
        return info.Exists && info.LinkTarget == null && info.Length <= 1024 * 1024 ? path : null;
    }

    static readonly System.Text.RegularExpressions.Regex Thumb = new("^outfit-([a-z]{3,16})\\.webp$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string? ThumbPath(string name)
    {
        var m = Thumb.Match(name);
        if (!m.Success || !Outfits.Names.Contains(m.Groups[1].Value)) return null;
        var info = new FileInfo(System.IO.Path.Join(WebUi.Here, "outfits", m.Groups[1].Value + ".webp"));
        return info.Exists && info.LinkTarget == null && info.Length <= 512 * 1024 ? info.FullName : null;
    }

    public static Reply? PlateReply(string name)
    {
        var path = PlatePath(name);
        if (path == null && ThumbPath(name) is { } thumb) path = thumb;
        if (path == null) return null;
        var reply = Reply.Bytes(File.ReadAllBytes(path), name.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "image/webp");
        reply.Set("X-Content-Type-Options", "nosniff");
        return reply;
    }

    public void Mount(Router app, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            app.Get(prefix + "/api/avatar/scene", Info, this, "scene");
            app.Post(prefix + "/api/avatar/scene", Change, this, "scene_set");
            app.Get(prefix + "/api/avatar/touch", TouchInfo, this, "touch");
            app.Post(prefix + "/api/avatar/touch", TouchSwitch, this, "touch_set");
            app.Get(prefix + "/api/avatar/outfit", OutfitInfo, this, "outfit");
            app.Post(prefix + "/api/avatar/outfit", OutfitChange, this, "outfit_set");
            app.Get(prefix + "/api/avatar/menu", MenuInfo, this, "menu");
            app.Post(prefix + "/api/avatar/express", Express, this, "express");
            app.Post(prefix + "/api/avatar/mood", MoodSet, this, "mood_set");
            app.Post(prefix + "/api/avatar/reset", Reset, this, "reset");
        }
    }

    static double Minutes(object? raw)
    {
        if (raw is not (long or double)) return 0;
        try
        {
            return Math.Max(0, Py.Float(raw));
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            return 0;
        }
    }

    public Task<Reply> OutfitInfo(Req req) => Task.FromResult(Dash.Answer(PyJson.ToPlain(Closet.Info())));

    public Task<Reply> OutfitChange(Req req)
    {
        var data = Dash.Body(req);
        var auto = Dash.Get(data, "auto") is true || Dash.Get(data, "outfit") is "auto";
        string? outfit = null;
        if (!auto)
        {
            outfit = Outfits.Resolve(Dash.Get(data, "outfit"));
            if (outfit == null) return Task.FromResult(Dash.Answer(new Row { ["error"] = "outfit must be auto or one of " + string.Join(", ", Outfits.Names) }, 400));
        }
        Closet.Owner(outfit, Minutes(Dash.Get(data, "minutes")));
        return OutfitInfo(req);
    }

    Row Pin()
    {
        var face = Bus.Pinned();
        var left = Bus.Pin is { } pin ? Math.Max(0, pin.Until - Bus.Clock()) : 0;
        return new Row { ["emotion"] = face, ["left_s"] = (long)Math.Ceiling(left) };
    }

    public Task<Reply> MenuInfo(Req req) => Task.FromResult(Dash.Answer(new Row
    {
        ["scene"] = PyJson.ToPlain(Keeper.Info()),
        ["outfit"] = PyJson.ToPlain(Closet.Info()),
        ["touch"] = Touches.On,
        ["mood"] = Bus.Mood,
        ["moods"] = Avatar.Moods.ToList(),
        ["emotions"] = Avatar.Emotions.ToList(),
        ["pin"] = Pin(),
        ["viewers"] = (long)Bus.Subs.Count,
    }));

    public Task<Reply> Express(Req req)
    {
        var data = Dash.Body(req);
        if (Dash.Get(data, "emotion") is "auto" || Dash.Get(data, "auto") is true)
        {
            Avatar.Express("neutral", 1, Bus);
            Bus.Pin = null;
            return MenuInfo(req);
        }
        var seconds = Minutes(Dash.Get(data, "seconds"));
        if (Avatar.Express(Dash.Get(data, "emotion"), seconds > 0 ? seconds : 8, Bus) == null)
            return Task.FromResult(Dash.Answer(new Row { ["error"] = "emotion must be auto or one of " + string.Join(", ", Avatar.Emotions) }, 400));
        return MenuInfo(req);
    }

    public Task<Reply> MoodSet(Req req)
    {
        var data = Dash.Body(req);
        var mood = Avatar.Resolve(Dash.Get(data, "mood"), Avatar.Moods);
        if (mood == null) return Task.FromResult(Dash.Answer(new Row { ["error"] = "mood must be one of " + string.Join(", ", Avatar.Moods) }, 400));
        var minutes = Minutes(Dash.Get(data, "minutes"));
        Vibe.ApplyMood(Dash.Memory, mood, Math.Min(240, minutes > 0 ? Math.Max(5, minutes) : 45), Dash.Clock());
        return MenuInfo(req);
    }

    public Task<Reply> Reset(Req req)
    {
        Keeper.Owner(null, 0);
        Closet.Owner(null, 0);
        Avatar.Express("neutral", 1, Bus);
        Bus.Pin = null;
        return MenuInfo(req);
    }

    public Task<Reply> Info(Req req) => Task.FromResult(Dash.Answer(PyJson.ToPlain(Keeper.Info())));

    public Task<Reply> TouchInfo(Req req) => Task.FromResult(Dash.Answer(new Row { ["on"] = Touches.On }));

    public Task<Reply> TouchSwitch(Req req)
    {
        var data = Dash.Body(req);
        if (Dash.Get(data, "on") is not bool on) return Task.FromResult(Dash.Answer(new Row { ["error"] = "on must be true or false" }, 400));
        Touches.Switch(on);
        return TouchInfo(req);
    }

    public Task<Reply> Change(Req req)
    {
        var data = Dash.Body(req);
        var auto = Dash.Get(data, "auto") is true || Dash.Get(data, "scene") is "auto";
        string? scene = null;
        if (!auto)
        {
            scene = Scenes.Resolve(Dash.Get(data, "scene"));
            if (scene == null) return Task.FromResult(Dash.Answer(new Row { ["error"] = "scene must be auto or one of " + string.Join(", ", Scenes.Names) }, 400));
        }
        double minutes = 0;
        if (Dash.Get(data, "minutes") is long or double)
        {
            try
            {
                minutes = Math.Max(0, Py.Float(Dash.Get(data, "minutes")));
            }
            catch (Exception err) when (err is TypeError or ValueError)
            {
                minutes = 0;
            }
        }
        Keeper.Owner(scene, minutes);
        return Info(req);
    }

    public static SceneRoutes Mount(Dash dash, Router app, IReadOnlyList<string> prefixes, AvatarBus? bus = null)
    {
        var routes = new SceneRoutes(dash, bus);
        routes.Mount(app, prefixes);
        return routes;
    }
}
