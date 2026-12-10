using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public class RobloxSupervisorTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeUi ui = new();
    readonly Launchers launchers;
    readonly List<double> slept = [];
    Action? onSleep;

    public RobloxSupervisorTests()
    {
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, new KeyRunner(), Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        var steam = new Steam(rig.Memory, rig.Platform, desktop, host, new FakeStore(), paths, _ => 1L << 40, _ => Task.CompletedTask) { Tools = rig.Tools, AvailableMb = () => 100000 };
        launchers = new Launchers(steam, rig.Platform, ui, s =>
        {
            slept.Add(s);
            onSleep?.Invoke();
            return Task.CompletedTask;
        }) { Tools = rig.Tools };
        Reset();
        rig.Memory.SetState("roblox_on", "1");
        ui.Shown = ["Roblox"];
        var p = launchers.Policy();
        p.Places.Add(new RobloxPlace(123, "Cool Game"));
        launchers.SavePolicy(p);
    }

    static void Reset()
    {
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        Launchers.Trouble = "";
        SteamGuard.Control = null;
    }

    public void Dispose()
    {
        Reset();
        Steam.Instance = null;
        Launchers.Instance = null;
        Directory.Delete(tmp, true);
    }

    void Die() => host.Procs_.RemoveAll(p => p.Contains("Sober"));

    int Starts => host.Started.Count(s => s.Unit == Launchers.SoberUnit);

    [Fact]
    public async Task A_closed_sober_comes_back_on_the_same_place()
    {
        await launchers.Launch("roblox", "123");
        Assert.Equal(1, Starts);
        Die();
        await launchers.Supervise();
        Assert.Equal(2, Starts);
        Assert.Contains("roblox://placeId=123", host.Started.Last().Argv);
        Assert.Equal(Launchers.Restarted, launchers.TakeRestartNotice());
        Assert.Null(launchers.TakeRestartNotice());
    }

    [Fact]
    public async Task Home_comes_back_as_home()
    {
        await launchers.Launch("roblox", "home");
        Die();
        await launchers.Supervise();
        Assert.Equal(2, Starts);
        Assert.DoesNotContain(host.Started.Last().Argv, a => a.StartsWith("roblox://", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_happens_while_it_is_still_running()
    {
        await launchers.Launch("roblox", "123");
        await launchers.Supervise();
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task It_waits_a_few_seconds_and_looks_again_before_relaunching()
    {
        await launchers.Launch("roblox", "123");
        Die();
        slept.Clear();
        await launchers.Supervise();
        Assert.Contains(Launchers.Debounce, slept);
        Assert.Equal(2, Starts);

        Die();
        onSleep = () => host.Procs_.Add("9 flatpak run org.vinegarhq.Sober");
        await launchers.Supervise();
        Assert.Equal(2, Starts);
    }

    [Fact]
    public async Task Six_relaunches_in_ten_minutes_then_it_gives_up_once()
    {
        await launchers.Launch("roblox", "123");
        for (var i = 0; i < Launchers.RelaunchLimit; i++)
        {
            Die();
            await launchers.Supervise();
        }
        Assert.Equal(1 + Launchers.RelaunchLimit, Starts);
        Die();
        await launchers.Supervise();
        Assert.Equal(1 + Launchers.RelaunchLimit, Starts);
        Assert.True(launchers.GaveUp);
        Assert.False(launchers.Wanted);
        Assert.Contains("keeps closing", Launchers.Trouble);
        Assert.Single(rig.Out.Lines, l => l.Contains("keeps closing"));
        Assert.Contains("keeps closing", Steam.PlayingNote());
        Die();
        await launchers.Supervise();
        Assert.Single(rig.Out.Lines, l => l.Contains("keeps closing"));
        Assert.Contains("keeps closing", await launchers.StatusText("roblox"));
    }

    [Fact]
    public async Task Old_relaunches_stop_counting_after_ten_minutes()
    {
        await launchers.Launch("roblox", "123");
        for (var i = 0; i < Launchers.RelaunchLimit; i++)
        {
            Die();
            rig.Clock.Now += 120;
            await launchers.Supervise();
        }
        rig.Clock.Now += 300;
        Die();
        await launchers.Supervise();
        Assert.False(launchers.GaveUp);
        Assert.Equal(2 + Launchers.RelaunchLimit, Starts);
    }

    [Fact]
    public async Task An_explicit_stop_is_never_undone()
    {
        await launchers.Launch("roblox", "123");
        await launchers.Stop("roblox");
        Die();
        await launchers.Supervise();
        Assert.Equal(1, Starts);
        Assert.False(launchers.Wanted);

        await launchers.Launch("roblox", "123");
        await launchers.KillAll();
        Die();
        await launchers.Supervise();
        Assert.Equal(2, Starts);
    }

    [Fact]
    public async Task Turning_roblox_off_or_ending_the_session_stops_it_too()
    {
        await launchers.Launch("roblox", "123");
        launchers.SessionEnded();
        Die();
        await launchers.Supervise();
        Assert.Equal(1, Starts);

        await launchers.Launch("roblox", "123");
        rig.Memory.SetState("roblox_on", "0");
        Die();
        await launchers.Supervise();
        Assert.Equal(2, Starts);
    }

    [Fact]
    public async Task Owner_control_blocks_the_relaunch_and_a_close_there_counts_as_a_stop()
    {
        await launchers.Launch("roblox", "123");
        SteamGuard.Control = () => true;
        Die();
        await launchers.Supervise();
        Assert.Equal(1, Starts);
        Assert.False(launchers.Wanted);
        SteamGuard.Control = null;
        await launchers.Supervise();
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task Training_blocks_the_relaunch()
    {
        await launchers.Launch("roblox", "123");
        File.WriteAllText(Path.Join(tmp, "maintenance"), "x");
        Die();
        await launchers.Supervise();
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task A_window_that_stays_gone_gets_the_app_reopened()
    {
        await launchers.Launch("roblox", "123");
        await launchers.Supervise();
        ui.Shown = [];
        await launchers.Supervise();
        Assert.Equal(1, Starts);
        rig.Clock.Now += Launchers.WindowGrace + 1;
        await launchers.Supervise();
        Assert.Equal(2, Starts);
    }

    [Fact]
    public async Task Lifetimes_are_counted_and_shown()
    {
        await launchers.Launch("roblox", "123");
        rig.Clock.Now += 100;
        Die();
        await launchers.Supervise();
        rig.Clock.Now += 50;
        Die();
        await launchers.Supervise();
        var s = launchers.RobloxStats();
        Assert.Equal(2, s.Restarts);
        Assert.Equal(2, s.Runs);
        Assert.Equal(75, s.AverageLife);
        Assert.Contains("sober restarts 2, average life 75s over 2 runs", await launchers.StatusText("roblox"));
        Assert.Equal("100,50", rig.Memory.GetState("sober_lifetimes"));
    }

    [Fact]
    public async Task Revive_waits_for_the_window_and_tells_the_model()
    {
        await launchers.Launch("roblox", "123");
        Die();
        Assert.True(await launchers.Revive());
        Assert.Equal(Launchers.Restarted, launchers.TakeRestartNotice());
    }

    [Fact]
    public async Task Revive_gives_up_when_it_is_not_wanted()
    {
        await launchers.Launch("roblox", "123");
        await launchers.Stop("roblox");
        Assert.False(await launchers.Revive());
    }

    [Fact]
    public async Task A_session_carries_on_after_a_short_disappearance()
    {
        var l = 0;
        var scenes = new List<string>();
        string? notice = null;
        var d = new GameDeps
        {
            Look = () => Task.FromResult("same screen"),
            Think = (g, s) =>
            {
                scenes.Add(s);
                return Task.FromResult("{\"actions\":[{\"do\":\"wait\",\"seconds\":0}]}");
            },
            Act = m => Task.CompletedTask,
            Reason = () => Task.FromResult<string?>(++l > 8 ? "time was up" : null),
            Now = () => 0,
            Sleep = s => Task.CompletedTask,
            Notice = () =>
            {
                var n = notice;
                notice = null;
                if (l == 3) n = Launchers.Restarted;
                return n;
            },
        };
        var session = new GameSession("x") { StuckAfter = 3 };
        var r = await session.Run(30, d);
        Assert.Equal("time was up", r.Reason);
        Assert.Contains(scenes, s => s.StartsWith(Launchers.Restarted, StringComparison.Ordinal));
        Assert.Equal(8, r.Steps);
        var at = scenes.FindIndex(s => s.StartsWith(Launchers.Restarted, StringComparison.Ordinal));
        Assert.DoesNotContain("you are stuck", scenes[at]);
        Assert.DoesNotContain("you are stuck", scenes[at + 1]);
    }
}
