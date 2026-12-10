using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

public class UsageTests
{
    static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    static double Ts(int y, int mo, int d, int h, int mi = 0) => new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    static (Memory Memory, VirtualClock Clock) Fresh(double? start = null)
    {
        var clock = new VirtualClock(start ?? Ts(2026, 1, 20, 12));
        return (new Memory(":memory:", clock), clock);
    }

    [Fact]
    public void Counts_land_in_local_hour_buckets()
    {
        var (memory, _) = Fresh();
        var usage = new UsageStore(memory, Chicago);
        usage.Add(Use.Msgs, at: Ts(2026, 1, 5, 12, 30));
        usage.Add(Use.Msgs, 2, at: Ts(2026, 1, 5, 12, 59));
        usage.Add(Use.Dms, at: Ts(2026, 1, 5, 12, 10));
        usage.Add(Use.VoiceMin, 5, at: Ts(2026, 1, 5, 13, 0));
        usage.Add(Use.Web, at: Ts(2026, 1, 6, 3, 59));
        var rows = usage.Rows(30);
        var six = rows.Single(r => r.Day == "2026-01-05" && r.Hour == 6);
        Assert.Equal((3L, 1L, 0L), (six.Msgs, six.Dms, six.VoiceMin));
        Assert.Equal(5, rows.Single(r => r.Day == "2026-01-05" && r.Hour == 7).VoiceMin);
        var late = rows.Single(r => r.Day == "2026-01-05" && r.Hour == 21);
        Assert.Equal(1L, late.Web);
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public void Spring_forward_skips_the_missing_hour()
    {
        var (memory, _) = Fresh(Ts(2026, 3, 20, 12));
        var usage = new UsageStore(memory, Chicago);
        usage.Add(Use.Msgs, at: Ts(2026, 3, 8, 7, 59));
        usage.Add(Use.Msgs, at: Ts(2026, 3, 8, 8, 30));
        var rows = usage.Rows(30);
        Assert.Equal([1, 3], rows.Select(r => r.Hour));
    }

    [Fact]
    public void Zero_and_negative_counts_do_nothing()
    {
        var (memory, _) = Fresh();
        var usage = new UsageStore(memory, Chicago);
        usage.Add(Use.Msgs, 0);
        usage.Add(Use.Msgs, -3);
        Assert.Empty(usage.Rows(30));
    }

    [Fact]
    public void Backfill_counts_old_messages_once()
    {
        var (memory, clock) = Fresh();
        memory.MarkDmChannel(7);
        memory.LogMessage(1, 10, "mia", "hello there", ts: Ts(2026, 1, 12, 15, 5));
        memory.LogMessage(1, 10, "mia", "hello again", ts: Ts(2026, 1, 12, 15, 45));
        memory.LogMessage(1, 99, "Cinder", "hi back", ts: Ts(2026, 1, 12, 15, 46), isBot: true);
        memory.LogMessage(7, 10, "mia", "psst", ts: Ts(2026, 1, 13, 2, 0));
        memory.LogMessage(1, 10, "mia", "ancient", ts: Ts(2025, 6, 1, 2, 0));
        var first = new UsageStore(memory, Chicago);
        var again = new UsageStore(memory, Chicago);
        var rows = again.Rows(60);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Single(r => r.Hour == 9).Msgs);
        var dm = rows.Single(r => r.Day == "2026-01-12" && r.Hour == 20);
        Assert.Equal((0L, 1L), (dm.Msgs, dm.Dms));
        Assert.NotNull(memory.GetState("activity_backfill"));
        Assert.Equal(first.Rows(60).Sum(r => r.Msgs + r.Dms), rows.Sum(r => r.Msgs + r.Dms));
        Assert.True(clock.Time() > 0);
    }

    [Fact]
    public void Old_days_are_pruned()
    {
        var (memory, _) = Fresh();
        var usage = new UsageStore(memory, Chicago);
        usage.Add(Use.Msgs, at: Ts(2025, 10, 1, 12));
        usage.Add(Use.Msgs, at: Ts(2026, 1, 19, 12));
        Assert.Single(new UsageStore(memory, Chicago).Rows(400));
    }

