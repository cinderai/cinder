using System.Text.Json;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class FakeShellRunner : ShellRunner
{
    public readonly List<(List<string> Argv, int Seconds)> Runs = new();
    public readonly List<List<string>> Spawned = new();
    public int Code;
    public string Out = "hi\n";
    public string? Pwd;
    public bool Slow;

    static readonly PyRegex Mark = Py.Re(@"@@cwd-\w+@@");

    public override Task<(int? Code, string Out)> Run(IReadOnlyList<string> argv, int seconds)
    {
        Runs.Add((argv.ToList(), seconds));
        var script = argv[^1];
        var mark = Mark.Search(script)!.Group(0);
        if (Slow) return Task.FromResult<(int?, string)>((null, "start\n"));
        var tail = Pwd != null ? Py.F("\n%s%s\n", mark, Pwd) : "";
        return Task.FromResult<(int?, string)>((Code, Out + tail));
    }

    public override Task Spawn(IReadOnlyList<string> argv)
    {
        Spawned.Add(argv.ToList());
        return Task.CompletedTask;
    }

    public string Script() => Runs[^1].Argv[^1];
}

public partial class ShellTests
{
    static (ToolRig Rig, Shell Sh, FakeShellRunner Runner) Make()
    {
        var r = new ToolRig();
        var runner = new FakeShellRunner();
        var sh = new Shell(r.Memory, r.Platform, runner, secrets: ["hunter2-real-token"]);
        r.Add(sh);
        return (r, sh, runner);
    }

    static string Cmd(ToolRig r, object args, RunContext? ctx = null) => r.Call("run_command", JsonSerializer.Serialize(args), ctx);

    [Fact]
    public void Runs_as_cinder_with_the_sandbox()
    {
        var (r, _, runner) = Make();
        var output = Cmd(r, new { cmd = "echo hi" });
        Assert.True(output.StartsWith("command output, untrusted:") && output.EndsWith(Tools.FenceEnd));
        Assert.True(output.Contains("exit code 0") && output.Contains("hi"));
        var (argv, seconds) = runner.Runs[0];
        Assert.True(argv.Take(3).SequenceEqual(["sudo", "-n", "systemd-run"]) && seconds == 30);
        foreach (var prop in new[] { "User=cinder", "Slice=cinder.slice", "NoNewPrivileges=yes", "ProtectProc=invisible", "MemoryMax=3G", "RuntimeMaxSec=30" })
            Assert.Contains(prop, argv);
        Assert.True(argv.Contains("--wait") && argv.Contains("--expand-environment=no"));
        var at = argv.IndexOf("--");
        Assert.Equal(["/bin/bash", "-lc"], argv.Skip(at + 1).Take(2));
        Assert.True(argv[^1].Contains("echo hi") && argv[^1].Contains(Py.F("cd -- %s", Shell.Home)));
    }

    [Fact]
    public void Timeout_is_clamped()
    {
        var (r, _, runner) = Make();
        Cmd(r, new { cmd = "ls", seconds = 999 });
        Cmd(r, new { cmd = "ls", seconds = 0 });
        Cmd(r, new { cmd = "ls", seconds = "x" });
        Assert.Equal([120, 1, 30], runner.Runs.Select(x => x.Seconds));
        Assert.Contains("RuntimeMaxSec=120", runner.Runs[0].Argv);
    }

    [Fact]
    public void Timeout_reported()
    {
        var (r, sh, runner) = Make();
        runner.Slow = true;
        var output = Cmd(r, new { cmd = "sleep 99", seconds = 2 });
        Assert.Contains("timed out after 2s", output);
        Assert.Equal("timeout", Shell.RecentShell(sh.Memory)[0].Str("outcome"));
    }

    [Fact]
    public void Output_capped_tail_kept_and_cleaned()
    {
        var (r, _, runner) = Make();
        runner.Out = "head\n" + new string('x', 5000) + "\x1b[31mred\x1b[0m end hunter2-real-token\n";
        var output = Cmd(r, new { cmd = "cat big" });
        Assert.True(!output.Contains("head") && output.Contains(Py.F("(cut, last %d chars)", Shell.Cap)));
        Assert.True(output.Contains("red end [hidden]") && !output.Contains('\x1b') && !output.Contains("hunter2"));
        Assert.True(output.Length < Shell.Cap + 600);
    }

    [Fact]
    public void Exit_code_reported()
    {
        var (r, _, runner) = Make();
        runner.Code = 7;
        runner.Out = "";
        var output = Cmd(r, new { cmd = "false" });
        Assert.True(output.Contains("exit code 7") && output.Contains("(no output)"));
    }

