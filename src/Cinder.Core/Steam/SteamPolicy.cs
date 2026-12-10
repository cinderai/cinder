using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record StoreInfo(long AppId, string Name, string Type, bool IsFree, string Price, int RequiredAge, string Esrb, IReadOnlyList<int> Descriptors, IReadOnlyList<int> Categories, bool Windows, bool Linux, string Short, double? SizeGb);

public sealed record StoreHit(long AppId, string Name, bool IsFree, string Price, bool Windows, bool Linux);

public interface ISteamStore
{
    Task<List<StoreHit>> Search(string term);

    Task<StoreInfo?> Details(long appId);
}

public sealed class SteamPolicy
{
    public static readonly HashSet<int> OnlineCategories = [8, 9, 20, 27, 36, 38, 45, 47, 49];
    public static readonly HashSet<int> MatureDescriptors = [1, 2, 3, 4, 5];
    public const int Multi = 1;
    public const int Single = 2;

    public bool Adult { get; set; }

    public bool Multiplayer { get; set; }

    public bool OthersLaunch { get; set; }

    public double PerGameGb { get; set; } = 60;

    public double LibraryGb { get; set; } = 300;

    public string InstallVia { get; set; } = "client";

    public string SteamcmdUser { get; set; } = "";

    public List<long> Allow { get; set; } = new();

    public List<long> Deny { get; set; } = new();