    [Fact]
    public void Python_bot_can_share_the_table()
    {
        var (memory, _) = Fresh();
        var usage = new UsageStore(memory, Chicago);
        usage.Add(Use.Msgs);
        var cols = memory.Sql.Rows("PRAGMA table_info(activity_hours)").Select(r => r.Str("name"));
        Assert.Equal(["day", "hour", "msgs", "voice_min", "dms", "web"], cols);
    }
}

public class RhythmTests
{
    static HourRow Row(string day, int hour, long msgs) => new(day, hour, msgs, 0, 0, 0);

    static List<HourRow> Weeks(int weeks, Func<DayOfWeek, int, int> busy, DateTime today)
    {
        var rows = new List<HourRow>();
        for (var back = 1; back <= weeks * 7; back++)
        {
            var date = today.AddDays(-back);
            for (var h = 0; h < 24; h++)
                if (busy(date.DayOfWeek, h) is var n and > 0) rows.Add(Row(UsageStore.DayText(date), h, n));
        }
        return rows;
    }

    static readonly DateTime Today = new(2026, 1, 20, 14, 0, 0);

    [Fact]
    public void No_data_means_no_window()
    {
        var r = Rhythm.Learn([], Today);
        Assert.Equal(0, r.Weeks);
        Assert.Null(r.Pick(3, true));
    }

    [Fact]
    public void Today_is_left_out_of_the_score()
    {
        var r = Rhythm.Learn([Row("2026-01-20", 10, 500)], Today);
        Assert.Equal(0, r.Weeks);
        Assert.All(r.Scores, s => Assert.Equal(0, s));
    }

    [Fact]
    public void Quiet_window_dodges_the_busy_hours()
    {
        var rows = Weeks(3, (_, h) => h is >= 12 and <= 22 ? 10 : 1, Today);
        var r = Rhythm.Learn(rows, Today);
        var w = r.Pick(3, true)!;
        Assert.Equal(3, w.Hours);
        Assert.All(Enumerable.Range(0, 3).Select(k => (w.Start + k) % 24), h => Assert.DoesNotContain(h, Enumerable.Range(12, 11)));
        Assert.All(w.Days, d => Assert.True(d));
        var busy = r.Pick(3, false)!;
        Assert.All(Enumerable.Range(0, 3).Select(k => (busy.Start + k) % 24), h => Assert.InRange(h, 12, 22));
    }

    [Fact]
    public void Quiet_window_can_wrap_past_midnight()
    {
        var rows = Weeks(3, (_, h) => h is 22 or 23 or 0 ? 0 : 5, Today);
        var r = Rhythm.Learn(rows, Today);
        var w = r.Pick(3, true)!;
        Assert.Equal(22, w.Start);
        Assert.Equal("every day 22:00-01:00", w.Label());
    }

    [Fact]
    public void Window_runs_on_the_quiet_weekdays_only()
    {
        var rows = Weeks(4, (d, h) => d is DayOfWeek.Tuesday or DayOfWeek.Wednesday or DayOfWeek.Thursday ? (h is >= 4 and < 8 ? 0 : 6) : 6, Today);
        var r = Rhythm.Learn(rows, Today);
        var w = r.Pick(4, true)!;
        Assert.Equal(4, w.Start);
        Assert.Equal([false, true, true, true, false, false, false], w.Days);
        Assert.Equal("Tue-Thu 04:00-08:00", w.Label());
    }

    [Fact]
    public void Sunday_night_window_runs_into_monday()
    {
        var w = new TrainWindow(22, 4, [false, false, false, false, false, false, true]);
        Assert.Equal(3, Rhythm.Elapsed(w, new DateTime(2026, 1, 19, 1, 0, 0)));
        Assert.Equal(0, Rhythm.Elapsed(w, new DateTime(2026, 1, 18, 22, 0, 0)));
        Assert.Null(Rhythm.Elapsed(w, new DateTime(2026, 1, 19, 2, 30, 0)));
        Assert.Null(Rhythm.Elapsed(w, new DateTime(2026, 1, 18, 21, 59, 0)));
    }

