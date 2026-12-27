using System.Globalization;

namespace Cinder.Core;

public enum Use { Msgs, VoiceMin, Dms, Web }

public sealed record HourRow(string Day, int Hour, long Msgs, long VoiceMin, long Dms, long Web)
{
    public double Weight => Msgs + 1.5 * Dms + 0.3 * VoiceMin + 0.5 * Web;
}

public sealed class UsageStore
{
    public const string Schema = """

CREATE TABLE IF NOT EXISTS activity_hours (
    day TEXT NOT NULL,
    hour INTEGER NOT NULL,
    msgs INTEGER NOT NULL DEFAULT 0,
    voice_min INTEGER NOT NULL DEFAULT 0,
    dms INTEGER NOT NULL DEFAULT 0,
    web INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (day, hour)
);

""";

    public const int Keep = 84;
    const string BackfillKey = "activity_backfill";

    readonly Memory memory;

    public UsageStore(Memory memory, TimeZoneInfo? zone = null)
    {
        this.memory = memory;
        Zone = zone ?? DefaultZone();
        memory.Sql.Script(Schema);
        Backfill();
        Prune();
    }

    public TimeZoneInfo Zone { get; }

    public static TimeZoneInfo DefaultZone()
    {
        var name = Environment.GetEnvironmentVariable("ACTIVITY_TZ") is { Length: > 0 } n ? n : Identity.Now.Zone?.Id ?? "America/Chicago";
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("chicago", TimeSpan.FromHours(-6), "chicago", "chicago");
        }
    }

    public DateTime Local(double ts) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)), Zone).DateTime;

    public double Stamp(DateTime local)
    {
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);
        return (utc - DateTime.UnixEpoch).TotalSeconds;
    }

    public static string DayText(DateTime at) => at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Add(Use kind, int n = 1, double? at = null)
    {
        if (n <= 0) return;
        var local = Local(at ?? memory.Clock.Time());
        Bump(DayText(local), local.Hour, kind, n);
    }

    void Bump(string day, int hour, Use kind, int n)
    {
        var column = kind switch { Use.Msgs => "msgs", Use.VoiceMin => "voice_min", Use.Dms => "dms", _ => "web" };
        try
        {
            memory.Sql.Exec("INSERT INTO activity_hours(day, hour, " + column + ") VALUES (?,?,?) ON CONFLICT(day, hour) DO UPDATE SET " + column + "=" + column + "+excluded." + column, day, (long)hour, (long)n);
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
        }
    }

    void Backfill()
    {
        if (memory.GetState(BackfillKey) != null) return;
        var cutoff = memory.Clock.Time();
        var found = new Dictionary<(string, int, bool), int>();
        foreach (var r in memory.Sql.Rows("SELECT ts, channel_id IN (" + Db.DmChannels + ") AS dm FROM messages WHERE is_bot=0 AND ts>? AND ts<=?", cutoff - Keep * 86400.0, cutoff))
        {
            var at = Local(Py.Float(r.Get("ts")));
            var key = (DayText(at), at.Hour, Py.Truthy(r.Get("dm")));
            found[key] = found.GetValueOrDefault(key) + 1;
        }
        foreach (var ((day, hour, dm), n) in found) Bump(day, hour, dm ? Use.Dms : Use.Msgs, n);
        memory.SetState(BackfillKey, cutoff);
    }

    void Prune()
    {
        var oldest = DayText(Local(memory.Clock.Time()).AddDays(-Keep));
        memory.Sql.Exec("DELETE FROM activity_hours WHERE day<?", oldest);
    }

    public List<HourRow> Rows(int days, double? at = null)
    {
        var oldest = DayText(Local(at ?? memory.Clock.Time()).AddDays(1 - days));
        return memory.Sql.Rows("SELECT * FROM activity_hours WHERE day>=? ORDER BY day, hour", oldest)
            .Select(r => new HourRow(r.Str("day"), (int)r.Long("hour"), r.Long("msgs"), r.Long("voice_min"), r.Long("dms"), r.Long("web"))).ToList();
    }
}

public sealed record TrainWindow(int Start, int Hours, bool[] Days)
{
    static readonly string[] Names = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public string Label()
    {
        var end = (Start + Hours) % 24;
        var hours = Py.F("%02d:00-%02d:00", Start, end);
        if (Days.All(d => d)) return "every day " + hours;
        var parts = new List<string>();
        var i = 0;
        while (i < 7)
        {
            if (!Days[i])
            {
                i++;
                continue;
            }
            var j = i;
            while (j + 1 < 7 && Days[j + 1]) j++;
            parts.Add(j == i ? Names[i] : j == i + 1 ? Names[i] + ", " + Names[j] : Names[i] + "-" + Names[j]);
            i = j + 1;
        }
        return string.Join(", ", parts) + " " + hours;
    }
}

public sealed record Rhythm(double[] Scores, double Weeks)
{
    public const double Decay = 0.85;
    public const double StartShare = 0.5;
    public const double Learning = 2;

    public static int DayIndex(DateTime at) => ((int)at.DayOfWeek + 6) % 7;

