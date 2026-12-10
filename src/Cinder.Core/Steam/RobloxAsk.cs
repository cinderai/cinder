using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record RobloxWish(string Game);

public static class RobloxAsk
{
    static readonly Regex wordRe = new(@"[a-z0-9']+", RegexOptions.Compiled);
    static readonly HashSet<string> filler = new(StringComparer.Ordinal) { "hey", "yo", "ok", "okay", "oi", "can", "could", "will", "would", "you", "u", "pls", "plz", "please", "cinder", "lets", "let's", "let", "us", "we", "wanna", "want", "to", "do", "just", "and", "then", "i", "id", "i'd", "like", "if", "maybe", "so" };
    static readonly string[] verbs = ["hop", "hope", "jump", "get", "play", "open", "launch", "start", "boot", "load", "run", "join", "fire", "switch", "go", "turn", "bring", "pull", "put"];
    static readonly string[] fuzzyVerbs = ["jump", "play", "open", "launch", "start", "boot", "load"];
    static readonly HashSet<string> particles = new(StringComparer.Ordinal) { "on", "onto", "in", "into", "up", "to", "over", "the", "a", "some", "game", "and", "then", "me", "us", "now", "ahead" };
    static readonly HashSet<string> preps = new(StringComparer.Ordinal) { "on", "in", "onto", "into", "via", "using", "inside" };
    static readonly HashSet<string> negations = new(StringComparer.Ordinal) { "dont", "don't", "not", "never", "stop", "quit", "close", "exit", "kill", "no", "wont", "won't", "cant", "can't", "shouldnt", "shouldn't", "didnt", "didn't", "isnt", "isn't" };
    static readonly HashSet<string> tailWords = new(StringComparer.Ordinal) { "pls", "plz", "please", "now", "rn", "cinder", "again", "together", "thanks", "ty", "quick", "real", "ok" };
    static readonly HashSet<string> sounds = new(StringComparer.Ordinal) { "roblocks", "roblux", "robloks", "roblocs", "rublox", "rablox", "roadblocks", "roblix", "robox", "roblock", "roblocx", "robluxe", "roblocks", "robloxx", "robolox" };
    static readonly HashSet<string> lead = new(StringComparer.Ordinal) { "play", "playing", "go", "open", "jump", "hop", "pls", "plz", "please" };
    public const int MaxWords = 24;
    public const int MaxGameWords = 8;

    public static bool IsRoblox(string word)
    {
        if (word == "roblox" || sounds.Contains(word)) return true;
        return word.Length >= 5 && word[0] is 'r' or 'a' && Difflib.Ratio(word, "roblox") >= 0.78;
    }

    static bool IsVerb(string word)
    {
        if (verbs.Contains(word)) return true;
        return word.Length >= 4 && Difflib.GetCloseMatches(word, fuzzyVerbs, 1, 0.85).Count > 0;
    }

    static readonly HashSet<string> stops = new(StringComparer.Ordinal) { "dont", "don't", "never", "stop", "quit" };
    static readonly HashSet<string> playWords = new(StringComparer.Ordinal) { "hop", "hope", "play", "playing", "open", "launch", "join", "jump", "load", "start", "get", "go", "click" };

    public static bool Mentions(string? text)
    {
        var words = wordRe.Matches(Py.Lower(text ?? "").Replace('’', '\'')).Select(m => m.Value).ToList();
        if (words.Count == 0 || words.Any(stops.Contains)) return false;
        return words.Any(IsRoblox) && words.Any(playWords.Contains);
    }

    public static bool PlayAsk(string? text)
    {
        var words = wordRe.Matches(Py.Lower(text ?? "").Replace('’', '\'')).Select(m => m.Value).ToList();
        if (words.Count == 0 || words.Count > MaxWords || words.Any(negations.Contains) || words.Any(stops.Contains)) return false;
        return words.Any(IsVerb);
    }

    public static List<string> Tokens(string? text) => wordRe.Matches(Py.Lower(text ?? "").Replace('’', '\'')).Select(m => m.Value).ToList();

    public static RobloxWish? Parse(string? text)
    {
        var raw = wordRe.Matches(Py.Lower(text ?? "").Replace('’', '\'')).Select(m => m.Value).ToList();
        if (raw.Count == 0 || raw.Count > MaxWords) return null;
        var words = new List<string>();
        for (var i = 0; i < raw.Count; i++)
        {
            if (i + 1 < raw.Count && !IsRoblox(raw[i]) && IsRoblox(raw[i] + raw[i + 1]) && raw[i].Length >= 2)
            {
                words.Add("roblox");
                i++;
            }
            else words.Add(IsRoblox(raw[i]) ? "roblox" : raw[i]);
        }
        var r = words.IndexOf("roblox");
        if (r < 0 || words.Any(negations.Contains)) return null;
        var at = 0;
        while (at < r && filler.Contains(words[at])) at++;
        if (at >= r || !IsVerb(words[at])) return null;
        var j = at + 1;
        while (j < r && (particles.Contains(words[j]) || IsVerb(words[j]))) j++;
        List<string> game;
        if (j == r) game = words.Skip(r + 1).ToList();
        else if (preps.Contains(words[r - 1]) && r - 1 > j) game = words.Skip(j).Take(r - 1 - j).ToList();
        else if (preps.Contains(words[r - 1]) && r - 1 == j) game = words.Skip(r + 1).ToList();
        else return null;
        return new RobloxWish(Tidy(game));
    }