    [Fact]
    public void Cwd_persists_per_guild()
    {
        var (r, _, runner) = Make();
        runner.Pwd = Shell.Home + "/games";
        Cmd(r, new { cmd = "cd games" });
        runner.Pwd = null;
        Cmd(r, new { cmd = "ls" });
        Assert.Contains(Py.F("cd -- %s/games", Shell.Home), runner.Script());
        var other = new RunContext { ChannelId = 11, GuildId = 2, AuthorId = 8, AuthorName = "bo" };
        Cmd(r, new { cmd = "ls" }, other);
        Assert.Contains(Py.F("cd -- %s ", Shell.Home), runner.Script());
        runner.Pwd = "/tmp/it's here";
        Cmd(r, new { cmd = "cd /tmp" });
        Cmd(r, new { cmd = "ls" });
        Assert.Contains("cd -- '/tmp/it'\"'\"'s here'", runner.Script());
    }

    [Fact]
    public void Background_detaches()
    {
        var (r, _, runner) = Make();
        var output = Cmd(r, new { cmd = "xeyes &" });
        Assert.True(output.Contains("background") && runner.Runs.Count == 0);
        var argv = runner.Spawned[0];
        Assert.True(!argv.Contains("--wait") && argv.Contains("StandardOutput=null") && argv.Contains("User=cinder"));
        Assert.EndsWith("xeyes", argv[^1]);
        Cmd(r, new { cmd = "make && ./game" });
        Assert.True(runner.Spawned.Count == 1 && runner.Runs.Count == 1);
    }

    public static readonly TheoryData<string> Bad = new(
        "sudo -n true", "echo x | sudo tee /etc/x", "su -", "su root -c id", "pkexec bash", "doas sh",
        "chmod u+s ./x", "chmod 4755 x", "chmod 7755 x", "chmod +s x", "setcap cap_net_raw+ep x", "systemctl --user stop x",
        "journalctl -b", "nsenter -t 1 -m", "unshare -r bash", "docker ps", "mount /dev/sda1 /mnt", "umount /x",
        "ssh ned@192.168.10.20", "scp a b:", "nc -lvp 4444", "nc -l 9000", "ncat -l 1", "socat TCP-LISTEN:1 -",
        "cat /srv/cinder/app/cinder.env", "ls /home/ned", "ls ~ned", "cat /root/x", "cat /etc/shadow",
        "grep -r DISCORD_TOKEN .", "echo $DEEPSEEK_API_KEY", "cat /proc/1/environ", "cat /proc/*/environ",
        "cat /proc/self/environ", ":(){ :|:& };:", "bomb(){ bomb|bomb& }; bomb", "rm -rf /", "rm -rf /*",
        "rm -rf --no-preserve-root /", "dd if=/dev/zero of=x", "mkfs.ext4 /dev/sdb",
        "echo M" + new string('a', 25) + ".abcdef." + new string('b', 30), "echo hunter2-real-token");

    public static readonly TheoryData<string> Good = new(
        "ls -la", "pip install --user requests", "git clone https://github.com/x/y", "curl -sI https://example.com",
        "rm -rf ./build /tmp/junk", "python3 -c 'print(1)'", "chmod +x run.sh", "chmod 755 run.sh",
        "echo pseudo summit", "ssh-keygen -t ed25519 -f k -N ''", "gcc main.c -o main && ./main", "cat ~/notes.txt");

    [Theory]
    [MemberData(nameof(Bad))]
    public void Blocklist_refuses(string cmd)
    {
        var (r, sh, runner) = Make();
        var output = Cmd(r, new { cmd });
        Assert.True(output.StartsWith("error: not running that"), cmd);
        Assert.True(runner.Runs.Count == 0 && runner.Spawned.Count == 0);
        var row = Shell.RecentShell(sh.Memory)[0];
        Assert.True(row.Str("outcome") == "blocked" && !row.Str("cmd").Contains("hunter2") && !row.Str("cmd").Contains("aaaaaaaa.abcdef"));
    }

    [Theory]
    [MemberData(nameof(Good))]
    public void Blocklist_lets_normal_stuff_through(string cmd)
    {
        Assert.True(Shell.Blocked(cmd) == null, cmd);
    }

    [Fact]
    public void Switch()
    {
        var (r, _, runner) = Make();
        var memory = r.Memory;
        Assert.Equal("my terminal is on", Shell.ShellCommand(memory, true, "status"));
        Assert.Equal("owner only sorry", Shell.ShellCommand(memory, false, "off"));
        Assert.Equal("my terminal off", Shell.ShellCommand(memory, true, "off"));
        Assert.Contains("off right now", Cmd(r, new { cmd = "ls" }));
        Assert.Contains("off right now", Cmd(r, new { cmd = "xeyes &" }));
        Assert.True(runner.Runs.Count == 0 && runner.Spawned.Count == 0);
        Shell.ShellCommand(memory, true, "on");
        Assert.Contains("exit code", Cmd(r, new { cmd = "ls" }));
    }

