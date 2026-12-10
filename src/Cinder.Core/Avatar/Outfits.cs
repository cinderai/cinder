using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class Outfits
{
    public static readonly string[] Names = ["hoodie", "midnight", "wine", "forest", "pajamas", "sweater", "buttonup", "turtleneck", "striped", "bandtee", "tankcardigan", "denim", "leather", "gothdress", "witch", "maid", "yukata", "sailor", "blazer", "turtleknit", "flannel", "sleepshirt", "trackjacket", "robe", "zipjacket", "cathoodie", "wintercoat"];
    const int Classic = 6;
    public static readonly string[] Sources = ["auto", "her", "owner"];
    public const string Default = "hoodie";
    public const double MinHold = 900;
    public const double Settle = 120;
    public const double HerGap = 90;
    public const double TickSeconds = 20;
    public const long FadeMs = 700;

    public static readonly Dictionary<string, string> Aliases = new()
    {
        ["default"] = "hoodie", ["usual"] = "hoodie", ["normal"] = "hoodie", ["navy"] = "hoodie", ["blue"] = "hoodie", ["hoody"] = "hoodie", ["home"] = "hoodie",
        ["black"] = "midnight", ["dark"] = "midnight", ["goth"] = "midnight", ["charcoal"] = "midnight",
        ["red"] = "wine", ["burgundy"] = "wine", ["maroon"] = "wine", ["crimson"] = "wine",
        ["green"] = "forest", ["emerald"] = "forest",
        ["pjs"] = "pajamas", ["pyjamas"] = "pajamas", ["pajama"] = "pajamas", ["sleepwear"] = "pajamas", ["bed"] = "pajamas", ["bedtime"] = "pajamas", ["lavender"] = "pajamas", ["purple"] = "pajamas", ["stars"] = "pajamas",
        ["knit"] = "sweater", ["cream"] = "sweater", ["jumper"] = "sweater", ["cozy"] = "sweater", ["beige"] = "sweater", ["warm"] = "sweater",
        ["shirt"] = "buttonup", ["tie"] = "buttonup", ["necktie"] = "buttonup", ["dressshirt"] = "buttonup", ["whiteshirt"] = "buttonup", ["collared"] = "buttonup",
        ["stripes"] = "striped", ["stripe"] = "striped", ["longsleeve"] = "striped", ["breton"] = "striped",
        ["tee"] = "bandtee", ["tshirt"] = "bandtee", ["band"] = "bandtee", ["bandshirt"] = "bandtee", ["bandtshirt"] = "bandtee",
        ["cardigan"] = "tankcardigan", ["tank"] = "tankcardigan", ["tanktop"] = "tankcardigan",
        ["jeanjacket"] = "denim", ["denimjacket"] = "denim", ["jeans"] = "denim",
        ["biker"] = "leather", ["leatherjacket"] = "leather", ["punk"] = "leather", ["rocker"] = "leather",
        ["corset"] = "gothdress", ["lace"] = "gothdress", ["gothic"] = "gothdress", ["lolita"] = "gothdress", ["gothlolita"] = "gothdress", ["gothicdress"] = "gothdress",
        ["cape"] = "witch", ["witchy"] = "witch", ["halloween"] = "witch", ["wizard"] = "witch",
        ["cafe"] = "maid", ["apron"] = "maid", ["cafemaid"] = "maid",
        ["kimono"] = "yukata", ["obi"] = "yukata", ["japanese"] = "yukata",
        ["sailorcollar"] = "sailor", ["sailorblouse"] = "sailor",
        ["suit"] = "blazer", ["office"] = "blazer", ["formal"] = "blazer", ["work"] = "blazer",
        ["oversized"] = "turtleknit", ["chunky"] = "turtleknit", ["chunkyknit"] = "turtleknit", ["baggy"] = "turtleknit", ["turtlesweater"] = "turtleknit",
        ["plaid"] = "flannel", ["lumberjack"] = "flannel",
        ["pajamashirt"] = "sleepshirt", ["pjshirt"] = "sleepshirt", ["nightshirt"] = "sleepshirt", ["satin"] = "sleepshirt", ["pajamatop"] = "sleepshirt",
        ["track"] = "trackjacket", ["retro"] = "trackjacket", ["tracksuit"] = "trackjacket",
        ["bathrobe"] = "robe", ["fluffy"] = "robe", ["blanket"] = "robe", ["snuggle"] = "robe", ["cozyrobe"] = "robe",
        ["zip"] = "zipjacket", ["windbreaker"] = "zipjacket", ["sporty"] = "zipjacket", ["athletic"] = "zipjacket", ["gym"] = "zipjacket", ["zipup"] = "zipjacket",
        ["catears"] = "cathoodie", ["catear"] = "cathoodie", ["nyan"] = "cathoodie", ["kitty"] = "cathoodie", ["catsweater"] = "cathoodie", ["cathood"] = "cathoodie",
        ["coat"] = "wintercoat", ["scarf"] = "wintercoat", ["winter"] = "wintercoat", ["parka"] = "wintercoat",
    };

    public static readonly Dictionary<string, string> Titles = new()
    {
        ["hoodie"] = "her usual dark hoodie", ["midnight"] = "black hoodie", ["wine"] = "wine red hoodie",
        ["forest"] = "forest green hoodie", ["pajamas"] = "lavender pajamas with stars", ["sweater"] = "cream knit sweater",
        ["buttonup"] = "white button-up shirt with a loose tie", ["turtleneck"] = "black turtleneck under a white coat", ["striped"] = "striped long-sleeve tee",
        ["bandtee"] = "plain black t-shirt", ["tankcardigan"] = "tank top with an open beige cardigan", ["denim"] = "denim jacket over a tee",
        ["leather"] = "black leather biker jacket", ["gothdress"] = "gothic lace-trim dress with puffy sleeves", ["witch"] = "witch outfit with a cape",
        ["maid"] = "cafe maid dress with an apron", ["yukata"] = "yukata with an obi", ["sailor"] = "sailor-collar blouse",
        ["blazer"] = "white blazer and tie", ["turtleknit"] = "oversized turtleneck knit", ["flannel"] = "flannel shirt",
        ["sleepshirt"] = "pajama button shirt", ["trackjacket"] = "retro track jacket",
        ["robe"] = "cozy fluffy robe", ["zipjacket"] = "sporty zip jacket", ["cathoodie"] = "pink hoodie with a cat face",
        ["wintercoat"] = "winter coat with a scarf",
    };

    public static readonly JsonObject Spec = new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = "set_outfit",
            ["description"] = "Change what you are wearing on your animated avatar, silently. outfit is one of hoodie (your usual dark hoodie), midnight (black hoodie), wine (red hoodie), forest (green hoodie), pajamas (lavender with stars), sweater (cream knit), buttonup (white shirt and loose tie), turtleneck (black), striped (long-sleeve tee), bandtee (plain black tee), tankcardigan (tank top and open cardigan), denim (jacket over a tee), leather (biker jacket), gothdress (gothic lace corset dress), witch (cape), maid (cafe maid dress), yukata (kimono with obi), sailor (sailor-collar blouse), blazer (shirt and blazer), turtleknit (oversized sweater), flannel (shirt), sleepshirt (pajama button shirt), trackjacket, robe (cozy fluffy), zipjacket (sporty), cathoodie (hoodie with cat ears), wintercoat (coat and scarf). It stays for minutes (10 to 240, default 60), then picks itself again by your mood and the time. Use it rarely, when the vibe really changes or someone asks. Never mention it unless asked.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["outfit"] = new JsonObject { ["type"] = "string" }, ["minutes"] = new JsonObject { ["type"] = "integer" } },
                ["required"] = new JsonArray("outfit"),
            },
        },
    };

    public static readonly PyRegex Trigger = Py.Re(@"\b(outfit|outfits|clothes|clothing|wearing|wear|change\s+(?:into|your)|hoodie|pajamas|pyjamas|pjs|sweater|jumper|dressed|dress\s*up|dress|shirt|tee|t-shirt|tank\s*top|cardigan|jacket|blazer|suit|coat|scarf|robe|kimono|yukata|maid|witch|costume|turtleneck|flannel|denim|leather|corset|apron|necktie|uniform)\b", PyReFlags.I);

    static readonly PyRegex notLetters = Py.Re(@"[^a-z]");
    static readonly ConditionalWeakTable<AvatarBus, OutfitKeeper> keepers = new();

    public static OutfitKeeper Of(AvatarBus bus) => keepers.GetValue(bus, h => new OutfitKeeper(h));

    public static OutfitKeeper Keeper => Of(Avatar.Bus);

    public static string? Resolve(object? name)
    {
        var whole = One(name);
        if (whole != null) return whole;
        var words = Py.Lower(Py.Str(Py.Truthy(name) ? name : "")).Split([' ', '-', '_', ',', '.'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words)
            if (One(word) is { } hit && Array.IndexOf(Names, hit) >= Classic) return hit;
        foreach (var word in words)
            if (One(word) is { } hit) return hit;
        return null;
    }

    static string? One(object? name)
    {
        var key = notLetters.Sub("", Py.Lower(Py.Str(Py.Truthy(name) ? name : "")));
        key = Aliases.TryGetValue(key, out var alias) ? alias : key;
        return Names.Contains(key) ? key : null;
    }

    public static string Auto(string? mood, int hour, string? scene = null)
    {
        var night = hour >= 23 || hour < 6;
        var cozyRoom = scene is "cozy" or "fort";
        if (night) return scene == "fort" ? "robe" : scene == "cozy" ? "sleepshirt" : "pajamas";
        if (mood == "sleepy" && (hour >= 21 || hour < 9)) return cozyRoom ? "robe" : "pajamas";
        if (scene == "sakura") return "yukata";
        if (scene == "gamer") return mood is "hyper" or "chaotic" ? "zipjacket" : "trackjacket";
        if (scene == "neon") return "leather";
        if (scene == "stage") return mood is "hyper" or "chaotic" ? "bandtee" : "gothdress";
        if (scene == "fort") return "robe";
        if (mood == "hyper") return hour >= 10 && hour < 20 ? "maid" : "wine";
        if (mood == "chaotic") return hour >= 10 && hour < 20 ? "cathoodie" : "wine";
        if (mood == "sassy") return hour >= 15 ? "leather" : "midnight";
        if (mood == "smug") return hour >= 20 ? "witch" : "denim";
        if (mood == "curious" && hour >= 6 && hour < 12) return "blazer";
        if (scene == "morning" && mood != "soft") return "blazer";
        if (mood == "soft" && hour >= 6 && hour < 12) return "sweater";
        if (mood == "soft" && hour >= 17 && hour < 21) return "sweater";
        if (mood == "soft" && hour >= 12 && hour < 17) return "flannel";
        if (mood == "curious") return "turtleneck";
        return Default;
    }

    static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)v! : null;

    public static JsonObject? Clean(JsonObject ev, long t)
    {
        var outfit = Text(ev["outfit"]);
        if (outfit == null || !Names.Contains(outfit)) return null;
        long ms = FadeMs;
        var raw = ev["ms"] == null ? null : PyJson.ToPlain(ev["ms"]);
        if (raw is long or double) ms = (long)Math.Max(0, Math.Min(4000, Py.Float(raw)));
        var output = new JsonObject { ["t"] = t, ["type"] = "outfit", ["outfit"] = outfit, ["ms"] = ms };
        if (Text(ev["source"]) is { } src && Sources.Contains(src)) output["source"] = src;
        return output;
    }

    public static IEnumerable<JsonObject> Replay(AvatarBus bus, long now)
    {
        if (!keepers.TryGetValue(bus, out var keeper) || keeper.Current == null) return [];
        return [new JsonObject { ["t"] = now, ["type"] = "outfit", ["outfit"] = keeper.Current, ["ms"] = 0L, ["source"] = keeper.Source }];
    }

    public static Task<string?> Tool(RunContext ctx, ToolArgs a) => Task.FromResult<string?>(Keeper.Her(a.Get("outfit"), a.Get("minutes", 60L)));
}