    [Fact]
    public void Starts_only_in_the_first_half_of_the_window()
    {
        var w = new TrainWindow(4, 4, [true, true, true, true, true, true, true]);
        Assert.True(Rhythm.StartOpen(w, new DateTime(2026, 1, 20, 4, 0, 0)));
        Assert.True(Rhythm.StartOpen(w, new DateTime(2026, 1, 20, 6, 0, 0)));
        Assert.False(Rhythm.StartOpen(w, new DateTime(2026, 1, 20, 6, 1, 0)));
        Assert.False(Rhythm.StartOpen(w, new DateTime(2026, 1, 20, 9, 0, 0)));
    }

    [Fact]
    public void Newer_weeks_count_more()
    {
        var rows = new List<HourRow>();
        for (var back = 1; back <= 28; back++)
        {
            var date = Today.AddDays(-back);
            rows.Add(Row(UsageStore.DayText(date), 10, back <= 7 ? 2 : 40));
        }
        var r = Rhythm.Learn(rows, Today);
        var plain = (7 * 2 + 21 * 40) / 28.0;
        var avg = Enumerable.Range(0, 7).Average(d => r.Scores[d * 24 + 10]);
        Assert.True(avg < plain, avg + " vs " + plain);
        Assert.True(avg > 2);
    }

    [Fact]
    public void Confidence_counts_weeks_of_data()
    {
        var short1 = Rhythm.Learn(Weeks(1, (_, _) => 1, Today), Today);
        Assert.Equal(1, short1.Weeks);
        Assert.False(short1.Learned);
        var three = Rhythm.Learn(Weeks(3, (_, _) => 1, Today), Today);
        Assert.Equal(3, three.Weeks);
        Assert.True(three.Learned);
    }

    [Fact]
    public void Missing_weekdays_do_not_look_quiet()
    {
        var r = Rhythm.Learn([Row("2026-01-19", 5, 5)], Today);
        Assert.Equal(5, r.Scores[0 * 24 + 5]);
        Assert.Equal(5, r.Scores[4 * 24 + 5]);
    }

    [Fact]
    public void Next_run_is_the_next_quiet_start()
    {
        var w = new TrainWindow(4, 4, [false, true, true, true, false, false, false]);
        var friday = new DateTime(2026, 1, 23, 10, 0, 0);
        Assert.Equal(new DateTime(2026, 1, 27, 4, 0, 0), Rhythm.Next(w, friday, friday));
        var tuesdayMorning = new DateTime(2026, 1, 20, 5, 0, 0);
        Assert.Equal(tuesdayMorning, Rhythm.Next(w, tuesdayMorning, tuesdayMorning));
        Assert.Equal(new DateTime(2026, 1, 21, 4, 0, 0), Rhythm.Next(w, tuesdayMorning, tuesdayMorning.AddHours(20)));
        Assert.Equal(new DateTime(2026, 1, 27, 4, 0, 0), Rhythm.Next(w, new DateTime(2026, 1, 22, 7, 0, 0), friday));
    }

    [Fact]
    public void Daily_counts_fill_the_timeline()
    {
        var rows = new List<HourRow> { Row("2026-01-20", 3, 4), Row("2026-01-20", 9, 6), Row("2026-01-19", 2, 7), Row("2025-12-01", 2, 9) };
        var d = Rhythm.Daily(rows, Today, 28);
        Assert.Equal(28, d.Length);
        Assert.Equal((10, 7, 0), (d[27], d[26], d[25]));
    }
}

public class PlanTests
{
    static PlanIn Good => new(true, false, true, false, null, 3600, false, 500, 300);

    [Fact]
    public void All_clear_goes()
    {
        Assert.True(TrainPlan.Decide(Good).Go);
        Assert.True(TrainPlan.Decide(Good with { SinceLast = 49 * 3600, SinceTalk = null }).Go);
        Assert.True(TrainPlan.Decide(Good with { SinceTalk = 20 * 60 }).Go);
    }

