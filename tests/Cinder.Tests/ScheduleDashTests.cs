using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class ScheduleDashTests : IDisposable
{
    const string Script = "import sys, time\nprint('loading base', flush=True)\ntime.sleep(%s)\nprint('done', flush=True)\n";
    static readonly double Wednesday1am = new DateTimeOffset(2026, 1, 21, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    readonly Memory memory;
    readonly ManualClock clock = new() { Now = Wednesday1am };
    readonly List<Tabs> made = new();

    public ScheduleDashTests()
    {
        memory = new Memory(":memory:", new VirtualClock(Wednesday1am));
    }

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    Tabs Setup(int sleep = 1, bool learned = true, bool ready = true)
    {
        var t = Build(memory, clock);
        made.Add(t);
        if (ready)
        {
            var b = Path.Join(t.Tmp, "base");
            Directory.CreateDirectory(b);
            File.WriteAllText(Path.Join(b, "config.json"), "{}");
            t.EnvVars["TRAIN_BASE_PATH"] = b;
            t.EnvVars["TRAIN_DISK_PATH"] = t.Tmp;
            t.EnvVars["TRAIN_MIN_DISK_GB"] = "0";
            t.EnvVars["TRAIN_MIN_VRAM_MB"] = "9000";
        }
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "100";
        t.Bot.Gpu = new TrainGpu();
        memory.SetOptin(1, true);
        memory.LogMessage(General, 1, "mia", "what should we play tonight", ts: Wednesday1am - 5 * 3600);
        for (var i = 0; i < 100; i++) memory.LogMessage(General, 1, "mia", "message number " + i, ts: Wednesday1am - 5 * 3600 + 2 + i);
        memory.LogMessage(General, 99, "Cinder", "something with cats obviously", ts: Wednesday1am - 5 * 3600 + 1, isBot: true);
        t.D.TrainArgv = (cmd, force) => ["python3", "-I", "-u", "-c", Py.F(Script, sleep), cmd];
        t.D.StopGrace = 5;
        t.D.VramWait = 0;
        if (learned) Seed();
        TrainPlanOn();
        return t;
    }

    void TrainPlanOn() => memory.SetState("train_auto", "1");

    void Seed(int weeks = 3)
    {
        var today = memory.Usage.Local(Wednesday1am).Date;
        for (var back = 1; back <= weeks * 7; back++)
            for (var h = 8; h < 24; h++)
                memory.Sql.Exec("INSERT OR REPLACE INTO activity_hours(day, hour, msgs) VALUES (?,?,?)", UsageStore.DayText(today.AddDays(-back)), (long)h, 10L);
    }

    static async Task Finish(Tabs t)
    {
        if (t.D.JobWatch != null) await t.D.JobWatch;
    }

    [Fact]
    public async Task Tick_starts_in_the_quiet_window_and_dresses_her_for_the_run()
    {
        var t = Setup(sleep: 2);
        Assert.True(await t.D.SchedTick());
        Assert.Equal("Cinder [Training]", t.Live.Nick);
        Assert.True(File.Exists(t.D.MaintenancePath!));
        Assert.Contains(t.Account.Calls, c => (string)c[0] == "presence" && (string)c[2] == "training, cant do anything rn");
        Assert.False(t.D.JobForced);
        await Finish(t);
        Assert.Equal("Cinder", t.Live.Nick);
        Assert.False(File.Exists(t.D.MaintenancePath!));
        Assert.Contains(memory.AuditRows(), a => a.Str("action") == "/training/skipped");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("needs", t.D.SchedWhy);
    }

    [Fact]
    public async Task Cancel_gives_her_name_back_too()
    {
        var t = Setup(sleep: 30);
        Assert.True(await t.D.SchedTick());
        Assert.Equal("Cinder [Training]", t.Live.Nick);
        var (status, _, _) = Run(t.D, c => Post(c, t.D, "/api/training/cancel"));
        Assert.Equal(200, status);
        Assert.Equal("Cinder", t.Live.Nick);
        Assert.False(File.Exists(t.D.MaintenancePath!));
        Assert.Contains(memory.AuditRows(), a => a.Str("action") == "/training/cancelled");
    }

    [Fact]
    public async Task Forced_runs_get_the_new_name_as_well()
    {
        var t = Setup(sleep: 30);
        var (status, _, _) = Run(t.D, c => Post(c, t.D, "/api/training/start", new Row { ["confirm"] = "RETRAIN" }));
        Assert.Equal(200, status);
        Assert.Equal("Cinder [Training]", t.Live.Nick);
        Run(t.D, c => Post(c, t.D, "/api/training/cancel"));
        Assert.Equal("Cinder", t.Live.Nick);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Tick_waits_when_anything_is_off()
    {
        var t = Setup();
        memory.SetState("train_auto", "0");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("off", t.D.SchedWhy);
        TrainPlanOn();
        clock.Now = Wednesday1am + 10 * 3600;
        Assert.False(await t.D.SchedTick());
        Assert.Contains("window", t.D.SchedWhy);
        clock.Now = Wednesday1am;
        memory.LogMessage(General, 2, "bo", "anyone around", ts: Wednesday1am - 600);
        Assert.False(await t.D.SchedTick());
        Assert.Contains("minutes ago", t.D.SchedWhy);
        memory.Sql.Exec("DELETE FROM messages WHERE author_id=2");
        ((TabsVoice)t.Bot.Voice!).Joined = VoiceId;
        Assert.False(await t.D.SchedTick());
        Assert.Contains("voice", t.D.SchedWhy);
        ((TabsVoice)t.Bot.Voice!).Joined = null;
        File.WriteAllText(t.D.MaintenancePath!, "retraining look");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("maintenance", t.D.SchedWhy);
        File.Delete(t.D.MaintenancePath!);
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "500";
        Assert.False(await t.D.SchedTick());
        Assert.Contains("more messages", t.D.SchedWhy);
        Assert.Null(t.D.Job);
        Assert.Equal("Cinder", t.Live.Nick);
    }

    static double At(string utc) => DateTimeOffset.Parse(utc + "Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds();

    void SeedWith(Func<int, long> busy, int days = 21)
    {
        var today = memory.Usage.Local(Wednesday1am).Date;
        for (var back = 1; back <= days; back++)
            for (var h = 0; h < 24; h++)
                memory.Sql.Exec("INSERT OR REPLACE INTO activity_hours(day, hour, msgs) VALUES (?,?,?)", UsageStore.DayText(today.AddDays(-back)), (long)h, busy(h));
    }

    [Fact]
    public async Task Outside_the_window_blocks_even_while_still_learning()
    {
        var t = Setup(learned: false);
        clock.Now = Wednesday1am + 13 * 3600 + 600;
        Assert.False(await t.D.SchedTick());
        Assert.Equal("outside the quiet window 03:00-08:00", t.D.SchedWhy);
        var j = Run(t.D, async c => await c.Get("/cinder/api/train/activity", DashKit.K)).Json!;
        Assert.Equal("waiting for the quiet window 03:00-08:00, it is 14:10", (string)j["next_reason"]!);
        Assert.True((bool)j["learning"]!);
        Assert.NotNull(j["next_eligible"]);
        Assert.Null(t.D.Job);
    }

    [Fact]
    public async Task Inside_the_default_window_starts_while_learning()
    {
        var t = Setup(learned: false);
        clock.Now = Wednesday1am + 3 * 3600;
        Assert.True(await t.D.SchedTick());
        await Finish(t);
    }

    [Fact]
    public async Task Default_window_can_wrap_past_midnight()
    {
        var t = Setup(learned: false);
        t.EnvVars["TRAIN_DEFAULT_WINDOW"] = "22-4";
        Assert.True(await t.D.SchedTick());
        await Finish(t);
        memory.DropState(Dash.LastKey);
        clock.Now = Wednesday1am + 11 * 3600;
        Assert.False(await t.D.SchedTick());
        Assert.Contains("22:00-04:00", t.D.SchedWhy);
    }

    [Fact]
    public async Task Bad_default_window_falls_back_to_three_to_eight()
    {
        var t = Setup(learned: false);
        t.EnvVars["TRAIN_DEFAULT_WINDOW"] = "soon";
        Assert.False(await t.D.SchedTick());
        Assert.Contains("03:00-08:00", t.D.SchedWhy);
    }

    [Fact]
    public async Task Learned_window_is_used_from_three_days_of_data()
    {
        var t = Setup(learned: false);
        SeedWith(h => h < 8 ? 0 : 10, days: 2);
        Assert.False(await t.D.SchedTick());
        Assert.Contains("03:00-08:00", t.D.SchedWhy);
        SeedWith(h => h < 8 ? 0 : 10, days: 3);
        Assert.True(await t.D.SchedTick());
        await Finish(t);
    }

    [Fact]
    public async Task A_busy_hour_inside_the_window_waits()
    {
        var t = Setup(learned: false);
        memory.SetState("train_window_hours", 12L);
        SeedWith(h => h < 6 ? 0 : h < 12 ? 20 : h < 18 ? 5 : 10);
        clock.Now = Wednesday1am + 19 * 3600;
        Assert.False(await t.D.SchedTick());
        Assert.Equal("this hour is busier than usual", t.D.SchedWhy);
        clock.Now = Wednesday1am + 1 * 3600;
        Assert.True(await t.D.SchedTick());
        await Finish(t);
    }

    [Theory]
    [InlineData("2026-03-08T07:30:00", false)]
    [InlineData("2026-03-08T08:30:00", true)]
    [InlineData("2026-11-01T08:30:00", false)]
    [InlineData("2026-11-01T09:30:00", true)]
    public async Task Window_follows_the_clock_across_daylight_saving(string utc, bool starts)
    {
        var t = Setup(learned: false);
        _ = memory.Usage;
        memory.Sql.Exec("DELETE FROM activity_hours");
        clock.Now = At(utc);
        Assert.Equal(starts, await t.D.SchedTick());
        await Finish(t);
    }

    [Fact]
    public void Manual_force_ignores_the_window_and_the_counters()
    {
        var t = Setup(learned: false);
        clock.Now = Wednesday1am + 13 * 3600;
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "100000";
        var (status, _, _) = Run(t.D, c => Post(c, t.D, "/api/training/start", new Row { ["confirm"] = "RETRAIN" }));
        Assert.Equal(200, status);
        Run(t.D, c => Post(c, t.D, "/api/training/cancel"));
    }

    [Fact]
    public async Task Only_hours_met_waits_for_messages()
    {
        var t = Setup();
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "1000";
        Assert.False(await t.D.SchedTick());
        Assert.Matches(@"^needs [\d,]+ more messages$", t.D.SchedWhy);
        Assert.Null(t.D.Job);
    }

    [Fact]
    public async Task Only_messages_met_waits_for_hours()
    {
        var t = Setup();
        memory.SetState(Dash.LastKey, (Wednesday1am - 30 * 3600).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(await t.D.SchedTick());
        Assert.Equal("needs 18 h", t.D.SchedWhy);
        Assert.Null(t.D.Job);
        t.EnvVars["TRAIN_MIN_HOURS"] = "10";
        Assert.True(await t.D.SchedTick());
        await Finish(t);
    }

    [Fact]
    public async Task Both_met_starts_and_a_failed_attempt_resets_the_hour_timer()
    {
        var t = Setup(ready: false);
        Assert.False(await t.D.SchedTick());
        Assert.Contains("TRAIN_BASE_PATH", t.D.SchedWhy);
        Assert.NotNull(memory.GetState(Dash.LastKey));
        Assert.Equal("Cinder", t.Live.Nick);
        var b = Path.Join(t.Tmp, "base");
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Join(b, "config.json"), "{}");
        t.EnvVars["TRAIN_BASE_PATH"] = b;
        t.EnvVars["TRAIN_DISK_PATH"] = t.Tmp;
        t.EnvVars["TRAIN_MIN_DISK_GB"] = "0";
        t.EnvVars["TRAIN_MIN_VRAM_MB"] = "9000";
        Assert.False(await t.D.SchedTick());
        Assert.Equal("needs 48 h", t.D.SchedWhy);
        clock.Now += 47 * 3600;
        Assert.False(await t.D.SchedTick());
        Assert.Equal("needs 1 h", t.D.SchedWhy);
        clock.Now += 3600;
        Assert.True(await t.D.SchedTick());
        await Finish(t);
    }

    [Fact]
    public void Auto_is_on_unless_the_owner_turned_it_off()
    {
        Assert.True(TrainPlan.AutoOn(memory));
        memory.SetState("train_auto", "0");
        Assert.False(TrainPlan.AutoOn(memory));
        memory.SetState("train_auto", "1");
        Assert.True(TrainPlan.AutoOn(memory));
    }

    [Fact]
    public void Env_defaults_and_stored_settings_with_validation()
    {
        var t = Setup();
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "";
        Assert.Equal(10000, t.D.MinMessages());
        Assert.Equal(48, t.D.MinHours());
        t.EnvVars["TRAIN_MIN_HOURS"] = "72";
        Assert.Equal(72, t.D.MinHours());
        var ok = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["min_hours"] = 24L, ["min_messages"] = 2500L }));
        Assert.Equal(200, ok.Status);
        Assert.Equal(24L, (long)ok.Json!["min_hours"]!);
        Assert.Equal(2500L, (long)ok.Json!["min_messages"]!);
        Assert.Equal(24, t.D.MinHours());
        Assert.Equal(2500, t.D.MinMessages());
        foreach (var bad in new[] { new Row { ["min_hours"] = 0L }, new Row { ["min_hours"] = 721L }, new Row { ["min_messages"] = 99L }, new Row { ["min_messages"] = 1000001L }, new Row { ["min_messages"] = "lots" } })
            Assert.Equal(400, Run(t.D, async c => await Post(c, t.D, "/api/train/settings", bad)).Status);
        Assert.Equal(24, t.D.MinHours());
        Assert.Equal(2500, t.D.MinMessages());
    }

    [Fact]
    public void Activity_route_says_why_and_what_is_missing()
    {
        var t = Setup();
        memory.SetState(Dash.MinMessagesKey, "5000");
        memory.SetState(Dash.LastKey, (Wednesday1am - 17 * 3600).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        var j = Run(t.D, async c => await c.Get("/cinder/api/train/activity", DashKit.K)).Json!;
        Assert.Equal(17.0, (double)j["hours_since"]!);
        Assert.Equal(48L, (long)j["hours_needed"]!);
        Assert.Equal(5000L, (long)j["messages_needed"]!);
        Assert.Equal(101L, (long)j["new_messages"]!);
        Assert.False((bool)j["learning"]!);
        Assert.Null(j["next_eligible"]);
        Assert.Equal("needs 4,899 more messages and 31 h", (string)j["next_reason"]!);
        memory.SetState("train_auto", "0");
        j = Run(t.D, async c => await c.Get("/cinder/api/train/activity", DashKit.K)).Json!;
        Assert.Equal("auto retrain is off", (string)j["next_reason"]!);
    }

    [Fact]
    public void Activity_route_needs_the_key()
    {
        var t = Setup();
        var r = Run(t.D, async c => await c.Get("/cinder/api/train/activity", new Dictionary<string, string>()));
        Assert.Equal(401, r.Status);
        var post = Run(t.D, async c => await c.Post("/cinder/api/train/settings", new Row { ["auto"] = true }, new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1" }));
        Assert.Equal(403, post.Status);
        var anon = Run(t.D, async c => await c.Post("/cinder/api/train/settings", new Row { ["auto"] = true }, new Dictionary<string, string> { ["X-Cinder-Ask"] = "1" }));
        Assert.Equal(401, anon.Status);
    }

    [Fact]
    public void Activity_route_hands_over_the_graph_data()
    {
        var t = Setup();
        memory.Audit("/training/finished", true, ts: Wednesday1am - 2 * 86400);
        memory.Audit("/training/rejected-by-the-eval-gate", false, ts: Wednesday1am - 5 * 86400);
        memory.Audit("/training/cancelled", false, ts: Wednesday1am - 9 * 86400);
        memory.Audit("/training/failed", false, ts: Wednesday1am - 40 * 86400);
        var r = Run(t.D, async c => await c.Get("/cinder/api/train/activity", DashKit.K));
        Assert.Equal(200, r.Status);
        var j = r.Json!;
        Assert.Equal("America/Chicago", (string)j["tz"]!);
        Assert.Equal(7, j["heat"]!.AsArray().Count);
        Assert.Equal(24, j["heat"]![0]!.AsArray().Count);
        Assert.Equal(24, j["profile"]!.AsArray().Count);
        Assert.Equal(28, j["daily"]!.AsArray().Count);
        Assert.False((bool)j["learning"]!);
        Assert.Equal(3.0, (double)j["weeks"]!);
        Assert.Equal(0L, (long)j["quiet"]!["start"]!);
        Assert.Equal("every day 00:00-03:00", (string)j["quiet"]!["label"]!);
        Assert.Equal(3L, (long)j["quiet"]!["hours"]!);
        Assert.Equal(["aborted", "promoted", "rejected"], j["runs"]!.AsArray().Select(x => (string)x!["outcome"]!).Order());
        Assert.Equal(3, j["runs"]!.AsArray().Count);
        Assert.Equal(2L, (long)j["now"]!["dow"]!);
        Assert.Equal(1L, (long)j["now"]!["hour"]!);
        Assert.Contains("learned from 3 weeks", (string)j["summary"]!);
        Assert.True((bool)j["auto"]!);
        Assert.NotNull(j["next_run"]);
        Assert.Equal(Wednesday1am - 2 * 86400, (double)j["last_run"]!);
    }

    [Fact]
    public void Activity_route_on_a_new_install_says_still_learning()
    {
        var t = Setup(learned: false);
        memory.SetState("train_auto", "0");
        var r = Run(t.D, async c => await c.Get("/cinder/api/train/activity", DashKit.K));
        var j = r.Json!;
        Assert.True((bool)j["learning"]!);
        Assert.Contains("still learning", (string)j["summary"]!);
    }

    [Fact]
    public void Settings_toggle_auto_and_window_length()
    {
        var t = Setup();
        var on = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["auto"] = false, ["hours"] = 5L }));
        Assert.Equal(200, on.Status);
        Assert.Equal("0", memory.GetState("train_auto"));
        Assert.Equal(5, TrainPlan.WindowHours(memory));
        Assert.Equal(5L, (long)on.Json!["window_hours"]!);
        var bad = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["hours"] = 99L }));
        Assert.Equal(400, bad.Status);
        var word = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["auto"] = "yes" }));
        Assert.Equal(400, word.Status);
        var text = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["hours"] = "lots" }));
        Assert.Equal(400, text.Status);
        Assert.Equal(5, TrainPlan.WindowHours(memory));
        Assert.Contains(memory.AuditRows(), a => a.Str("action") == "/api/train/settings" && a.Long("ok") == 1);
    }

    [Fact]
    public void Slash_command_text()
    {
        Setup();
        memory.SetState("train_auto", "0");
        Assert.Contains("only ned", TrainPlan.AutoCommand(memory, false, "on"));
        Assert.Equal("0", memory.GetState("train_auto"));
        Assert.Contains("auto retrain is on", TrainPlan.AutoCommand(memory, true, "on"));
        Assert.Contains("quiet window every day 00:00-03:00", TrainPlan.AutoCommand(memory, true, "status"));
        Assert.Contains("auto retrain is off", TrainPlan.AutoCommand(memory, true, "off"));
        Assert.Contains("use on", TrainPlan.AutoCommand(memory, true, "maybe"));
    }

    [Fact]
    public async Task Voice_minutes_count_only_with_people_in_the_call()
    {
        var t = Setup();
        t.D.CountVoice();
        ((TabsVoice)t.Bot.Voice!).Joined = VoiceId;
        t.D.CountVoice();
        t.D.CountVoice();
        Assert.Equal(2, memory.Usage.Rows(2, Wednesday1am).Sum(r => r.VoiceMin));
        await Task.CompletedTask;
    }

    Tabs Scheduled(double ago, bool daily = false, int sleep = 2)
    {
        var t = Setup(sleep: sleep);
        clock.Now = Wednesday1am + 10 * 3600;
        t.EnvVars["TRAIN_MIN_MESSAGES"] = "9999";
        memory.SetState("train_auto", "0");
        TrainAt.Write(memory, new AtState((long)(clock.Now - ago), daily, "01:00"));
        return t;
    }

    [Fact]
    public async Task Schedule_not_due_yet_changes_nothing()
    {
        var t = Setup();
        TrainAt.Write(memory, new AtState((long)Wednesday1am + 3600, false, "02:00"));
        memory.SetState("train_auto", "0");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("off", t.D.SchedWhy);
        Assert.NotNull(TrainAt.Read(memory));
    }

    [Fact]
    public async Task Due_schedule_starts_past_hours_messages_window_and_auto_then_clears()
    {
        var t = Scheduled(60);
        Assert.True(await t.D.SchedTick());
        Assert.Null(TrainAt.Read(memory));
        await Finish(t);
    }

    [Fact]
    public async Task Daily_schedule_moves_to_the_next_day_after_a_start()
    {
        var t = Scheduled(60, daily: true);
        Assert.True(await t.D.SchedTick());
        var next = TrainAt.Read(memory)!;
        Assert.True(next.Daily);
        Assert.Equal(new DateTimeOffset(2026, 1, 22, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), next.At);
        await Finish(t);
    }

    [Fact]
    public async Task Due_schedule_still_waits_for_every_safety_rule()
    {
        var t = Scheduled(60);
        memory.LogMessage(General, 2, "bo", "anyone around", ts: clock.Now - 600);
        Assert.False(await t.D.SchedTick());
        Assert.Contains("minutes ago", t.D.SchedWhy);
        memory.Sql.Exec("DELETE FROM messages WHERE author_id=2");
        ((TabsVoice)t.Bot.Voice!).Joined = VoiceId;
        Assert.False(await t.D.SchedTick());
        Assert.Contains("voice", t.D.SchedWhy);
        ((TabsVoice)t.Bot.Voice!).Joined = null;
        File.WriteAllText(t.D.MaintenancePath!, "retraining look");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("maintenance", t.D.SchedWhy);
        File.Delete(t.D.MaintenancePath!);
        Assert.NotNull(TrainAt.Read(memory));
    }

    [Fact]
    public async Task One_shot_gives_up_after_six_hours()
    {
        var t = Scheduled(6 * 3600 + 60);
        memory.LogMessage(General, 2, "bo", "anyone around", ts: clock.Now - 600);
        Assert.False(await t.D.SchedTick());
        Assert.Null(TrainAt.Read(memory));
    }

    [Fact]
    public async Task Daily_gives_up_to_tomorrow()
    {
        var t = Scheduled(6 * 3600 + 60, daily: true);
        Assert.False(await t.D.SchedTick());
        var next = TrainAt.Read(memory)!;
        Assert.Equal(new DateTimeOffset(2026, 1, 22, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), next.At);
    }

    [Fact]
    public async Task Without_a_schedule_the_old_rules_still_apply()
    {
        var t = Setup();
        clock.Now = Wednesday1am + 10 * 3600;
        memory.SetState("train_auto", "0");
        Assert.False(await t.D.SchedTick());
        Assert.Contains("off", t.D.SchedWhy);
        TrainPlanOn();
        Assert.False(await t.D.SchedTick());
        Assert.Contains("window", t.D.SchedWhy);
    }

    [Fact]
    public void Settings_route_sets_and_clears_the_start_time()
    {
        var t = Setup();
        var ok = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["at"] = "01:00", ["daily"] = true }));
        Assert.Equal(200, ok.Status);
        Assert.True((bool)ok.Json!["train_at_daily"]!);
        Assert.Equal(new DateTimeOffset(2026, 1, 21, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() + 86400, (long)ok.Json!["train_at"]!);
        Assert.Contains("America/Chicago", (string)ok.Json!["next_start_text"]!);
        var tab = Run(t.D, async c => await c.Get("/cinder/api/training", DashKit.K));
        Assert.True((bool)tab.Json!["train_at_daily"]!);
        var off = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["daily"] = false }));
        Assert.False((bool)off.Json!["train_at_daily"]!);
        var gone = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["at"] = null }));
        Assert.Equal(200, gone.Status);
        Assert.Null(gone.Json!["train_at"]);
        Assert.Null(TrainAt.Read(memory));
        var iso = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["at"] = "2026-01-22T01:30" }));
        Assert.Equal(200, iso.Status);
        Assert.Equal(new DateTimeOffset(2026, 1, 22, 7, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds(), (long)iso.Json!["train_at"]!);
    }

    [Fact]
    public void Settings_route_rejects_bad_start_times()
    {
        var t = Setup();
        TrainAt.Clear(memory);
        foreach (var bad in new[] { new Row { ["at"] = "25:00" }, new Row { ["at"] = "soon" }, new Row { ["at"] = 5L }, new Row { ["at"] = "2020-01-01T01:00" }, new Row { ["at"] = "01:00", ["daily"] = "yes" }, new Row { ["daily"] = true } })
            Assert.Equal(400, Run(t.D, async c => await Post(c, t.D, "/api/train/settings", bad)).Status);
        Assert.Null(TrainAt.Read(memory));
    }

    [Fact]
    public void One_am_follows_daylight_saving()
    {
        var usage = memory.Usage;
        double Utc(int mo, int d, int h, int mi = 0) => new DateTimeOffset(2026, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal(Utc(3, 8, 7), TrainAt.Next(usage, "01:00", Utc(3, 7, 12)));
        Assert.Equal(Utc(3, 9, 6), TrainAt.Next(usage, "01:00", Utc(3, 8, 8)));
        Assert.Equal(Utc(3, 8, 8, 30), TrainAt.Next(usage, "02:30", Utc(3, 7, 12)));
        Assert.Equal(Utc(11, 2, 7), TrainAt.Next(usage, "01:00", Utc(11, 1, 12)));
        Assert.Equal(Utc(1, 22, 7), TrainAt.Next(usage, "01:00", Utc(1, 21, 7)));
    }
}