    static string Tidy(List<string> game)
    {
        while (game.Count > 1 && (particles.Contains(game[0]) || lead.Contains(game[0]))) game.RemoveAt(0);
        if (game.Count == 1 && (particles.Contains(game[0]) || lead.Contains(game[0]))) game.Clear();
        var changed = true;
        while (changed && game.Count > 0)
        {
            changed = false;
            if (game.Count >= 2 && game[^2] is "with" or "for" && game[^1] is "me" or "us")
            {
                game.RemoveRange(game.Count - 2, 2);
                changed = true;
            }
            else if (tailWords.Contains(game[^1]))
            {
                game.RemoveAt(game.Count - 1);
                changed = true;
            }
        }
        if (game.Count > MaxGameWords) game = game.Take(MaxGameWords).ToList();
        var name = string.Join(' ', game);
        return name.Length > 60 ? name[..60].Trim() : name;
    }
}

public sealed record RobloxGame(long PlaceId, long UniverseId, string Name);

public sealed class RobloxSearch
{
    public const string Url = "https://apis.roblox.com/search-api/omni-search";
    readonly HttpClient http;

    public RobloxSearch(HttpMessageHandler? handler = null)
    {
        http = handler == null ? new HttpClient() : new HttpClient(handler, false);
        http.Timeout = TimeSpan.FromSeconds(10);
    }

    public async Task<RobloxGame?> Find(string query, CancellationToken ct = default)
    {
        query = Py.Strip(query);
        if (query.Length == 0) return null;
        string body;
        try
        {
            var url = Url + "?searchQuery=" + Uri.EscapeDataString(query) + "&pageToken=&pageType=all&sessionId=" + Guid.NewGuid().ToString("D");
            using var res = await http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) throw new ValueError("roblox search isn't answering right now");
            body = await res.Content.ReadAsStringAsync(ct);
        }
        catch (Exception err) when (err is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ValueError("couldn't reach roblox search right now");
        }
        return Pick(body);
    }

    public static RobloxGame? Pick(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        if (root?["searchResults"] is not JsonArray groups) return null;
        foreach (var group in groups.OfType<JsonObject>())
        {
            if (group["contents"] is not JsonArray items) continue;
            foreach (var it in items.OfType<JsonObject>())
            {
                if (Str(it["contentType"]) is { Length: > 0 } kind && kind != "Game") continue;
                if (it["isSponsored"] is JsonValue sp && sp.TryGetValue<bool>(out var ad) && ad) continue;
                if (Str(it["contentMaturity"]) == "restricted") continue;
                var place = Long(it["rootPlaceId"]);
                if (place <= 0) continue;
                var name = LauncherPolicy.Clean(Str(it["name"]), "");
                if (name.Length == 0 || WebTools.Nsfw.Search(name) != null || SafetyTerms.Minor(name) != null) continue;
                return new RobloxGame(place, Long(it["universeId"]), name);
            }
        }
        return null;
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static long Long(JsonNode? n)
    {
        if (n is not JsonValue v) return 0;
        if (v.TryGetValue<long>(out var l)) return l;
        return v.TryGetValue<string>(out var s) && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0;
    }
}

public sealed class RobloxRequest
{
    public string Id { get; init; } = "";
    public long PlaceId { get; init; }
    public string Name { get; init; } = "";
    public string Asker { get; init; } = "";
    public long AskerId { get; init; }
    public long ChannelId { get; init; }
    public bool ViaVoice { get; init; }
    public double Made { get; init; }
    public double Expires { get; init; }
    public string State { get; set; } = "pending";
    public bool Always { get; set; }
}

public sealed class RobloxApprovals(Func<double> now, Func<string> newId)
{
    public const double Ttl = 600;
    public const int MaxPending = 3;
    public const int Keep = 20;
    readonly List<RobloxRequest> all = new();
    readonly object gate = new();

    public RobloxRequest Ask(long place, string name, string asker, long askerId, long channel, bool voice)
    {
        lock (gate)
        {
            Expire();
            if (all.FirstOrDefault(r => r.State == "pending" && r.PlaceId == place) is { } same) return same;
            if (all.Count(r => r.State == "pending") >= MaxPending) throw new ValueError("ned already has a few game requests waiting, wait for those");
            var t = now();
            var made = new RobloxRequest { Id = newId(), PlaceId = place, Name = name, Asker = asker, AskerId = askerId, ChannelId = channel, ViaVoice = voice, Made = t, Expires = t + Ttl };
            all.Add(made);
            while (all.Count > Keep) all.RemoveAt(0);
            return made;
        }
    }

    public List<RobloxRequest> Expire()
    {
        lock (gate)
        {
            var t = now();
            var gone = all.Where(r => r.State == "pending" && r.Expires <= t).ToList();
            foreach (var r in gone) r.State = "expired";
            return gone;
        }
    }

    public List<RobloxRequest> Pending()
    {
        lock (gate)
        {
            Expire();
            return all.Where(r => r.State == "pending").ToList();
        }
    }

    public RobloxRequest? Get(string id)
    {
        lock (gate) return all.FirstOrDefault(r => r.Id == id);
    }

    public RobloxRequest Decide(string id, string decision)
    {
        lock (gate)
        {
            Expire();
            var r = all.FirstOrDefault(x => x.Id == id) ?? throw new ValueError("that request is gone");
            if (r.State != "pending") throw new ValueError(r.State == "expired" ? "that request ran out of time" : "that request was already answered");
            switch (decision)
            {
                case "approve":
                    r.State = "approved";
                    break;
                case "always":
                    r.State = "approved";
                    r.Always = true;
                    break;
                case "deny":
                    r.State = "denied";
                    break;
                default:
                    throw new ValueError("say approve, always or deny");
            }
            return r;
        }
    }

    public static Row View(RobloxRequest r, double now) => new()
    {
        ["id"] = r.Id,
        ["name"] = r.Name,
        ["place"] = r.PlaceId,
        ["asker"] = r.Asker,
        ["left"] = (long)Math.Max(0, Math.Floor(r.Expires - now)),
    };
}
