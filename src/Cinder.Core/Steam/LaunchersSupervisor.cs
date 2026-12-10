using System.Globalization;

namespace Cinder.Core;

public sealed record SoberStats(int Restarts, int Runs, double AverageLife, bool GaveUp);

public sealed partial class Launchers
{
    public const int RelaunchLimit = 6;
    public const double RelaunchWindow = 600;
    public const double Debounce = 3;
    public const double WindowGrace = 30;
    public const double WantedFor = 3600;
    public const int ReviveTries = 15;
    public const string Restarted = "the game restarted, you are back on the loading screen";

    const string LifeKey = "sober_lifetimes";
    const string CountKey = "sober_restarts";
    const string PlaceKey = "roblox_last_place";
    const int KeepRuns = 20;

    readonly List<double> relaunches = [];
    bool wanted;
    long wantedPlace;
    double wantedUntil;
    double runStart;
    double lostSince;
    bool windowSeen;
    bool gaveUp;
    string? restartNotice;
    int supervising;

    public static string Trouble { get; set; } = "";

    public bool Wanted => wanted;

    public bool GaveUp => gaveUp;

    void Want(long place)
    {
        wanted = true;
        wantedPlace = place;
        wantedUntil = steam.Now() + WantedFor;
        runStart = steam.Now();
        lostSince = 0;
        windowSeen = false;
        gaveUp = false;
        restartNotice = null;
        Trouble = "";
        relaunches.Clear();
        Memory.SetState(PlaceKey, place.ToString(CultureInfo.InvariantCulture));
    }

    void Unwant()
    {
        wanted = false;
        runStart = 0;
        lostSince = 0;
        windowSeen = false;
        restartNotice = null;
    }

    public void SessionStarted(double minutes)
    {
        restartNotice = null;
        if (wanted) wantedUntil = Math.Max(wantedUntil, steam.Now() + minutes * 60 + 60);
    }

    public void SessionEnded() => Unwant();

    public string? TakeRestartNotice()
    {
        var note = restartNotice;
        restartNotice = null;
        return note;
    }

    List<double> Lives()
    {
        var raw = Memory.GetState(LifeKey) ?? "";
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : -1).Where(v => v >= 0).ToList();
    }

    void Lived(double seconds)
    {
        var lives = Lives();
        lives.Add(Math.Round(seconds, 1));
        if (lives.Count > KeepRuns) lives.RemoveRange(0, lives.Count - KeepRuns);
        Memory.SetState(LifeKey, string.Join(",", lives.Select(v => v.ToString(CultureInfo.InvariantCulture))));
    }

    public SoberStats RobloxStats()
    {
        var lives = Lives();
        var count = int.TryParse(Memory.GetState(CountKey), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return new SoberStats(count, lives.Count, lives.Count == 0 ? 0 : lives.Average(), gaveUp);
    }

    string StatsText()
    {
        var s = RobloxStats();
        var text = "";
        if (s.Runs > 0 || s.Restarts > 0) text = Py.F(", sober restarts %d, average life %ds over %d runs", s.Restarts, (long)s.AverageLife, s.Runs);
        if (gaveUp) text += ", roblox keeps closing, I stopped reopening it";
        return text;
    }

    public async Task Supervise()
    {
        if (Interlocked.Exchange(ref supervising, 1) == 1) return;
        try
        {
            await SuperviseRun();
        }
        finally
        {
            Interlocked.Exchange(ref supervising, 0);
        }
    }

    async Task SuperviseRun()
    {
        if (!Enabled("roblox"))
        {
            Unwant();
            return;
        }
        var (up, playing, _) = await Probe("roblox");
        var now = steam.Now();
        double lived = 0;
        if (up && runStart == 0) runStart = now;
        if (!up && runStart > 0)
        {
            lived = now - runStart;
            Lived(lived);
            runStart = 0;
        }
        if (!wanted) return;
        if (now >= wantedUntil)
        {
            Unwant();
            return;
        }
        if (SteamGuard.ControlOn)
        {
            if (!up) Unwant();
            lostSince = 0;
            return;
        }
        if (platform.Files.Exists(steam.Paths.Maintenance) || (steam.AvailableMb ?? Steam.MemoryAvailableMb)() < Steam.MemFloorMb) return;
        var windowOnly = false;
        if (up)
        {
            if (playing)
            {
                windowSeen = true;
                lostSince = 0;
                return;
            }
            if (!windowSeen) return;
            if (lostSince == 0) lostSince = now;
            if (now - lostSince < WindowGrace) return;
            windowOnly = true;
            lived = now - runStart;
        }
        await sleep(Debounce);
        var (up2, playing2, _) = await Probe("roblox");
        if (windowOnly ? playing2 : up2) return;
        if (windowOnly)
        {
            Lived(lived);
            runStart = 0;
        }
        await Relaunch(lived);
    }

    async Task Relaunch(double lived)
    {
        var now = steam.Now();
        relaunches.RemoveAll(t => now - t > RelaunchWindow);
        if (relaunches.Count >= RelaunchLimit)
        {
            gaveUp = true;
            Unwant();
            Trouble = Py.F("roblox keeps closing by itself, I gave up reopening it after %d tries in 10 minutes", (long)RelaunchLimit);
            platform.Out.Print("roblox: " + Trouble);
            return;
        }
        relaunches.Add(now);
        var total = int.TryParse(Memory.GetState(CountKey), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        Memory.SetState(CountKey, (total + 1).ToString(CultureInfo.InvariantCulture));
        platform.Out.Print(Py.F("roblox: sober closed after %ds, reopening it (%d of %d)", (long)lived, (long)relaunches.Count, (long)RelaunchLimit));
        try
        {
            if (steam.Gpu != null) await steam.Gpu.Take();
            await Fresh(SoberUnit, Sober, SoberProc);
            await Host.Start(SoberUnit, wantedPlace == 0 ? Flatpak(Sober) : Flatpak(Sober, Py.F("roblox://placeId=%d", wantedPlace)), Gpu);
            runStart = steam.Now();
            lostSince = 0;
            windowSeen = false;
            restartNotice = Restarted;
        }
        catch (ValueError err)
        {
            Unwant();
            platform.Out.Print("roblox: not reopening it: " + err.PyStr);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            platform.Out.Print("roblox: could not reopen it: " + (err is PyError p ? p.PyStr : err.Message));
        }
    }

    public async Task<bool> Revive()
    {
        for (var i = 0; i < ReviveTries; i++)
        {
            if (!wanted) return false;
            await Supervise();
            if ((await Probe("roblox")).Playing) return true;
            await sleep(3);
        }
        return false;
    }
}