    public static IEnumerable<object[]> Blocks()
    {
        yield return [Good with { Auto = false }, "off"];
        yield return [Good with { Training = true }, "already"];
        yield return [Good with { Maintenance = true }, "maintenance"];
        yield return [Good with { Window = false }, "window"];
        yield return [Good with { SinceLast = 40 * 3600 }, "needs 8 h"];
        yield return [Good with { Game = true }, "game"];
        yield return [Good with { Calm = false }, "busier"];
        yield return [Good with { SinceTalk = 19 * 60 }, "19 minutes"];
        yield return [Good with { SinceTalk = 5 }, "0 minutes"];
        yield return [Good with { Voice = true }, "voice"];
        yield return [Good with { NewMessages = 299 }, "needs 1 more messages"];
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public void Each_condition_blocks_alone(PlanIn plan, string why)
    {
        var (go, said) = TrainPlan.Decide(plan);
        Assert.False(go);
        Assert.Contains(why, said);
    }

    [Fact]
    public void Due_schedule_skips_hours_messages_window_calm_and_auto()
    {
        var loose = Good with { Auto = false, Window = false, Calm = false, NewMessages = 0, SinceLast = 60, Sched = true };
        Assert.True(TrainPlan.Decide(loose).Go);
        Assert.False(TrainPlan.Decide(loose with { Sched = false }).Go);
    }

    [Theory]
    [InlineData("training")]
    [InlineData("maintenance")]
    [InlineData("game")]
    [InlineData("talk")]
    [InlineData("voice")]
    public void Due_schedule_keeps_the_safety_rules(string which)
    {
        var plan = Good with { Sched = true, Auto = false };
        plan = which switch
        {
            "training" => plan with { Training = true },
            "maintenance" => plan with { Maintenance = true },
            "game" => plan with { Game = true },
            "talk" => plan with { SinceTalk = 60 },
            _ => plan with { Voice = true },
        };
        Assert.False(TrainPlan.Decide(plan).Go);
        Assert.Equal(TrainPlan.Decide(plan).Why, TrainPlan.NextReason(plan));
    }

    [Fact]
    public void Reasons_say_what_is_missing()
    {
        Assert.Equal("needs 6,200 more messages and 31 h", TrainPlan.NextReason(Good with { NewMessages = 3800, Need = 10000, SinceLast = 17 * 3600 }));
        Assert.Equal("needs 31 h", TrainPlan.NextReason(Good with { SinceLast = 17 * 3600 }));
        Assert.Equal("needs 100 more messages", TrainPlan.NextReason(Good with { NewMessages = 200 }));
        Assert.Equal("waiting for the quiet window 03:00-05:00, it is 14:10", TrainPlan.NextReason(Good with { Window = false, WindowLabel = "03:00-05:00", NowText = "14:10" }));
        Assert.Equal("waiting for a calmer hour, this one is busier than usual", TrainPlan.NextReason(Good with { Calm = false }));
        Assert.Equal("eligible now, waiting for a quiet moment", TrainPlan.NextReason(Good));
        Assert.Equal("auto retrain is off", TrainPlan.NextReason(Good with { Auto = false }));
    }

    [Fact]
    public void Off_beats_everything_else()
    {
        var (go, why) = TrainPlan.Decide(new PlanIn(false, true, false, true, 5, 5, true, 0, 300));
        Assert.False(go);
        Assert.Contains("off", why);
    }
}

public class DressTests : IDisposable
{
    readonly Memory memory = new(":memory:");
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-dress-").FullName;
    readonly TabsLive live = new();
    readonly TabsAccount account = new();
    readonly List<string> said = new();

    public void Dispose()
    {
        memory.Dispose();
        Directory.Delete(tmp, true);
    }

    string Flag => Path.Join(tmp, "maintenance");

    Dress Make(TabsLive? l = null) => new(memory, l ?? live, account, RealFileSystem.Instance, Flag, said.Add);

    [Fact]
    public async Task Put_then_restore_brings_everything_back()
    {
        memory.SetState("status_kind", "playing");
        memory.SetState("status_text", "chess");
        var dress = Make();
        await dress.Put();
        Assert.Equal("Cinder [Training]", live.Nick);
        Assert.True(File.Exists(Flag));
        Assert.True(dress.Active);
        Assert.Equal(["presence", "custom", "training, cant do anything rn"], account.Calls.Last().Select(x => x?.ToString()));
        await dress.Restore();
        Assert.Equal("Cinder", live.Nick);
        Assert.False(File.Exists(Flag));
        Assert.False(dress.Active);
        Assert.Equal(["presence", "playing", "chess"], account.Calls.Last().Select(x => x?.ToString()));
    }