    public static Rhythm Learn(IReadOnlyList<HourRow> rows, DateTime now)
    {
        var scores = new double[168];
        var today = DateOnly.FromDateTime(now);
        var past = rows.Where(r => DateOnly.ParseExact(r.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture) < today).ToList();
        if (past.Count == 0) return new Rhythm(scores, 0);
        var by = past.ToDictionary(r => (r.Day, r.Hour), r => r.Weight);
        var first = past.Min(r => DateOnly.ParseExact(r.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        var sum = new double[168];
        var weight = new double[7];
        for (var d = first; d < today; d = d.AddDays(1))
        {
            var dow = DayIndex(d.ToDateTime(TimeOnly.MinValue));
            var w = Math.Pow(Decay, (today.DayNumber - d.DayNumber) / 7);
            weight[dow] += w;
            var text = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (var h = 0; h < 24; h++) sum[dow * 24 + h] += w * by.GetValueOrDefault((text, h));
        }
        var mean = new double[24];
        var known = Enumerable.Range(0, 7).Where(d => weight[d] > 0).ToList();
        for (var h = 0; h < 24; h++) mean[h] = known.Average(d => sum[d * 24 + h] / weight[d]);
        for (var d = 0; d < 7; d++)
            for (var h = 0; h < 24; h++) scores[d * 24 + h] = weight[d] > 0 ? sum[d * 24 + h] / weight[d] : mean[h];
        return new Rhythm(scores, Math.Round((today.DayNumber - first.DayNumber) / 7.0, 1));
    }

    public bool Learned => Weeks >= Learning;

    public double[] Profile()
    {
        var p = new double[24];
        for (var h = 0; h < 24; h++) p[h] = Enumerable.Range(0, 7).Average(d => Scores[d * 24 + h]);
        return p;
    }

    double Cost(int day, int start, int hours)
    {
        var total = 0.0;
        for (var k = 0; k < hours; k++) total += Scores[(day * 24 + start + k) % 168];
        return total;
    }

    public TrainWindow? Pick(int hours, bool quiet)
    {
        if (Weeks <= 0) return null;
        hours = Math.Clamp(hours, 1, 12);
        var profile = Profile();
        int best = 0;
        double bestCost = quiet ? double.MaxValue : double.MinValue;
        for (var s = 0; s < 24; s++)
        {
            var c = 0.0;
            for (var k = 0; k < hours; k++) c += profile[(s + k) % 24];
            if (quiet ? c < bestCost - 1e-9 : c > bestCost + 1e-9)
            {
                best = s;
                bestCost = c;
            }
        }
        var costs = Enumerable.Range(0, 7).Select(d => Cost(d, best, hours)).ToArray();
        var level = Scores.Average() * hours;
        var edge = quiet ? costs.Min() : costs.Max();
        var days = costs.Select(c => quiet ? c <= level * 0.6 || c <= edge + 1e-9 : c >= level * 1.4 || c >= edge - 1e-9).ToArray();
        return new TrainWindow(best, hours, days);
    }

    public static double? Elapsed(TrainWindow w, DateTime now)
    {
        var at = DayIndex(now) * 24 + now.Hour + now.Minute / 60.0 + now.Second / 3600.0;
        double? found = null;
        for (var d = 0; d < 7; d++)
        {
            if (!w.Days[d]) continue;
            var gap = ((at - (d * 24 + w.Start)) % 168 + 168) % 168;
            if (gap < w.Hours && (found == null || gap < found)) found = gap;
        }
        return found;
    }

    public static bool StartOpen(TrainWindow w, DateTime now) => Elapsed(w, now) is { } e && e <= w.Hours * StartShare;

    public static DateTime? Next(TrainWindow w, DateTime now, DateTime notBefore)
    {
        var from = now > notBefore ? now : notBefore;
        for (var offset = -1; offset < 15; offset++)
        {
            var date = now.Date.AddDays(offset);
            if (!w.Days[DayIndex(date)]) continue;
            var start = date.AddHours(w.Start);
            var shut = start.AddHours(w.Hours * StartShare);
            var t = from > start ? from : start;
            if (t <= shut) return t;
        }
        return null;
    }

    public static DateTime? NextInside(TrainWindow w, DateTime now, DateTime notBefore)
    {
        var from = now > notBefore ? now : notBefore;
        for (var offset = -1; offset < 15; offset++)
        {
            var date = now.Date.AddDays(offset);
            if (!w.Days[DayIndex(date)]) continue;
            var start = date.AddHours(w.Start);
            var t = from > start ? from : start;
            if (t < start.AddHours(w.Hours)) return t;
        }
        return null;
    }

    public double Median() => Profile().Order().Skip(11).Take(2).Average();

    public static double[] Daily(IReadOnlyList<HourRow> rows, DateTime now, int days)
    {
        var output = new double[days];
        var today = DateOnly.FromDateTime(now);
        foreach (var r in rows)
        {
            var age = today.DayNumber - DateOnly.ParseExact(r.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber;
            if (age >= 0 && age < days) output[days - 1 - age] += r.Msgs + r.Dms;
        }
        return output;
    }
}
