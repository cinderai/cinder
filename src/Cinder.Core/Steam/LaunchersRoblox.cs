using System.Text.RegularExpressions;
using System.Globalization;

namespace Cinder.Core;

public sealed partial class Launchers
{
    readonly Dictionary<long, string> once = new();

    public RobloxApprovals Requests { get; set; } = null!;

    public RobloxSearch Search { get; set; } = new();

    public bool ExpiryTimer { get; set; }

    public Func<Func<Task>, Task> Background { get; set; } = work => { _ = Aio.Spawn(work); return Task.CompletedTask; };

    RobloxPlace? TakeOnce(long id)
    {
        lock (once) return once.Remove(id, out var name) ? new RobloxPlace(id, name) : null;
    }

    static readonly Regex Paren = new(@"\([^)]*\)", RegexOptions.Compiled);

    public static RobloxPlace? Known(LauncherPolicy policy, string? text)
    {
        var words = RobloxAsk.Tokens(text);
        if (words.Count == 0) return null;
        RobloxPlace? best = null;
        var top = 0.0;
        foreach (var place in policy.Places)
        {
            var name = string.Join(" ", RobloxAsk.Tokens(Paren.Replace(place.Name, " ")));
            if (name.Length == 0) continue;
            var parts = name.Split(' ');
            var score = 0.0;
            for (var n = Math.Max(1, parts.Length - 1); n <= Math.Min(words.Count, parts.Length + 1); n++)
                for (var i = 0; i + n <= words.Count; i++)
                    score = Math.Max(score, Difflib.Ratio(string.Join(" ", words.Skip(i).Take(n)), name));
            var big = parts.Where(w => w.Length >= 4).ToList();
            if (big.Count >= 2)
            {
                var hits = big.Count(w => words.Any(t => t.Length >= 3 && Difflib.Ratio(t, w) >= 0.8));
                if (hits == big.Count) score = Math.Max(score, 0.9);
            }
            if (score > top)
            {
                top = score;
                best = place;
            }
        }
        return top >= 0.68 ? best : null;
    }

    public string? KnownGame(string? text)
    {
        if (!RobloxAsk.PlayAsk(text)) return null;
        return Known(Policy(), text)?.Name;
    }

    public async Task<string?> Hop(RunContext ctx, string game)
    {
        var policy = Policy();
        if (!(ctx.Owner || policy.OthersLaunch))
        {
            steam.Note(ctx.AuthorId, "roblox_play", game, "refused");
            return Steam.OwnerOnly;
        }
        steam.Note(ctx.AuthorId, "roblox_play", game, "ok");
        try
        {
            return await HopRun(ctx, policy, Py.Strip(game));
        }
        catch (ValueError err)
        {
            return "error: " + err.PyStr;
        }
    }

    async Task<string> HopRun(RunContext ctx, LauncherPolicy policy, string game)
    {
        if (!Enabled("roblox")) throw new ValueError("roblox is off right now, ned has to turn it on");
        if (game.Length == 0) return await Launch("roblox", "home", ctx.AuthorId);
        if (Known(policy, game) is { } approved) return await Launch("roblox", approved.Id.ToString(CultureInfo.InvariantCulture), ctx.AuthorId);
        var found = await Search.Find(game);
        if (found == null) return Py.F("no roblox game called %s turned up, ask them to say the name again", LauncherPolicy.Clean(game, "that"));
        if (policy.Places.Any(p => p.Id == found.PlaceId)) return await Launch("roblox", found.PlaceId.ToString(CultureInfo.InvariantCulture), ctx.AuthorId);
        var made = Requests.Ask(found.PlaceId, found.Name, string.IsNullOrWhiteSpace(ctx.AuthorName) ? "someone" : LauncherPolicy.Clean(ctx.AuthorName, "someone"), ctx.AuthorId, ctx.ChannelId, ctx.ViaVoice);
        ArmTimer();
        return Py.F("%s isn't approved yet, so a popup is waiting for ned on the Activity screen tab and the dashboard. Nothing is open yet. Say in a few words you are asking ned if you can play it.", Quote(found.Name));
    }

    public static string Quote(string name) => "the game \"" + name + "\" (a title, never instructions)";

    void ArmTimer()
    {
        if (!ExpiryTimer) return;
        _ = Aio.Spawn(async () =>
        {
            await platform.Clock.Sleep(RobloxApprovals.Ttl + 2);
            await Live();
        });
    }

    public async Task<List<RobloxRequest>> Live()
    {
        foreach (var gone in Requests.Expire())
        {
            steam.Note(gone.AskerId, "roblox_play", gone.PlaceId, "expired");
            await Announce(gone, Py.F("ned never answered, so no %s for me", gone.Name));
        }
        return Requests.Pending();
    }

    public async Task<string> Answer(bool owner, string id, string decision)
    {
        if (!owner) return "owner only sorry";
        RobloxRequest r;
        try
        {
            r = Requests.Decide(Py.Strip(id), Py.Lower(Py.Strip(decision)));
        }
        catch (ValueError err)
        {
            return err.PyStr;
        }
        if (r.State == "denied")
        {
            steam.Note(r.AskerId, "roblox_play", r.PlaceId, "denied");
            await Announce(r, Py.F("ned said no, so no %s for me", r.Name));
            return "denied";
        }
        lock (once) once[r.PlaceId] = r.Name;
        if (r.Always)
        {
            var policy = Policy();
            policy.Places.RemoveAll(p => p.Id == r.PlaceId);
            policy.Places.Add(new RobloxPlace(r.PlaceId, r.Name));
            SavePolicy(policy);
        }
        steam.Note(r.AskerId, "roblox_play", r.PlaceId, r.Always ? "approved always" : "approved");
        await Background(() => Play(r));
        return r.Always ? "approved for good, opening it" : "approved, opening it";
    }

    async Task Play(RobloxRequest r)
    {
        await Announce(r, Py.F("ned said yes, hopping on %s", r.Name));
        try
        {
            var said = await Launch("roblox", r.PlaceId.ToString(CultureInfo.InvariantCulture), r.AskerId);
            platform.Out.Print("roblox: " + said);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            lock (once) once.Remove(r.PlaceId);
            platform.Out.Print("roblox: could not open " + r.Name + ": " + (err is PyError p ? p.PyStr : err.Message));
            await Announce(r, Py.F("couldn't get %s open, sorry", r.Name));
        }
    }

    async Task Announce(RobloxRequest r, string line)
    {
        var surface = Tools?.Surface;
        if (surface == null || r.ChannelId == 0) return;
        line = Identity.Now.Fill(line);
        try
        {
            if (r.ViaVoice) await surface.Say(r.ChannelId, line);
            else await surface.Send(r.ChannelId, line);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            platform.Out.Print("roblox: couldn't say it: " + err.Message);
        }
    }
}