    [Fact]
    public async Task A_crash_marker_is_restored_by_a_fresh_instance()
    {
        await Make().Put();
        Assert.Equal("Cinder [Training]", live.Nick);
        await Make().Restore();
        Assert.Equal("Cinder", live.Nick);
        Assert.False(File.Exists(Flag));
        Assert.Null(memory.GetState("train_dress"));
    }

    [Fact]
    public async Task A_crash_during_training_puts_her_saved_status_back()
    {
        memory.SetState("status_kind", "custom");
        memory.SetState("status_text", "napping in a sunbeam");
        await Make().Put();
        Assert.Equal("training, cant do anything rn", account.Calls.Last()[2]);
        Assert.Equal("napping in a sunbeam", memory.GetState("status_text"));
        await Make().Restore();
        Assert.Equal(["presence", "custom", "napping in a sunbeam"], account.Calls.Last().Select(x => x?.ToString()));
    }

    [Fact]
    public async Task Putting_twice_keeps_the_real_nickname()
    {
        var dress = Make();
        await dress.Put();
        await dress.Put();
        await Make().Restore();
        Assert.Equal("Cinder", live.Nick);
    }

    [Fact]
    public async Task No_nickname_goes_back_to_none()
    {
        live.Nick = null;
        var dress = Make();
        await dress.Put();
        await dress.Restore();
        Assert.Null(live.Nick);
    }

    [Fact]
    public async Task Already_renamed_does_not_save_the_training_name()
    {
        live.Nick = Dress.Name;
        var dress = Make();
        await dress.Put();
        await dress.Restore();
        Assert.Null(live.Nick);
    }

    [Fact]
    public async Task Missing_permission_is_logged_and_training_goes_on()
    {
        live.Deny = true;
        var dress = Make();
        await dress.Put();
        Assert.True(File.Exists(Flag));
        Assert.Equal("Cinder", live.Nick);
        await dress.Restore();
        Assert.False(dress.Active);
        Assert.False(File.Exists(Flag));
        Assert.Contains(said, l => l.Contains("Change Nickname"));
    }

    [Fact]
    public async Task Someone_elses_maintenance_flag_is_left_alone()
    {
        File.WriteAllText(Flag, "retraining look");
        var dress = Make();
        await dress.Put();
        await dress.Restore();
        Assert.True(File.Exists(Flag));
    }

    [Fact]
    public async Task Restore_without_a_marker_does_nothing()
    {
        live.Nick = "something else";
        await Make().Restore();
        Assert.Equal("something else", live.Nick);
        Assert.Empty(account.Calls);
    }

    [Fact]
    public async Task Without_a_saved_status_it_is_cleared()
    {
        var dress = Make();
        await dress.Put();
        await dress.Restore();
        Assert.Equal(["presence", "none", ""], account.Calls.Last().Select(x => x?.ToString()));
    }
}

[Collection("core")]
public class UsageHookTests
{
    [Fact]
    public void Chat_messages_are_counted_but_bots_and_ignored_ones_are_not()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([], [Llm.Say("NO"), Llm.Say("NO"), Llm.Say("NO")]);
        r.Run(core, CoreRig.Msg("hi", guildId: 2));
        r.Run(core, CoreRig.Msg("hi", fromBot: true));
        Assert.Empty(r.Memory.Usage.Rows(2));
        r.Run(core, CoreRig.Msg("nice weather"));
        r.Run(core, CoreRig.Msg("really nice", id: 2));
        r.Run(core, CoreRig.Msg("(voice line)", id: 3, viaVoice: true));
        var rows = r.Memory.Usage.Rows(2);
        Assert.Equal(2, rows.Sum(x => x.Msgs));
        Assert.Equal(0, rows.Sum(x => x.Dms));
    }
}
