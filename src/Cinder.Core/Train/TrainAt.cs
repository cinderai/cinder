using System.Globalization;

namespace Cinder.Core;

public sealed record AtState(long At, bool Daily, string Time);

public static class TrainAt
{
    public const string AtKey = "train_at";
    public const string TimeKey = "train_at_time";
    public const string DailyKey = "train_at_daily";
    public const double GiveUp = 6 * 3600;

    static readonly string[] Stamps = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss"];

    public static AtState? Read(Memory memory)
    {
        if (!long.TryParse(memory.GetState(AtKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var at)) return null;
        var time = memory.GetState(TimeKey) is { Length: > 0 } t ? t : "";
        return new AtState(at, memory.GetState(DailyKey) == "1", time);
    }

    public static void Write(Memory memory, AtState state)
    {
        memory.SetState(AtKey, state.At.ToString(CultureInfo.InvariantCulture));
        memory.SetState(TimeKey, state.Time);
        memory.SetState(DailyKey, state.Daily ? "1" : "0");
    }

    public static void Clear(Memory memory)
    {
        memory.DropState(AtKey);
        memory.DropState(TimeKey);
        memory.DropState(DailyKey);
    }

    public static long Next(UsageStore usage, string time, double after)
    {
        var clock = TimeSpan.ParseExact(time, "hh\\:mm", CultureInfo.InvariantCulture);
        var day = usage.Local(after).Date;
        while (true)
        {
            var stamp = (long)usage.Stamp(day + clock);
            if (stamp > after) return stamp;
            day = day.AddDays(1);
        }
    }

    public static (long At, string Time) Parse(UsageStore usage, string text, double now)
    {
        text = Py.Strip(text);
        if (TimeSpan.TryParseExact(text, ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var clock) && clock < TimeSpan.FromDays(1))
        {
            var time = clock.ToString("hh\\:mm", CultureInfo.InvariantCulture);
            return (Next(usage, time, now), time);
        }
        if (DateTime.TryParseExact(text, Stamps, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            var at = (long)usage.Stamp(local);
            if (at <= now) throw new ArgumentException("that time has already passed");
            return (at, local.ToString("HH:mm", CultureInfo.InvariantCulture));
        }
        throw new ArgumentException("at must be HH:MM or a local date and time like 2026-12-07T01:00");
    }

    public static bool Due(AtState state, double now) => now >= state.At;

    public static bool Expired(AtState state, double now, double giveUp = GiveUp) => now >= state.At + giveUp;

    public static void Roll(Memory memory, UsageStore usage, AtState state, double now)
    {
        if (!state.Daily || state.Time.Length == 0)
        {
            Clear(memory);
            return;
        }
        Write(memory, state with { At = Next(usage, state.Time, now) });
    }

    public static string Text(UsageStore usage, AtState state) => usage.Local(state.At).ToString("ddd MMM d HH:mm", CultureInfo.InvariantCulture) + " " + usage.Zone.Id + (state.Daily ? ", every day" : "");
}