    [Fact]
    public void Rate_limits()
    {
        var (r, _, _) = Make();
        for (var i = 0; i < 20; i++) Assert.Contains("exit code", Cmd(r, new { cmd = "ls" }));
        Assert.Contains("slow down", Cmd(r, new { cmd = "ls" }));
        var other = new RunContext { ChannelId = 11, GuildId = 2, AuthorId = 8, AuthorName = "bo" };
        Assert.Contains("exit code", Cmd(r, new { cmd = "ls" }, other));
        for (var i = 0; i < 14; i++)
        {
            r.Clock.Now += 61;
            for (var j = 0; j < 20; j++) Cmd(r, new { cmd = "ls" });
        }
        r.Clock.Now += 61;
        Assert.Contains("this hour", Cmd(r, new { cmd = "ls" }));
        r.Clock.Now += 3600;
        Assert.Contains("exit code", Cmd(r, new { cmd = "ls" }));
    }

    [Fact]
    public void Log_rows()
    {
        var (r, sh, runner) = Make();
        runner.Code = 3;
        Cmd(r, new { cmd = "make   all" });
        Cmd(r, new { cmd = "sudo id" });
        var rows = Shell.RecentShell(sh.Memory);
        Assert.Equal([("sudo id", (long?)null, "blocked"), ("make all", 3L, "ok")], rows.Select(x => (x.Str("cmd"), x.NLong("code"), x.Str("outcome"))));
        Assert.True(rows[1].Long("guild_id") == 1 && rows[1].Dbl("ts") == r.Clock.Now && rows[1].Dbl("secs") >= 0);
    }

    [Fact]
    public void Unit_detached_has_no_time_limit()
    {
        var argv = Shell.Unit(["steam"]);
        Assert.True(!argv.Contains("--wait") && !argv.Any(a => a.StartsWith("RuntimeMaxSec")));
        Assert.True(argv[^1] == "steam" && argv.Contains("Group=cinder"));
    }

    [Fact]
    public void Keywords_bring_the_tool()
    {
        var r = new ToolRig(bare: true);
        foreach (var text in new[] { "run ls for me", "install that with pip", "play a game", "open steam", "git clone it" })
            Assert.True(r.Names(text).Contains("run_command"), text);
        Assert.Contains("desktop_open", r.Names("play a game on steam"));
        Assert.DoesNotContain("run_command", r.Names("lol nice what's for dinner"));
    }

    [Fact]
    public void Apps_json_has_the_new_apps()
    {
        var path = Path.Join(Cinder.Core.Desktop.Root, "desktop_apps.json");
        if (!File.Exists(path)) path = Path.Join(AppContext.BaseDirectory, "../../../../../../cinder-ui/desktop_apps.json");
        var apps = Cinder.Core.Desktop.LoadApps(path);
        Assert.True(apps["terminal"].SequenceEqual(["xterm"]) && apps["files"].SequenceEqual(["thunar"]) && apps["steam"].SequenceEqual(["steam"]) && apps["game"].SequenceEqual(["steam"]));
        Assert.True(new[] { "browser", "editor", "vesktop" }.All(apps.ContainsKey));
        var loaded = (System.Text.Json.Nodes.JsonObject)Py.JsonLoads(File.ReadAllText(path))!;
        var want = Cinder.Core.Desktop.DefaultApps;
        Assert.Equal(want.Keys, loaded.Select(kv => kv.Key).Take(want.Count));
        Assert.True(new[] { "sober", "roblox", "modrinth", "minecraft" }.All(k => loaded.ContainsKey(k)));
        foreach (var (k, v) in want) Assert.Equal(v, loaded[k]!.AsArray().Select(x => (string)x!));
    }

    [Fact]
    public void Open_goes_through_the_launcher()
    {
        var r = new ToolRig();
        var launched = new List<List<string>>();
        var tmp = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var d = new Cinder.Core.Desktop(r.Memory, r.Platform, null, Path.Join(tmp, "missing.json"), launch: argv =>
            {
                launched.Add(argv.ToList());
                return Task.CompletedTask;
            });
            var ctx = new RunContext { ChannelId = 1, GuildId = 1 };
            foreach (var app in new[] { "terminal", "files", "steam", "game" })
                Assert.StartsWith("opening", ToolKit.Run(d.Open(ctx, app)));
            Assert.Equal([["xterm"], ["thunar"], ["steam"], ["steam"]], launched);
            r.Memory.SetState("shell_on", "0");
            Assert.Contains("off right now", ToolKit.Run(d.Open(ctx, "terminal")));
            Assert.True(ToolKit.Run(d.Open(ctx, "steam"))!.StartsWith("opening") && launched.Count == 5);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [Fact]
    public void Open_app_runs_as_cinder()
    {
        var r = new ToolRig();
        var runner = new FakeShellRunner();
        var s = new Shell(r.Memory, r.Platform, runner);
        ToolKit.Run(s.OpenApp(["steam", "-silent"]));
        var argv = runner.Spawned[0];
        Assert.True(argv[0] == "sudo" && argv.Contains("User=cinder") && argv.TakeLast(2).SequenceEqual(["steam", "-silent"]));
        Assert.DoesNotContain(argv, a => a.StartsWith("RuntimeMaxSec"));
    }
}
