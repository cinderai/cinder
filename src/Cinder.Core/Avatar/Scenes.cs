using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class Scenes
{
    public static readonly string[] Names = ["goth", "cozy", "gamer", "morning", "sakura", "neon", "fort", "stage", "plain"];
    public static readonly string[] Transitions = ["fade", "cut", "dip"];
    public static readonly string[] Sources = ["auto", "her", "owner"];
    public const string Default = "goth";
    public const double MinHold = 600;
    public const double Settle = 60;
    public const double HerGap = 60;
    public const double TickSeconds = 15;
    public const long FadeMs = 1600;

    public static readonly Dictionary<string, string> Aliases = new()
    {
        ["default"] = "goth", ["gothic"] = "goth", ["rain"] = "goth", ["rainy"] = "goth", ["dark"] = "goth", ["myroom"] = "goth", ["home"] = "goth",
        ["bedroom"] = "cozy", ["night"] = "cozy", ["bed"] = "cozy", ["sleepy"] = "cozy", ["comfy"] = "cozy", ["moon"] = "cozy",
        ["gaming"] = "gamer", ["rgb"] = "gamer", ["desk"] = "gamer", ["setup"] = "gamer", ["pc"] = "gamer",
        ["sunny"] = "morning", ["sun"] = "morning", ["day"] = "morning", ["bright"] = "morning",
        ["balcony"] = "sakura", ["dusk"] = "sakura", ["sunset"] = "sakura", ["cherry"] = "sakura", ["cherryblossom"] = "sakura",
        ["city"] = "neon", ["rooftop"] = "neon", ["cyber"] = "neon", ["cyberpunk"] = "neon",
        ["blanketfort"] = "fort", ["blanket"] = "fort", ["nest"] = "fort", ["cuddle"] = "fort", ["cuddlenest"] = "fort",
        ["streaming"] = "stage", ["stream"] = "stage", ["concert"] = "stage", ["live"] = "stage", ["show"] = "stage",
        ["none"] = "plain", ["empty"] = "plain", ["transparent"] = "plain", ["chroma"] = "plain", ["blank"] = "plain",
    };

    public static readonly Dictionary<string, string> Titles = new()
    {
        ["goth"] = "her dark rainy room", ["cozy"] = "cozy bedroom at night", ["gamer"] = "gamer setup", ["morning"] = "sunny morning room",
        ["sakura"] = "sakura balcony at dusk", ["neon"] = "neon rooftop in the rain", ["fort"] = "blanket fort", ["stage"] = "stage with lights", ["plain"] = "plain dark",
    };

    public static readonly JsonObject Spec = new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = "set_background",
            ["description"] = "Change the room behind your animated avatar, silently. scene is one of goth (your dark rainy room, home), cozy (bedroom at night), gamer, morning (sunny room), sakura (balcony at dusk), neon (city rooftop in the rain), fort (blanket fort), stage (for streaming or performing), plain. It stays for minutes (10 to 240, default 30), then picks itself again by your mood and the time. Use it rarely, when the vibe really changes or someone asks. Never mention it unless asked.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["scene"] = new JsonObject { ["type"] = "string" }, ["minutes"] = new JsonObject { ["type"] = "integer" } },
                ["required"] = new JsonArray("scene"),
            },
        },
    };

    public static readonly PyRegex Trigger = Py.Re(@"\b(background|backdrop|wallpaper|scenery|scene|(?:your|ur|the)\s+room|blanket\s*fort|balcony|rooftop|bedroom|sakura|stage)\b", PyReFlags.I);

    static readonly PyRegex notLetters = Py.Re(@"[^a-z]");
    static readonly ConditionalWeakTable<AvatarBus, SceneKeeper> keepers = new();

    public static SceneKeeper Of(AvatarBus bus) => keepers.GetValue(bus, h => new SceneKeeper(h));

    public static SceneKeeper Keeper => Of(Avatar.Bus);

    public static string? Resolve(object? name)
    {
        var whole = One(name);
        if (whole != null) return whole;
        foreach (var word in Py.Lower(Py.Str(Py.Truthy(name) ? name : "")).Split([' ', '-', '_', ',', '.'], StringSplitOptions.RemoveEmptyEntries))
            if (One(word) is { } hit) return hit;
        return null;
    }

    static string? One(object? name)
    {
        var key = notLetters.Sub("", Py.Lower(Py.Str(Py.Truthy(name) ? name : "")));
        if (key.EndsWith("room") && key.Length > 4 && !Names.Contains(key) && !Aliases.ContainsKey(key)) key = key[..^4];
        key = Aliases.TryGetValue(key, out var alias) ? alias : key;
        return Names.Contains(key) ? key : null;
    }

    public static string Auto(string? mood, int hour, bool watching)
    {
        if (watching) return "gamer";
        var night = hour >= 22 || hour < 6;
        if (hour >= 2 && hour < 6) return "cozy";
        if (mood == "sleepy" && night) return "cozy";
        if (mood is "hyper" or "chaotic") return "gamer";
        if (mood is "soft" or "curious" && hour >= 7 && hour < 11) return "morning";
        if (mood == "soft" && hour >= 17 && hour < 20) return "sakura";
        return Default;
    }

    static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)v! : null;

    public static JsonObject? Clean(JsonObject ev, long t)
    {
        var scene = Text(ev["scene"]);
        if (scene == null || !Names.Contains(scene)) return null;
        var transition = Text(ev["transition"]) is { } tr && Transitions.Contains(tr) ? tr : "fade";
        long ms = FadeMs;
        var raw = ev["ms"] == null ? null : PyJson.ToPlain(ev["ms"]);
        if (raw is long or double) ms = (long)Math.Max(0, Math.Min(6000, Py.Float(raw)));
        var output = new JsonObject { ["t"] = t, ["type"] = "scene", ["scene"] = scene, ["transition"] = transition, ["ms"] = ms };
        if (Text(ev["source"]) is { } src && Sources.Contains(src)) output["source"] = src;
        return output;
    }

    public static IEnumerable<JsonObject> Replay(AvatarBus bus, long now)
    {
        if (!keepers.TryGetValue(bus, out var keeper) || keeper.Current == null) return [];
        return [new JsonObject { ["t"] = now, ["type"] = "scene", ["scene"] = keeper.Current, ["transition"] = "cut", ["ms"] = 0L, ["source"] = keeper.Source }];
    }

    public static Task<string?> Tool(RunContext ctx, ToolArgs a) => Task.FromResult<string?>(Keeper.Her(a.Get("scene"), a.Get("minutes", 30L)));
}