public sealed class OutfitKeeper(AvatarBus bus)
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
    public Func<double, int> Hour { get; set; } = now => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000)), CinderCore.Zone).Hour;

    double Now() => Bus.Clock();

    public bool Pinned => Source == "owner" && Now() < HoldUntil;

    public string Shown => Current ?? Outfits.Default;

    public string AutoPick() => Outfits.Auto(Bus.Mood, Hour(Now()), Scenes.Of(Bus).Shown);

    bool Show(string outfit, string source, double hold)
    {
        var now = Now();
        var changed = outfit != Current;
        Current = outfit;
        Source = source;
        HoldUntil = hold > 0 ? now + hold : -1e9;
        if (changed) Since = now;
        Save();
        if (!changed) return false;
        Bus.Publish(new JsonObject { ["type"] = "outfit", ["outfit"] = outfit, ["ms"] = Outfits.FadeMs, ["source"] = source });
        return true;
    }

    public string Her(object? name, object? minutes)
    {
        lock (gate)
        {
            var outfit = Outfits.Resolve(name) ?? throw new ValueError(Py.F("not an outfit you have, pick one of %s", string.Join(", ", Outfits.Names)));
            if (Pinned) return "ned picked what you wear for now, leave it";
            var now = Now();
            if (outfit == Current)
            {
                Source = "her";
                HoldUntil = now + Minutes(minutes) * 60;
                Save();
                return Py.F("you're already wearing that (%s)", Outfits.Titles[outfit]);
            }
            if (now - herAt < Outfits.HerGap) return "you just changed, give it a minute";
            herAt = now;
            Show(outfit, "her", Minutes(minutes) * 60);
            return Py.F("done, you're now wearing %s. don't mention it unless someone asked", Outfits.Titles[outfit]);
        }
    }

    static double Minutes(object? minutes)
    {
        try
        {
            var m = Py.Float(minutes ?? 60L);
            return m < 10 ? 10 : m > 240 ? 240 : m;
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            return 60;
        }
    }

    public bool Owner(string? outfit, double minutes)
    {
        lock (gate)
        {
            if (outfit == null)
            {
                Source = "auto";
                HoldUntil = -1e9;
                candidate = null;
                if (!Show(AutoPick(), "auto", 0)) Save();
                return true;
            }
            var hold = minutes > 0 ? Math.Min(minutes, 7 * 24 * 60) * 60 : 365 * 24 * 3600.0;
            if (!Show(outfit, "owner", hold))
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
                if (held == null) return Show(pick, "auto", 0);
                return Show(held, Source, HoldUntil - now);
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
            if (now - candidateSince < Outfits.Settle || now - Since < Outfits.MinHold) return false;
            candidate = null;
            return Show(pick, "auto", 0);
        }
    }

    public JsonObject Info()
    {
        lock (gate)
        {
            var now = Now();
            return new JsonObject
            {
                ["outfit"] = Shown,
                ["title"] = Outfits.Titles[Shown],
                ["source"] = Source,
                ["hold_s"] = HoldUntil > now ? (long)Math.Ceiling(HoldUntil - now) : 0L,
                ["auto_pick"] = AutoPick(),
                ["outfits"] = new JsonArray(Outfits.Names.Select(n => (JsonNode?)new JsonObject { ["name"] = n, ["title"] = Outfits.Titles[n] }).ToArray()),
            };
        }
    }

    void Save()
    {
        if (Memory == null || Current == null) return;
        try
        {
            Memory.SetState("outfit", PyJson.Dumps(new JsonObject { ["outfit"] = Current, ["source"] = Source, ["until"] = HoldUntil }, JsonStyle.Compact));
        }
        catch (Exception err)
        {
            Avatar.Oops("outfit save", err);
        }
    }

    string? Load()
    {
        if (Memory == null) return null;
        try
        {
            if (Memory.GetState("outfit") is not { Length: > 0 } raw || PyJson.Loads(raw) is not JsonObject held) return null;
            var outfit = Outfits.Resolve((string?)held["outfit"]);
            var source = (string?)held["source"];
            var until = held["until"] is JsonValue u ? Py.Float(PyJson.ToPlain(u)) : -1e9;
            if (outfit == null || source == null || !Outfits.Sources.Contains(source) || source == "auto" || until <= Now()) return null;
            Source = source;
            HoldUntil = until;
            return outfit;
        }
        catch (Exception err)
        {
            Avatar.Oops("outfit load", err);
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
                    await Task.Delay(TimeSpan.FromSeconds(Outfits.TickSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception err)
                {
                    Avatar.Oops("outfit", err);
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