    public static SteamPolicy Parse(string? text)
    {
        var policy = new SteamPolicy();
        if (string.IsNullOrWhiteSpace(text)) return policy;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return policy;
        }
        if (node is not JsonObject o) return policy;
        policy.Adult = Flag(o, "adult");
        policy.Multiplayer = Flag(o, "multiplayer");
        policy.OthersLaunch = Flag(o, "others_launch");
        if (Number(o, "per_game_gb") is { } g and > 0) policy.PerGameGb = g;
        if (Number(o, "library_gb") is { } l and > 0) policy.LibraryGb = l;
        if (o["install_via"] is JsonValue v && v.TryGetValue<string>(out var via) && via is "client" or "steamcmd") policy.InstallVia = via;
        if (o["steamcmd_user"] is JsonValue u && u.TryGetValue<string>(out var name) && Regex.IsMatch(name, @"^[A-Za-z0-9_.-]{1,64}$")) policy.SteamcmdUser = name;
        policy.Allow = Ids(o["allow"]);
        policy.Deny = Ids(o["deny"]);
        return policy;
    }

    static bool Flag(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    static double? Number(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<double>(out var d) && !double.IsNaN(d) ? d : null;

    static List<long> Ids(JsonNode? n) => n is JsonArray a ? a.Select(x => x is JsonValue v && v.TryGetValue<long>(out var id) ? id : 0).Where(x => x > 0).Distinct().ToList() : new();

    public string ToJson() => new JsonObject
    {
        ["adult"] = Adult,
        ["multiplayer"] = Multiplayer,
        ["others_launch"] = OthersLaunch,
        ["per_game_gb"] = PerGameGb,
        ["library_gb"] = LibraryGb,
        ["install_via"] = InstallVia,
        ["steamcmd_user"] = SteamcmdUser,
        ["allow"] = new JsonArray(Allow.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
        ["deny"] = new JsonArray(Deny.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    public string Summary() => string.Format(CultureInfo.InvariantCulture,
        "adult games {0}, multiplayer and anti-cheat games {1}, others may launch installed games {2}, cap {3:0.#} GB per game and {4:0.#} GB total, installs via {5}, allowed ids {6}, denied ids {7}",
        Adult ? "on" : "off", Multiplayer ? "on" : "off", OthersLaunch ? "yes" : "no", PerGameGb, LibraryGb, InstallVia,
        Allow.Count == 0 ? "none" : string.Join(",", Allow), Deny.Count == 0 ? "none" : string.Join(",", Deny));

    public static bool IsOnline(StoreInfo info) =>
        info.Categories.Any(OnlineCategories.Contains) || (info.Categories.Contains(Multi) && !info.Categories.Contains(Single));

    public static bool IsMature(StoreInfo info) =>
        info.RequiredAge >= 17 || info.Descriptors.Any(MatureDescriptors.Contains) || Regex.IsMatch(info.Esrb, @"^(m|ao|mature|adults?)", RegexOptions.IgnoreCase);

    public (bool Ok, string Why) Decide(StoreInfo info)
    {
        if (Deny.Contains(info.AppId)) return (false, "ned put that one on the blocked list");
        if (info.Type is not ("game" or "demo")) return (false, Py.F("that's a %s, not a game", info.Type.Length > 0 ? info.Type : "something else"));
        if (!info.Windows && !info.Linux) return (false, "it only runs on mac");
        if (Allow.Contains(info.AppId)) return (true, "ned allowed this one");
        if (!info.IsFree) return (false, "it costs money and I never buy things");
        if (IsMature(info) && !Adult) return (false, "it's rated for adults and adult games are off");
        if (IsOnline(info) && !Multiplayer) return (false, "it's online multiplayer or has anti-cheat, and ned keeps those off so his account stays safe");
        return (true, "ok");
    }

    public (bool Ok, string Why) Fits(double? sizeGb, long freeBytes, long libraryUsedBytes)
    {
        const double gb = 1024.0 * 1024 * 1024;
        if (sizeGb is { } s)
        {
            if (s > PerGameGb) return (false, Py.F("it needs about %d GB and my per game limit is %d GB", (long)Math.Ceiling(s), (long)PerGameGb));
            if (libraryUsedBytes / gb + s > LibraryGb) return (false, Py.F("my library would pass the %d GB total limit", (long)LibraryGb));
            if (freeBytes / gb - s < 20) return (false, Py.F("only %d GB is free on my disk and I keep 20 GB spare", (long)(freeBytes / gb)));
        }
        else if (freeBytes / gb < 25) return (false, "the disk is nearly full");
        return (true, "ok");
    }

    static readonly Regex Storage = new(@"(\d+(?:[.,]\d+)?)\s*(GB|MB)\s*(?:available|free|of)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static double? SizeFromText(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = Storage.Match(Regex.Replace(html, "<[^>]+>", " "));
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        return m.Groups[2].Value.Equals("MB", StringComparison.OrdinalIgnoreCase) ? n / 1024 : n;
    }
}

public sealed class SteamStore : ISteamStore
{
    readonly HttpClient http;
    readonly Dictionary<long, (double At, StoreInfo? Info)> cache = new();
    readonly Func<double> clock;
    readonly SemaphoreSlim gate = new(1, 1);
    double last;

    public SteamStore(HttpClient? http = null, Func<double>? clock = null)
    {
        this.http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        this.clock = clock ?? (() => Environment.TickCount64 / 1000.0);
    }

    async Task<JsonNode?> Get(string url)
    {
        await gate.WaitAsync();
        try
        {
            var wait = 1.0 - (clock() - last);
            if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
            last = clock();
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) Cinder");
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode) throw new PyError("WebError", Py.F("the steam store said %d", (int)res.StatusCode));
            return JsonNode.Parse(await res.Content.ReadAsStringAsync());
        }
        catch (Exception err) when (err is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new PyError("WebError", "couldn't reach the steam store");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<List<StoreHit>> Search(string term)
    {
        var node = await Get("https://store.steampowered.com/api/storesearch/?cc=us&l=en&term=" + Uri.EscapeDataString(term));
        var hits = new List<StoreHit>();
        if (node?["items"] is not JsonArray items) return hits;
        foreach (var it in items.OfType<JsonObject>())
        {
            if ((string?)it["type"] is not "app") continue;
            var id = (long?)it["id"] ?? 0;
            if (id <= 0) continue;
            var price = it["price"] is JsonObject p && p["final"] is JsonValue f && f.TryGetValue<long>(out var cents) ? (cents / 100.0).ToString("0.00", CultureInfo.InvariantCulture) : "";
            var plat = it["platforms"] as JsonObject;
            hits.Add(new StoreHit(id, (string?)it["name"] ?? "", price.Length == 0, price.Length == 0 ? "free" : "$" + price, Bool(plat, "windows"), Bool(plat, "linux")));
        }
        return hits;
    }

    static bool Bool(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public async Task<StoreInfo?> Details(long appId)
    {
        if (cache.TryGetValue(appId, out var c) && clock() - c.At < 3600) return c.Info;
        var node = await Get(Py.F("https://store.steampowered.com/api/appdetails?cc=us&l=en&appids=%d", appId));
        StoreInfo? info = null;
        if (node?[appId.ToString(CultureInfo.InvariantCulture)] is JsonObject entry && Bool(entry, "success") && entry["data"] is JsonObject d)
        {
            var plat = d["platforms"] as JsonObject;
            var price = d["price_overview"] is JsonObject po ? (string?)po["final_formatted"] ?? "" : "";
            var esrb = ((d["ratings"] as JsonObject)?["esrb"] as JsonObject)?["rating"]?.ToString() ?? "";
            var age = int.TryParse(d["required_age"]?.ToString(), out var a) ? a : 0;
            info = new StoreInfo(appId, (string?)d["name"] ?? "", (string?)d["type"] ?? "", Bool(d, "is_free"), price, age, esrb,
                Ids((d["content_descriptors"] as JsonObject)?["ids"]), Ids(d["categories"], "id"), Bool(plat, "windows"), Bool(plat, "linux"),
                Regex.Replace((string?)d["short_description"] ?? "", "<[^>]+>", ""), SteamPolicy.SizeFromText(((d["pc_requirements"] as JsonObject)?["minimum"])?.ToString()));
        }
        cache[appId] = (clock(), info);
        return info;
    }

    static List<int> Ids(JsonNode? n, string? key = null)
    {
        var found = new List<int>();
        if (n is not JsonArray arr) return found;
        foreach (var x in arr)
        {
            var v = key == null ? x : (x as JsonObject)?[key];
            if (v != null && int.TryParse(v.ToString(), out var id)) found.Add(id);
        }
        return found;
    }
}