public sealed class SceneKeeper(AvatarBus bus)
{
    readonly object gate = new();
    CancellationTokenSource? stopping;
    Task? runner;
    string? candidate;
    double candidateSince = -1e9;
    double herAt = -1e9;

    public AvatarBus Bus { get; } = bus;
    public string? Current { get; private set; }
    public string Source { get; private set; } = "auto";
    public double Since { get; private set; } = -1e9;
    public double HoldUntil { get; private set; } = -1e9;
    public Memory? Memory { get; set; }
    public Func<bool> Watching { get; set; } = () => Steam.Playing || Sharing.Live.Sessions.Count > 0;
    public Func<double, int> Hour { get; set; } = now => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000)), CinderCore.Zone).Hour;

    double Now() => Bus.Clock();

    public bool Pinned => Source == "owner" && Now() < HoldUntil;

    public string Shown => Current ?? Scenes.Default;

    bool SafeWatching()
    {
        try
        {
            return Watching();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public string AutoPick() => Scenes.Auto(Bus.Mood, Hour(Now()), SafeWatching());

    bool Show(string scene, string source, double hold, string transition)
    {
        var now = Now();
        var changed = scene != Current;
        Current = scene;
        Source = source;
        HoldUntil = hold > 0 ? now + hold : -1e9;
        if (changed) Since = now;
        Save();
        if (!changed) return false;
        Bus.Publish(new JsonObject { ["type"] = "scene", ["scene"] = scene, ["transition"] = transition, ["ms"] = transition == "cut" ? 0L : Scenes.FadeMs, ["source"] = source });
        return true;
    }

    public string Her(object? name, object? minutes)
    {
        lock (gate)
        {
            var scene = Scenes.Resolve(name) ?? throw new ValueError(Py.F("not a background you have, pick one of %s", string.Join(", ", Scenes.Names)));
            if (Pinned) return "ned picked this background for now, leave it";
            var now = Now();
            if (scene == Current)
            {
                Source = "her";
                HoldUntil = now + Minutes(minutes) * 60;
                Save();
                return Py.F("that's already your background (%s)", Scenes.Titles[scene]);
            }
            if (now - herAt < Scenes.HerGap) return "you just changed it, give it a minute";
            herAt = now;
            Show(scene, "her", Minutes(minutes) * 60, "fade");
            return Py.F("done, your background is now %s. don't mention it unless someone asked", Scenes.Titles[scene]);
        }
    }

    static double Minutes(object? minutes)
    {
        try
        {
            var m = Py.Float(minutes ?? 30L);
            return m < 10 ? 10 : m > 240 ? 240 : m;
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            return 30;
        }
    }

    public bool Owner(string? scene, double minutes)
    {
        lock (gate)
        {
            if (scene == null)
            {
                Source = "auto";
                HoldUntil = -1e9;
                candidate = null;
                var pick = AutoPick();
                if (!Show(pick, "auto", 0, "fade")) Save();
                return true;
            }
            var hold = minutes > 0 ? Math.Min(minutes, 7 * 24 * 60) * 60 : 365 * 24 * 3600.0;
            if (!Show(scene, "owner", hold, "fade"))
            {
                Source = "owner";
                HoldUntil = Now() + hold;
                Save();
            }
            return true;
        }
    }

    public bool Tick()
    {
        lock (gate)
        {
            var now = Now();
            var pick = AutoPick();
            if (Current == null)
            {
                var held = Load();
                if (held == null) return Show(pick, "auto", 0, "fade");
                return Show(held, Source, HoldUntil - now, "fade");
            }
            if (now < HoldUntil) return false;
            if (Source != "auto")
            {
                Source = "auto";
                Save();
            }
            if (pick == Current)
            {
                candidate = null;
                return false;
            }
            if (pick != candidate)
            {
                candidate = pick;
                candidateSince = now;
                return false;
            }
            if (now - candidateSince < Scenes.Settle || now - Since < Scenes.MinHold) return false;
            candidate = null;
            return Show(pick, "auto", 0, "fade");
        }
    }

    public JsonObject Info()
    {
        lock (gate)
        {
            var now = Now();
            return new JsonObject
            {
                ["scene"] = Shown,
                ["title"] = Scenes.Titles[Shown],
                ["source"] = Source,
                ["hold_s"] = HoldUntil > now ? (long)Math.Ceiling(HoldUntil - now) : 0L,
                ["auto_pick"] = AutoPick(),
                ["scenes"] = new JsonArray(Scenes.Names.Select(n => (JsonNode?)new JsonObject { ["name"] = n, ["title"] = Scenes.Titles[n] }).ToArray()),
            };
        }
    }

    void Save()
    {
        if (Memory == null || Current == null) return;
        try
        {
            Memory.SetState("scene", PyJson.Dumps(new JsonObject { ["scene"] = Current, ["source"] = Source, ["until"] = HoldUntil }, JsonStyle.Compact));
        }
        catch (Exception err)
        {
            Avatar.Oops("scene save", err);
        }
    }

    string? Load()
    {
        if (Memory == null) return null;
        try
        {
            if (Memory.GetState("scene") is not { Length: > 0 } raw || PyJson.Loads(raw) is not JsonObject held) return null;
            var scene = Scenes.Resolve((string?)held["scene"]);
            var source = (string?)held["source"];
            var until = held["until"] is JsonValue u ? Py.Float(PyJson.ToPlain(u)) : -1e9;
            if (scene == null || source == null || !Scenes.Sources.Contains(source) || source == "auto" || until <= Now()) return null;
            Source = source;
            HoldUntil = until;
            return scene;
        }
        catch (Exception err)
        {
            Avatar.Oops("scene load", err);
            return null;
        }
    }

    public void Start()
    {
        if (runner != null && !runner.IsCompleted) return;
        stopping = new CancellationTokenSource();
        var ct = stopping.Token;
        runner = Aio.Spawn(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    Tick();
                    await Task.Delay(TimeSpan.FromSeconds(Scenes.TickSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception err)
                {
                    Avatar.Oops("scene", err);
                }
            }
        });
    }

    public async Task Stop()
    {
        stopping?.Cancel();
        if (runner != null)
        {
            try
            {
                await runner;
            }
            catch (OperationCanceledException)
            {
            }
        }
        runner = null;
    }
}
