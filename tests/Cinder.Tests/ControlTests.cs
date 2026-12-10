using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class ControlTests : IDisposable
{
    const string Secret = "hunter2-correct-horse";
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly KeyRunner runner = new();
    readonly Cinder.Core.Desktop desktop;
    readonly RemoteControl control;
    double now = 1000;
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, Owner = true };

    public ControlTests()
    {
        desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, runner, Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        control = new RemoteControl(desktop, rig.Memory, () => now) { Grab = () => Task.FromResult(new byte[] { 0xFF, 0xD8, 0xFF, 1 }) };
        rig.Memory.SetState("desktop_on", "1");
    }

    public void Dispose()
    {
        SteamGuard.Control = null;
        SteamGuard.Until = 0;
        SteamGuard.Up = null;
        RemoteControl.Instance = null;
        Directory.Delete(tmp, true);
    }

    static JsonArray Ev(string json) => (JsonArray)JsonNode.Parse(json)!;

    [Fact]
    public void Pointer_math_scales_and_clamps()
    {
        Assert.Equal(0, ControlMap.Scale(0, 1920));
        Assert.Equal(1919, ControlMap.Scale(1, 1920));
        Assert.Equal(960, ControlMap.Scale(0.5, 1920));
        Assert.Equal(0, ControlMap.Scale(-3, 1080));
        Assert.Equal(1079, ControlMap.Scale(9, 1080));
        Assert.Equal(0, ControlMap.Scale(double.NaN, 1080));
        var (fx, fy) = ControlMap.Fraction(320, 180, 640, 360);
        Assert.Equal((0.5, 0.5), (fx, fy));
        Assert.Equal((1.0, 0.0), ControlMap.Fraction(900, -4, 640, 360));
    }

    [Fact]
    public void Events_become_xdotool_steps_and_moves_collapse()
    {
        var steps = ControlMap.Plan(Ev("""[{"t":"move","x":0.1,"y":0.1},{"t":"move","x":0.5,"y":0.5},{"t":"click","x":0.5,"y":0.5,"b":3},{"t":"click","x":0,"y":0,"n":2},{"t":"scroll","x":1,"y":1,"dy":-2},{"t":"down","x":0.25,"y":0.5},{"t":"up","x":0.75,"y":0.5}]"""), 1920, 1080);
        Assert.Equal(["xdotool", "mousemove", "960", "540"], steps[0].Argv);
        Assert.Equal(["xdotool", "mousemove", "960", "540", "click", "--repeat", "1", "3"], steps[1].Argv);
        Assert.Equal(["xdotool", "mousemove", "0", "0", "click", "--repeat", "2", "1"], steps[2].Argv);
        Assert.Equal(["xdotool", "mousemove", "1919", "1079", "click", "--repeat", "2", "4"], steps[3].Argv);
        Assert.Equal(["xdotool", "mousemove", "480", "540", "mousedown", "1"], steps[4].Argv);
        Assert.Equal(["xdotool", "mousemove", "1439", "540", "mouseup", "1"], steps[5].Argv);
        Assert.Equal(6, steps.Count);
    }

    [Fact]
    public void Keys_are_whitelisted_and_dangerous_chords_are_refused()
    {
        Assert.Equal(["xdotool", "key", "--clearmodifiers", "--", "ctrl+shift+Tab"], ControlMap.Plan(Ev("""[{"t":"key","k":"Tab","mods":["shift","ctrl"]}]"""), 100, 100)[0].Argv);
        Assert.Equal(["xdotool", "key", "--clearmodifiers", "--", "ctrl+a"], ControlMap.Plan(Ev("""[{"t":"char","c":"a","mods":["ctrl"]}]"""), 100, 100)[0].Argv);
        Assert.Equal("type", ControlMap.Plan(Ev("""[{"t":"char","c":"A","mods":["shift"]}]"""), 100, 100)[0].Kind);
        foreach (var bad in new[]
        {
            """[{"t":"key","k":"Super_L"}]""", """[{"t":"key","k":"a"}]""", """[{"t":"key","k":"BackSpace","mods":["ctrl","alt"]}]""", """[{"t":"key","k":"F2","mods":["ctrl","alt"]}]""",
            """[{"t":"key","k":"Return","mods":["super"]}]""", """[{"t":"key","k":"Return","mods":["meta"]}]""", """[{"t":"zap"}]""", """[{"t":"text","s":"a\u0007b"}]""", """[{"t":"char","c":"ab"}]""",
        })
            Assert.Throws<ValueError>(() => ControlMap.Plan(Ev(bad), 100, 100));
        Assert.Throws<ValueError>(() => ControlMap.Plan(new JsonArray(Enumerable.Range(0, ControlMap.MaxEvents + 1).Select(_ => (JsonNode)new JsonObject { ["t"] = "move", ["x"] = 0, ["y"] = 0 }).ToArray()), 10, 10));
    }

    [Fact]
    public async Task Typed_text_goes_to_stdin_only_and_is_never_stored()
    {
        await control.Start(5);
        await control.Input(Ev("""[{"t":"char","c":"p"}]"""));
        await control.Text(Secret, true);
        await control.Input(Ev("[{\"t\":\"text\",\"s\":\"" + Secret + "\"}]"));
        Assert.Contains(runner.Inputs, i => i.Stdin == Secret && i.Argv.Contains("--file") && i.Argv[^1] == "-");
        Assert.DoesNotContain(runner.Calls, c => c.Any(a => a.Contains(Secret)));
        Assert.DoesNotContain(runner.Inputs, i => i.Argv.Any(a => a.Contains(Secret)));
        foreach (var table in new[] { "web_audit", "desktop_log", "steam_log" })
        {
            if (Convert.ToInt64(rig.Memory.Sql.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE name=?", table)) == 0) continue;
            var rows = rig.Memory.Sql.Rows("SELECT * FROM " + table);
            Assert.DoesNotContain(rows, r => r.Keys.Any(k => r.Get(k)?.ToString()?.Contains(Secret) == true));
        }
        await control.End();
        Assert.DoesNotContain(rig.Memory.AuditRows(), r => r.Str("action").Contains(Secret));
        var last = rig.Memory.AuditRows().First().Str("action");
        Assert.Contains("ended", last);
        Assert.Contains("3 typed", last);
    }

    [Fact]
    public async Task Sessions_default_to_30_minutes_extend_and_stop_at_two_hours()
    {
        Assert.Contains("30 minutes", await control.Start());
        Assert.True(control.Active);
        Assert.Equal(1800, control.Remaining);
        await Assert.ThrowsAsync<ValueError>(() => control.Start());
        control.Extend(60);
        Assert.Equal(5400, control.Remaining);
        control.Extend(600);
        Assert.Equal(7200, control.Remaining);
        Assert.Throws<ValueError>(() => control.Extend(5));
        await control.End();
        Assert.False(control.Active);
        await control.Start(9999);
        Assert.Equal(7200, control.Remaining);
    }

    [Fact]
    public async Task A_session_expires_on_its_own_and_lets_go_of_every_button()
    {
        await control.Start(1);
        runner.Calls.Clear();
        now += 59;
        await control.Tick();
        Assert.True(control.Active);
        now += 2;
        Assert.False(control.Active);
        Assert.False(SteamGuard.ControlOn);
        await control.Tick();
        Assert.Contains(runner.Calls, c => c.SequenceEqual(["xdotool", "mouseup", "1"]));
        Assert.Contains(runner.Calls, c => c.SequenceEqual(["xdotool", "keyup", "ctrl", "alt", "shift"]));
        Assert.Contains("expired", rig.Memory.AuditRows().First().Str("action"));
        await Assert.ThrowsAsync<ValueError>(() => control.Input(Ev("""[{"t":"move","x":0,"y":0}]""")));
    }

    [Fact]
    public async Task Her_screen_tools_refuse_and_the_activity_stage_goes_blank_while_ned_is_in()
    {
        Assert.Null(await SteamGuard.Blocked());
        await control.Start(5);
        Assert.Equal(RemoteControl.Refusal, await SteamGuard.Blocked());
        Assert.Equal(RemoteControl.Refusal, await desktop.Look(owner));
        Assert.Equal(RemoteControl.Refusal, await desktop.Click(owner, 1, 1));
        Assert.Equal(RemoteControl.Refusal, await desktop.Type(owner, "x"));
        Assert.Equal(RemoteControl.Refusal, await desktop.Scroll(owner, "down"));
        Assert.Equal(RemoteControl.Refusal, await desktop.Open(owner, "browser"));
        Assert.True(SteamGuard.IsOpen);
        Assert.Contains("controlling your screen", RemoteControl.Note());
        Assert.Contains("ned is done", RemoteControl.Note());
        var mono = 0.0;
        var stage = new Stage(rig.Memory, () => Task.FromResult(new byte[] { 0xFF, 0xD8, 0xFF, 9 }), () => Task.FromResult<IReadOnlyList<string>>(["term.Term x"]), () => mono);
        rig.Memory.SetState(Stage.OwnerKey, "1");
        rig.Memory.SetState(Stage.LiveKey, "1");
        var (state, jpeg) = await stage.Frame();
        Assert.Equal("hidden", state);
        Assert.Null(jpeg);
        await control.End();
        Assert.Equal("", RemoteControl.Note());
        Assert.Null(await SteamGuard.Blocked());
    }

    [Fact]
    public async Task The_play_loop_pauses_for_control_then_carries_on()
    {
        var acts = 0;
        var paused = 4;
        var session = new GameSession("win");
        var deps = new GameDeps
        {
            Look = () => Task.FromResult("scene"),
            Think = (_, _) => Task.FromResult("""{"actions":[{"do":"key","key":"w"}]}"""),
            Act = _ =>
            {
                acts++;
                session.Cancel("done");
                return Task.CompletedTask;
            },
            Reason = () => Task.FromResult<string?>(null),
            Now = () => 0,
            Sleep = _ => Task.CompletedTask,
            Paused = () => paused-- > 0,
        };
        var result = await session.Run(5, deps);
        Assert.Equal("done", result.Reason);
        Assert.Equal(1, acts);
        Assert.Equal(-1, paused);
    }

    [Fact]
    public async Task Starting_control_stops_a_running_session_and_new_ones_refuse()
    {
        var steam = new Steam(rig.Memory, rig.Platform, desktop, new FakeHost(), new FakeStore(), new SteamPaths(Path.Join(tmp, "s"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance")), _ => 1L << 40, _ => Task.CompletedTask) { Tools = rig.Tools };
        await control.Start(5);
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, "x"));
        Assert.Equal(RemoteControl.Refusal, err.PyStr);
        Steam.Instance = null;
    }

    [Fact]
    public async Task The_kill_switch_ends_the_session_and_blocks_new_ones_until_turned_back_on()
    {
        await control.Start(5);
        Assert.Contains("switched off", await control.Command(true, "off"));
        Assert.False(control.Active);
        var err = await Assert.ThrowsAsync<ValueError>(() => control.Start());
        Assert.Contains("switched off", err.PyStr);
        Assert.Equal("owner only sorry", await control.Command(false, "on"));
        Assert.Contains("allowed again", await control.Command(true, "on"));
        await control.Start(5);
        Assert.Contains("control is on", await control.Command(true, "status"));
        await control.Command(true, "end");
        Assert.False(control.Active);
    }

    [Fact]
    public async Task Frames_are_cached_for_a_moment_and_only_served_while_active()
    {
        var grabs = 0;
        control.Grab = () =>
        {
            grabs++;
            return Task.FromResult(new byte[] { 0xFF, 0xD8, 0xFF, (byte)grabs });
        };
        await Assert.ThrowsAsync<ValueError>(() => control.Frame());
        await control.Start(5);
        await control.Frame();
        await control.Frame();
        Assert.Equal(1, grabs);
        now += 1;
        await control.Frame();
        Assert.Equal(2, grabs);
    }

    [Fact]
    public async Task Routes_need_the_key_and_csrf_and_do_not_audit_every_mouse_move()
    {
        using var t = Build(rig.Memory);
        var bad = Run(t.D, async c => (await c.Get("/cinder/api/control/frame")).Status);
        Assert.Equal(401, bad);
        var results = Run(t.D, async c =>
        {
            var noCsrf = await c.Post("/cinder/api/control/start", new Row(), new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1" });
            var before = await Post(c, t.D, "/api/control/input", new Row { ["events"] = new List<object>() });
            var start = await Post(c, t.D, "/api/control/start", new Row { ["minutes"] = 10 });
            var frame = await c.Get("/cinder/api/control/frame", DashKit.K);
            var input = await Post(c, t.D, "/api/control/input", new Row { ["events"] = new List<object> { new Row { ["t"] = "move", ["x"] = 0.5, ["y"] = 0.5 } } });
            var badKey = await Post(c, t.D, "/api/control/input", new Row { ["events"] = new List<object> { new Row { ["t"] = "key", ["k"] = "Super_L" } } });
            var text = await Post(c, t.D, "/api/control/text", new Row { ["text"] = Secret });
            var killed = await Post(c, t.D, "/api/control/kill", new Row());
            var after = await c.Get("/cinder/api/control/frame", DashKit.K);
            return string.Join(",", noCsrf.Status, before.Status, start.Status, frame.Status, frame.Header("X-Screen"), input.Status, badKey.Status, text.Status, killed.Status, after.Status);
        });
        Assert.Equal("403,400,200,200,1920x1080,200,400,200,200,409", results);
        Assert.False(RemoteControl.Instance!.Enabled);
        var audit = rig.Memory.AuditRows().Select(r => r.Str("action")).ToList();
        Assert.Equal(2, audit.Count(a => a == "/api/control/input"));
        Assert.DoesNotContain(audit, a => a == "/api/control/text");
        Assert.Contains(audit, a => a.StartsWith("control started"));
        Assert.Contains(audit, a => a.Contains("killed"));
        Assert.DoesNotContain(audit, a => a.Contains(Secret));
    }
}
