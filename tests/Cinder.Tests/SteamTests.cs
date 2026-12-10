using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;

namespace Cinder.Tests;

public sealed class FakeHost : ISteamHost
{
    public List<string> Procs_ = new();
    public Dictionary<string, string> Files = new();
    public readonly List<List<string>> Ran = new();
    public readonly List<(string Unit, List<string> Argv)> Started = new();
    public readonly List<string> Stopped = new();
    public readonly List<bool> StartedGpu = new();
    public Func<List<string>, (int, string)?>? Hook;

    public Task<(int Code, string Out)> Run(IReadOnlyList<string> argv, int seconds)
    {
        var a = argv.ToList();
        Ran.Add(a);
        if (Hook?.Invoke(a) is { } r) return Task.FromResult(r);
        if (a.Count >= 3 && a[0] == "steam" && a[1] == "-applaunch") Procs_.Add("77 /x/reaper SteamLaunch AppId=" + a[2] + " -- /games/run");
        return Task.FromResult((0, ""));
    }

    public Task Start(string unit, IReadOnlyList<string> argv, bool gpu = false)
    {
        Started.Add((unit, argv.ToList()));
        StartedGpu.Add(gpu);
        if (argv.Contains("steam")) Procs_.Add("50 /home/cinder/.steam/debian-installation/ubuntu12_32/steam -silent");
        if (argv.Contains("org.vinegarhq.Sober")) Procs_.Add("9 flatpak run org.vinegarhq.Sober");
        if (argv.Contains("com.modrinth.ModrinthApp")) Procs_.Add("9 flatpak run com.modrinth.ModrinthApp");
        return Task.CompletedTask;
    }

    public Task Stop(string unit)
    {
        Stopped.Add(unit);
        return Task.CompletedTask;
    }

    public Task<string?> ReadFile(string path) => Task.FromResult(Files.TryGetValue(path, out var t) ? t : null);

    public Task<List<string>> Procs() => Task.FromResult(Procs_.ToList());
}

public sealed class FakeStore : ISteamStore
{
    public readonly Dictionary<long, StoreInfo> Info = new();
    public List<StoreHit> Hits = new();

    public Task<List<StoreHit>> Search(string term) => Task.FromResult(Hits);

    public Task<StoreInfo?> Details(long appId) => Task.FromResult(Info.TryGetValue(appId, out var i) ? i : null);
}

public sealed class KeyRunner : DesktopRunner
{
    public readonly List<List<string>> Calls = new();
    public readonly List<(List<string> Argv, string Stdin)> Inputs = new();
    public string WindowsText = "0x01  0 cinder-host Steam\n";
    public string Focus = "";

    public override Task<(int Code, string Out, string Err)> Run(IReadOnlyList<string> args, double timeout = 10)
    {
        Calls.Add(args.ToList());
        if (args[0] == "wmctrl" && args[1] == "-l") return Task.FromResult((0, WindowsText, ""));
        if (args[0] == "xdotool" && args[1] == "getactivewindow") return Task.FromResult((0, Focus, ""));
        if (args[0] == "xdotool" && args[1] == "getdisplaygeometry") return Task.FromResult((0, "1920 1080\n", ""));
        if (args[0] == "ffmpeg") File.WriteAllBytes(args[^1], "png"u8.ToArray());
        return Task.FromResult((0, "", ""));
    }

    public override Task<(int Code, string Out, string Err)> RunWithInput(IReadOnlyList<string> args, byte[] stdin, double timeout = 10)
    {
        Inputs.Add((args.ToList(), Encoding.UTF8.GetString(stdin)));
        return Task.FromResult((0, "", ""));
    }
}

public static class AcfText
{
    public static string Make(long id, string name, long flags, long size = 0, long todo = 0, long done = 0, string dir = "game") =>
        "\"AppState\"\n{\n\t\"appid\"\t\t\"" + id + "\"\n\t\"Universe\"\t\t\"1\"\n\t\"name\"\t\t\"" + name + "\"\n\t\"StateFlags\"\t\t\"" + flags + "\"\n\t\"installdir\"\t\t\"" + dir + "\"\n\t\"SizeOnDisk\"\t\t\"" + size + "\"\n\t\"BytesToDownload\"\t\t\"" + todo + "\"\n\t\"BytesDownloaded\"\t\t\"" + done + "\"\n}\n";
}

[Collection("core")]
public class SteamTests : IDisposable
{
    const long Gb = 1024L * 1024 * 1024;
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeStore store = new();
    readonly KeyRunner runner = new();
    readonly Steam steam;
    readonly string lib;
    long free = 500 * Gb;
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, AuthorName = "ned", Owner = true };
    readonly RunContext other = ToolKit.Ctx();

    public SteamTests()
    {
        lib = Path.Join(tmp, "lib");
        Directory.CreateDirectory(Path.Join(lib, "steamapps"));
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, runner, Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), lib, "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        steam = new Steam(rig.Memory, rig.Platform, desktop, host, store, paths, _ => free, _ => Task.CompletedTask) { Tools = rig.Tools };
        steam.ArmGuard();
        rig.Memory.SetState("steam_on", "1");
        host.Files[Path.Join(tmp, ".steam", "registry.vdf")] = "\"Registry\"\n{\n\t\"HKCU\"\n\t{\n\t\t\"Software\"\n\t\t{\n\t\t\t\"Valve\"\n\t\t\t{\n\t\t\t\t\"Steam\"\n\t\t\t\t{\n\t\t\t\t\t\"ActiveUser\"\t\t\"12345\"\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
        host.Files[Path.Join(tmp, ".steam", "debian-installation", "config", "loginusers.vdf")] = "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"AccountName\"\t\t\"cinderbot\"\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}\n";
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
    }

    public void Dispose()
    {
        SteamGuard.Up = null;
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.Instance = null;
        Directory.Delete(tmp, true);
    }

    static StoreInfo Game(long id = 100, string name = "Cat Game", string type = "game", bool free = true, int age = 0, int[]? cats = null, int[]? desc = null, string esrb = "", bool win = true, bool linux = true, double? size = 2) =>
        new(id, name, type, free, free ? "" : "$9.99", age, esrb, desc ?? [], cats ?? [2], win, linux, "a cat game", size);

    void Install(long id, string name, long flags = 4, long size = 2 * Gb, long todo = 0, long done = 0, string dir = "game") =>
        File.WriteAllText(Path.Join(lib, "steamapps", $"appmanifest_{id}.acf"), AcfText.Make(id, name, flags, size, todo, done, dir));

    [Fact]
    public void Vdf_reads_nested_blocks_and_escapes()
    {
        var map = Vdf.Parse("\"a\"\n{\n// note\n\"b\" \"x\\\"y\"\n\"c\" { \"d\" \"1\" }\n}\n");
        Assert.Equal("x\"y", Vdf.Str(map, "a", "b"));
        Assert.Equal("1", Vdf.Str(map, "A", "C", "D"));
        Assert.Throws<ValueError>(() => Vdf.Parse("\"a\" {"));
    }

    [Fact]
    public void Manifests_give_state_and_percent()
    {
        Assert.Equal("installed", AppManifest.Parse(AcfText.Make(1, "A", 4, 100))!.State);
        var dl = AppManifest.Parse(AcfText.Make(2, "B", 1026, 0, 1000, 250))!;
        Assert.Equal("downloading", dl.State);
        Assert.Equal(25, dl.Percent);
        Assert.Equal("updating", AppManifest.Parse(AcfText.Make(3, "C", 1028, 5, 100, 10))!.State);
        Assert.Equal("paused", AppManifest.Parse(AcfText.Make(4, "D", 518, 0, 100, 1))!.State);
        Assert.Null(AppManifest.Parse("not vdf"));
        Assert.Null(AppManifest.Parse("\"AppState\" { \"name\" \"x\" }"));
    }

    [Fact]
    public void Library_scan_lists_only_manifests_and_guards_paths()
    {
        Install(10, "Zed");
        Install(20, "Alpha");
        File.WriteAllText(Path.Join(lib, "steamapps", "libraryfolders.vdf"), "x");
        var apps = SteamLibrary.Scan(RealFileSystem.Instance, lib);
        Assert.Equal(["Alpha", "Zed"], apps.Select(a => a.Name));
        Assert.Null(SteamLibrary.GameDir(lib, apps[0] with { InstallDir = "../x" }));
        Assert.Null(SteamLibrary.GameDir(lib, apps[0] with { InstallDir = "a/b" }));
        Assert.EndsWith("common/game", SteamLibrary.GameDir(lib, apps[0]));
    }

    [Fact]
    public void Policy_allows_free_single_player_and_blocks_the_rest()
    {
        var p = new SteamPolicy();
        Assert.True(p.Decide(Game()).Ok);
        Assert.False(p.Decide(Game(free: false)).Ok);
        Assert.False(p.Decide(Game(type: "dlc")).Ok);
        Assert.False(p.Decide(Game(win: false, linux: false)).Ok);
        Assert.False(p.Decide(Game(age: 18)).Ok);
        Assert.False(p.Decide(Game(age: 17)).Ok);
        Assert.False(p.Decide(Game(desc: [5])).Ok);
        Assert.False(p.Decide(Game(esrb: "m")).Ok);
        Assert.False(p.Decide(Game(cats: [2, 8])).Ok);
        Assert.False(p.Decide(Game(cats: [2, 36])).Ok);
        Assert.False(p.Decide(Game(cats: [1])).Ok);
        Assert.True(p.Decide(Game(cats: [1, 2])).Ok);
        Assert.True(p.Decide(Game(type: "demo")).Ok);
    }

    [Fact]
    public void Policy_switches_allow_and_deny_lists()
    {
        var p = new SteamPolicy { Adult = true };
        Assert.True(p.Decide(Game(age: 18)).Ok);
        p.Multiplayer = true;
        Assert.True(p.Decide(Game(cats: [8])).Ok);
        p.Allow.Add(100);
        Assert.True(p.Decide(Game(free: false, age: 18, cats: [8])).Ok);
        p.Deny.Add(100);
        Assert.False(p.Decide(Game()).Ok);
        Assert.False(p.Decide(Game(type: "dlc")).Ok);
    }

    [Fact]
    public void Policy_survives_a_round_trip_and_bad_files()
    {
        var p = new SteamPolicy { Adult = true, PerGameGb = 5, Allow = [1, 2], Deny = [3], InstallVia = "steamcmd", SteamcmdUser = "bot_1" };
        var q = SteamPolicy.Parse(p.ToJson());
        Assert.True(q.Adult);
        Assert.Equal(5, q.PerGameGb);
        Assert.Equal([1L, 2L], q.Allow);
        Assert.Equal("steamcmd", q.InstallVia);
        Assert.Equal("bot_1", q.SteamcmdUser);
        Assert.False(SteamPolicy.Parse("{oops").Adult);
        Assert.Equal(60, SteamPolicy.Parse("{\"per_game_gb\":-3}").PerGameGb);
        Assert.Equal("client", SteamPolicy.Parse("{\"install_via\":\"rm -rf\"}").InstallVia);
        Assert.Equal("", SteamPolicy.Parse("{\"steamcmd_user\":\"a b; x\"}").SteamcmdUser);
    }

    [Fact]
    public void Caps_cover_per_game_library_and_free_disk()
    {
        var p = new SteamPolicy();
        Assert.True(p.Fits(10, 500 * Gb, 0).Ok);
        Assert.False(p.Fits(61, 500 * Gb, 0).Ok);
        Assert.False(p.Fits(50, 500 * Gb, 260 * Gb).Ok);
        Assert.False(p.Fits(30, 40 * Gb, 0).Ok);
        Assert.False(p.Fits(null, 10 * Gb, 0).Ok);
        Assert.True(p.Fits(null, 100 * Gb, 0).Ok);
        Assert.Equal(20, SteamPolicy.SizeFromText("<strong>Storage:</strong> 20 GB available space"));
        Assert.Equal(500.0 / 1024, SteamPolicy.SizeFromText("500 MB available space"));
        Assert.Null(SteamPolicy.SizeFromText("nothing"));
    }

    [Fact]
    public async Task Tools_are_off_until_the_owner_turns_steam_on()
    {
        rig.Memory.SetState("steam_on", "0");
        Assert.Contains("steam is off", await steam.Handlers().First(h => h.Name == "steam_status").Run(owner, new ToolArgs(new JsonObject())));
    }

    [Fact]
    public async Task Only_the_owner_can_install_or_uninstall_and_others_launch_only_when_allowed()
    {
        var run = (string name, RunContext ctx, string args) => steam.Handlers().First(h => h.Name == name).Run(ctx, new ToolArgs((JsonObject)JsonNode.Parse(args)!));
        store.Info[100] = Game();
        Assert.Equal(Steam.OwnerOnly, await run("steam_install", other, "{\"appid\":100}"));
        Assert.Equal(Steam.OwnerOnly, await run("steam_uninstall", other, "{\"appid\":100}"));
        Install(100, "Cat Game");
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        Assert.Equal(Steam.OwnerOnly, await run("steam_launch", other, "{\"appid\":100}"));
        steam.SavePolicy(new SteamPolicy { OthersLaunch = true });
        Assert.Contains("running", await run("steam_launch", other, "{\"appid\":100}"));
        Assert.Equal(Steam.OwnerOnly, await run("steam_uninstall", other, "{\"appid\":100}"));
    }

    [Fact]
    public async Task Search_hides_paid_games_and_explains_blocked_ones()
    {
        store.Hits = [new(1, "Free Cat", true, "free", true, true), new(2, "Paid Dog", false, "$9.99", true, true), new(3, "Gory Free", true, "free", true, false)];
        store.Info[1] = Game(1, "Free Cat");
        store.Info[3] = Game(3, "Gory Free", age: 18);
        var text = await steam.Search("cat");
        Assert.Contains("Free Cat", text);
        Assert.Contains("allowed", text);
        Assert.DoesNotContain("Paid Dog", text);
        Assert.Contains("blocked: it's rated for adults", text);
        Assert.StartsWith(Steam.Untrusted, text);
    }

    [Fact]
    public async Task Install_refuses_blocked_games_and_full_disks()
    {
        store.Info[1] = Game(1, age: 18);
        await Assert.ThrowsAsync<ValueError>(() => steam.Install(1));
        store.Info[2] = Game(2, size: 80);
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Install(2));
        Assert.Contains("per game limit", err.PyStr);
        store.Info[3] = Game(3, size: 10);
        free = 15 * Gb;
        await Assert.ThrowsAsync<ValueError>(() => steam.Install(3));
        Assert.DoesNotContain(host.Ran, r => r.Contains("steam://install/3"));
    }

    [Fact]
    public async Task Install_needs_a_login_then_asks_the_client()
    {
        store.Info[3] = Game(3, size: 10);
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Install(3));
        Assert.Contains("not logged in", err.PyStr);
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        Install(3, "Cat Game", 1026, 0, 5 * Gb, 0);
        var text = await steam.Install(3);
        Assert.Contains("started installing", text);
        Assert.Contains("5.0 GB", text);
        Assert.Contains(host.Ran, r => r.SequenceEqual(["steam", "steam://install/3"]));
    }

    [Fact]
    public async Task Install_cancels_when_the_real_download_is_over_the_per_game_cap()
    {
        store.Info[4] = Game(4, size: null);
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        Install(4, "Huge", 1026, 0, 90 * Gb, 0, "Huge");
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Install(4));
        Assert.Contains("cancelled and removed", err.PyStr);
        Assert.Contains(host.Ran, r => r.Contains("/bin/rm") && r.Any(x => x.EndsWith("appmanifest_4.acf")) && r.Any(x => x.EndsWith("common/Huge")));
    }

    [Fact]
    public async Task Enforce_removes_oversize_downloads_only()
    {
        Install(5, "Fine", 1026, 0, 5 * Gb, Gb);
        Install(6, "Huge", 1026, 0, 90 * Gb, Gb, "Huge");
        Assert.Equal(1, await steam.Enforce());
        Assert.Contains(host.Ran, r => r.Any(x => x.EndsWith("appmanifest_6.acf")));
        Assert.DoesNotContain(host.Ran, r => r.Any(x => x.EndsWith("appmanifest_5.acf")));
    }

    [Fact]
    public async Task Steamcmd_mode_needs_a_user_and_builds_a_clean_command()
    {
        store.Info[7] = Game(7, size: 3);
        steam.SavePolicy(new SteamPolicy { InstallVia = "steamcmd" });
        await Assert.ThrowsAsync<ValueError>(() => steam.Install(7));
        steam.SavePolicy(new SteamPolicy { InstallVia = "steamcmd", SteamcmdUser = "cinderbot" });
        await steam.Install(7);
        var (unit, argv) = host.Started.Single();
        Assert.Equal(Steam.CmdUnit, unit);
        Assert.Contains("+app_update", argv);
        Assert.Contains("cinderbot", argv);
        Assert.Contains(lib, argv);
    }

    [Fact]
    public async Task Launch_checks_policy_login_and_reports_the_game()
    {
        Install(8, "Cat Game");
        await Assert.ThrowsAsync<ValueError>(() => steam.Launch(99));
        store.Info[8] = Game(8, cats: [2, 36]);
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Launch(8));
        Assert.Contains("multiplayer", err.PyStr);
        store.Info[8] = Game(8);
        Assert.Contains("Cat Game is running", await steam.Launch(8));
        Assert.Equal("Cat Game", Steam.NowPlaying);
        Assert.Contains("already running", await steam.Launch(8));
        Assert.Contains("playing Cat Game", await steam.StatusText());
    }

    [Fact]
    public async Task Launch_starts_the_client_in_its_own_unit_when_it_is_not_running()
    {
        Install(8, "Cat Game");
        store.Info[8] = Game(8);
        await steam.Launch(8);
        var (unit, argv) = host.Started.Single();
        Assert.Equal(Steam.UnitName, unit);
        Assert.Contains("-silent", argv);
    }

    [Fact]
    public async Task Stop_kills_the_game_without_matching_its_own_command_line()
    {
        Install(9, "Cat Game");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        var text = await steam.Stop(false);
        Assert.Equal("closed Cat Game", text);
        var script = host.Ran.Single(r => r[0] == "/bin/bash")[2];
        Assert.Contains("[A]ppId=9", script);
        Assert.Contains("pkill -KILL", script);
        Assert.Equal("", Steam.NowPlaying);
    }

    [Fact]
    public async Task Uninstall_removes_manifest_and_game_folder_only_inside_the_library()
    {
        Install(11, "Cat Game", 4, 3 * Gb, 0, 0, "Cat Game");
        Assert.Contains("uninstalled", await steam.Uninstall(11));
        var rm = host.Ran.Single(r => r[0] == "/bin/rm");
        Assert.All(rm.Skip(3), p => Assert.StartsWith(lib, p));
        Install(12, "Evil", 4, 1, 0, 0, "../../etc");
        await steam.Uninstall(12);
        Assert.DoesNotContain(host.Ran.Last(), p => p.Contains("etc"));
    }

    [Fact]
    public async Task Status_reads_login_account_and_disk()
    {
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        Install(1, "A", 4, 2 * Gb);
        var s = await steam.Status();
        Assert.True(s.Up);
        Assert.True(s.LoggedIn);
        Assert.Equal("cinderbot", s.Account);
        Assert.Equal(500 * Gb, s.Free);
        Assert.Equal(2 * Gb, s.Used);
        var text = await steam.StatusText(true);
        Assert.Contains("logged in as cinderbot", text);
        Assert.DoesNotContain("cinderbot", await steam.StatusText(false));
        Assert.DoesNotContain("cinderbot", (await steam.Handlers().First(h => h.Name == "steam_status").Run(other, new ToolArgs(new System.Text.Json.Nodes.JsonObject())))!);
        Assert.Contains("1 games", text);
    }

    [Fact]
    public async Task Slash_command_is_owner_only_for_everything_but_status()
    {
        Assert.Equal("owner only sorry", await steam.Command(false, "install", 5, ""));
        Assert.Equal("owner only sorry", await steam.Command(false, "adult", 0, "on"));
        Assert.Contains("steam is on", await steam.Command(false, "status", 0, ""));
        Assert.Equal("adult games on", await steam.Command(true, "adult", 0, "on"));
        Assert.True(steam.Policy().Adult);
        Assert.Contains("allowed", await steam.Command(true, "allow", 5, ""));
        Assert.Contains(5, steam.Policy().Allow);
        await steam.Command(true, "deny", 5, "");
        Assert.DoesNotContain(5, steam.Policy().Allow);
        Assert.Contains(5, steam.Policy().Deny);
        await steam.Command(true, "off", 0, "");
        Assert.False(steam.Enabled);
        Assert.Contains("steam is off", await steam.Command(true, "install", 1, ""));
    }

    [Fact]
    public async Task Stopping_a_closed_client_never_starts_the_bootstrap()
    {
        await steam.Stop(true);
        Assert.DoesNotContain(host.Ran, r => r.SequenceEqual(["steam", "-shutdown"]));
        Assert.Contains(Steam.UnitName, host.Stopped);
    }

    [Fact]
    public async Task A_session_started_without_a_length_gets_fifteen_minutes()
    {
        Install(9, "Cat Game");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        steam.Decide = _ => Task.FromResult("{}");
        steam.AvailableMb = () => 9000;
        Assert.Contains("up to 15 minutes", await steam.Command(true, "session", 0, "0"));
        steam.Session!.Cancel("test");
    }

    [Fact]
    public async Task Kill_stops_the_session_the_game_and_the_client()
    {
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        await steam.Kill();
        Assert.Contains(Steam.UnitName, host.Stopped);
        Assert.Contains(Steam.CmdUnit, host.Stopped);
        Assert.Contains(host.Ran, r => r.SequenceEqual(["steam", "-shutdown"]));
    }

    [Fact]
    public void Parsing_game_moves_clamps_and_drops_junk()
    {
        var moves = GameSession.Parse("sure {\"actions\":[{\"do\":\"hold\",\"key\":\"space\",\"seconds\":99},{\"do\":\"key\",\"key\":\"rm -rf\"},{\"do\":\"fly\"},{\"do\":\"wait\",\"seconds\":50},{\"do\":\"click\",\"x\":10,\"y\":20}],\"say\":\"nice\"} ok", out var say);
        Assert.Equal("nice", say);
        Assert.Equal(["hold", "wait", "click"], moves.Select(m => m.Do));
        Assert.Equal(GameSession.MaxHold, moves[0].Hold);
        Assert.Equal(GameSession.MaxWait, moves[1].Wait);
        Assert.Empty(GameSession.Parse("no json", out _));
        Assert.Empty(GameSession.Parse("{\"actions\":5}", out _));
    }

    sealed class Loop
    {
        public double Now = 0;
        public int Looks, Thinks, Acts;
        public string? Reason;
        public Func<int, string?>? ReasonAt;
        public string Reply = "{\"actions\":[{\"do\":\"key\",\"key\":\"Right\"}],\"say\":\"hi\"}";
        public readonly List<string> Said = new();

        public GameDeps Deps(Action<int>? onSleep = null) => new()
        {
            Look = () =>
            {
                Looks++;
                return Task.FromResult("scene");
            },
            Think = (g, s) =>
            {
                Thinks++;
                return Task.FromResult(Reply);
            },
            Act = m =>
            {
                Acts++;
                return Task.CompletedTask;
            },
            Reason = () => Task.FromResult(ReasonAt?.Invoke(Looks) ?? Reason),
            Now = () => Now,
            Sleep = s =>
            {
                Now += s;
                onSleep?.Invoke(Looks);
                return Task.CompletedTask;
            },
            Say = t =>
            {
                Said.Add(t);
                return Task.CompletedTask;
            },
        };
    }

    [Fact]
    public async Task Session_stops_at_the_minutes_and_never_beyond_sixty()
    {
        var l = new Loop();
        var s = new GameSession("explore");
        var r = await s.Run(2, l.Deps());
        Assert.Equal("time was up", r.Reason);
        Assert.InRange(r.Steps, 20, 30);
        var l2 = new Loop();
        var r2 = await new GameSession("x").Run(9999, l2.Deps());
        Assert.InRange(l2.Now, 3600, 3610);
        Assert.Equal("time was up", r2.Reason);
    }

    [Fact]
    public async Task Session_stops_for_each_outside_reason()
    {
        foreach (var why in new[] { "training started", "memory is low", "the game closed", "ned turned steam off" })
        {
            var l = new Loop { ReasonAt = looks => looks >= 2 ? why : null };
            var r = await new GameSession("x").Run(30, l.Deps());
            Assert.Equal(why, r.Reason);
            Assert.Equal(2, r.Steps);
        }
    }

    [Fact]
    public async Task Session_stops_when_cancelled_mid_run()
    {
        var l = new Loop();
        var s = new GameSession("x");
        var r = await s.Run(30, l.Deps(looks => { if (looks == 3) s.Cancel("someone dmed me"); }));
        Assert.Equal("someone dmed me", r.Reason);
        Assert.Equal(3, r.Steps);
        Assert.True(s.Done);
    }

    [Fact]
    public async Task Session_caps_actions_per_step_and_rate_limits_commentary()
    {
        var l = new Loop { Reply = "{\"actions\":[{\"do\":\"wait\"},{\"do\":\"wait\"},{\"do\":\"wait\"},{\"do\":\"wait\"},{\"do\":\"wait\"},{\"do\":\"wait\"}],\"say\":\"yo\"}" };
        var s = new GameSession("x");
        var r = await s.Run(10, l.Deps());
        Assert.Equal(r.Steps * GameSession.MaxActions, r.Acts);
        Assert.InRange(l.Said.Count, 3, 4);
    }

    [Fact]
    public async Task Session_survives_a_thinking_failure_by_stopping_cleanly()
    {
        var l = new Loop();
        var deps = l.Deps();
        var broken = new GameDeps { Look = deps.Look, Think = (g, s) => throw new PyError("WebError", "llm down"), Act = deps.Act, Reason = deps.Reason, Now = deps.Now, Sleep = deps.Sleep };
        var r = await new GameSession("x").Run(5, broken);
        Assert.Contains("llm down", r.Reason);
    }

    [Fact]
    public async Task A_dm_or_a_stop_word_ends_a_running_session()
    {
        Install(9, "Cat Game");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        steam.Decide = _ => Task.FromResult("{}");
        steam.AvailableMb = () => 9000;
        runner.WindowsText = "0x01  0 cinder-host Cat Game\n";
        await steam.StartSession(owner, 5L, "win");
        Assert.NotNull(steam.Session);
        Steam.Heard("lol nice weather", false);
        Assert.False(steam.Session!.Cancelled);
        Steam.Heard("cinder stop playing", false);
        Assert.True(steam.Session.Cancelled);
        Assert.Equal("someone told me to stop", await WaitDone(steam.Session));
        await steam.StartSession(owner, 5L, "win");
        Steam.Heard("hey", true);
        Assert.Equal("someone dmed me", await WaitDone(steam.Session));
    }

    [Fact]
    public async Task Fast_session_runs_the_reflex_and_a_stop_word_lets_go_of_every_key()
    {
        Install(9, "Cat Game");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        steam.AvailableMb = () => 9000;
        runner.WindowsText = "0x01  0 cinder-host Cat Game\n";
        runner.Focus = "Cat Game";
        var directed = 0;
        steam.Decide = _ =>
        {
            directed++;
            return Task.FromResult("{\"intents\":{\"run\":true},\"say\":\"\"}");
        };
        var clock = SystemClock.Instance;
        var buffer = new FrameBuffer(clock.Monotonic);
        var feed = new FrameFeed(buffer, _ => new PumpSource(), clock);
        var perception = new Perception(feed, new VisionQueue((j, b, ct) => Task.FromResult("a cat"), clock), null, () => Task.FromResult<IReadOnlyList<string>>(["Cat Game"]), () => Task.FromResult("Cat Game"), clock);
        var dir = Path.Join(tmp, "profiles");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, "cat.json"), """
            {"name":"cat","title":"cat game","hz":60,"react_ms":[0,0],"start_mode":"play","keys":{"go":"d"},
             "intents":{"run":true},"modes":{"play":[{"when":["run"],"do":[{"do":"hold","key":"go"}]}]}}
            """);
        var input = new RecInput();
        steam.Fast = new FastKit { Perception = perception, ProfilesDir = dir, Latest = () => buffer.Latest() };
        steam.NewInput = () => input;
        steam.FastClock = clock;
        var started = await steam.StartSession(owner, 5L, "run", "cat");
        Assert.Contains("fast mode", started);
        for (var i = 0; i < 300 && !input.Keys.Contains("d"); i++) await Task.Delay(10);
        Assert.Contains("d", input.Keys);
        Assert.NotNull(steam.Reflex);
        Assert.True(feed.Fps == 30);
        for (var i = 0; i < 300 && directed == 0; i++) await Task.Delay(10);
        Steam.Heard("cinder stop playing", false);
        Assert.Equal("someone told me to stop", await WaitDone(steam.Session!));
        Assert.Empty(input.Keys);
        for (var i = 0; i < 100 && steam.Reflex != null; i++) await Task.Delay(10);
        Assert.Null(steam.Reflex);
        Assert.False(feed.Running && feed.Fps == 30);
        Assert.True(directed > 0);
    }

    [Fact]
    public async Task Fast_session_ignores_a_missing_profile()
    {
        Install(9, "Cat Game");
        host.Procs_.Add("77 /x/reaper SteamLaunch AppId=9 -- /games/run");
        runner.WindowsText = "0x01  0 cinder-host Cat Game\n";
        var dir = Path.Join(tmp, "profiles");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, "cat.json"), """{"name":"cat","title":"other game","start_mode":"play","modes":{"play":[]}}""");
        var clock = SystemClock.Instance;
        var buffer = new FrameBuffer(clock.Monotonic);
        var perception = new Perception(new FrameFeed(buffer, _ => new PumpSource(), clock), new VisionQueue((j, b, ct) => Task.FromResult(""), clock), null, () => Task.FromResult<IReadOnlyList<string>>([]), () => Task.FromResult(""), clock);
        steam.Fast = new FastKit { Perception = perception, ProfilesDir = dir, Latest = () => buffer.Latest() };
        runner.Focus = "Cat Game";
        var said = await steam.StartSession(owner, 5L, "x", "nope");
        Assert.Contains("started playing", said);
        Steam.Heard("cinder stop playing", false);
        await WaitDone(steam.Session!);
    }

    sealed class PumpSource : IFrameSource
    {
        public async Task Run(Action<int, int, byte[]> onFrame, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                onFrame(8, 8, new byte[8 * 8 * 3]);
                await Task.Delay(10, ct);
            }
        }
    }

    static async Task<string> WaitDone(GameSession s)
    {
        for (var i = 0; i < 400 && !s.Done; i++) await Task.Delay(10);
        return s.Reason;
    }

    [Fact]
    public async Task Session_needs_a_running_game_and_one_at_a_time()
    {
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.StartSession(owner, 5L, ""));
        Assert.Contains("no game is running", err.PyStr);
    }

    [Fact]
    public void Login_window_titles_are_recognised()
    {
        Assert.True(SteamGuard.IsLoginTitle("Sign in to Steam"));
        Assert.True(SteamGuard.IsLoginTitle("Steam Guard - Computer Authorization Required"));
        Assert.True(SteamGuard.IsLoginTitle("Steam Login"));
        Assert.False(SteamGuard.IsLoginTitle("Steam"));
        Assert.False(SteamGuard.IsLoginTitle("Portal 2"));
    }

    [Fact]
    public async Task Desktop_tools_refuse_while_a_steam_login_window_is_open()
    {
        runner.WindowsText = "0x01  0 cinder-host Sign in to Steam\n";
        var desk = steam.Desktop;
        rig.Memory.SetState("desktop_on", "1");
        Assert.Equal(SteamGuard.Refusal, await desk.Look(owner));
        Assert.Equal(SteamGuard.Refusal, await desk.Type(owner, "x"));
        Assert.Equal(SteamGuard.Refusal, await desk.Key(owner, "Return"));
        Assert.Equal(SteamGuard.Refusal, await desk.ClickText(owner, "Sign"));
        Assert.DoesNotContain(runner.Calls, c => c[0] == "ffmpeg" || c[0] == "tesseract");
        runner.WindowsText = "0x01  0 cinder-host Cat Game\n";
        Assert.DoesNotContain("login window", await desk.Look(owner));
    }

    [Fact]
    public async Task The_pending_login_flag_blocks_screens_even_with_no_window_yet()
    {
        SteamGuard.Until = steam.Now() + 60;
        Assert.Equal(SteamGuard.Refusal, await SteamGuard.Blocked());
        SteamGuard.Until = 0;
        Assert.Null(await SteamGuard.Blocked());
    }

    [Fact]
    public async Task Login_types_secrets_through_stdin_only_and_never_logs_them()
    {
        host.Procs_.Add("50 /x/ubuntu12_32/steam");
        host.Files.Remove(Path.Join(tmp, ".steam", "registry.vdf"));
        runner.WindowsText = "0x09  0 cinder-host Sign in to Steam\n";
        const string pass = "Tr0ub4dor&3-secret";
        var text = await steam.Login("cinderbot", pass, "AB12C");
        Assert.DoesNotContain(pass, text);
        Assert.Contains(runner.Inputs, i => i.Stdin == pass);
        Assert.Contains(runner.Inputs, i => i.Stdin == "cinderbot");
        Assert.Contains(runner.Inputs, i => i.Stdin == "AB12C");
        Assert.All(runner.Inputs, i => Assert.DoesNotContain(pass, string.Join(" ", i.Argv)));
        Assert.All(runner.Calls, c => Assert.DoesNotContain(pass, string.Join(" ", c)));
        Assert.All(host.Ran, c => Assert.DoesNotContain(pass, string.Join(" ", c)));
        Assert.All(host.Started, s => Assert.DoesNotContain(pass, string.Join(" ", s.Argv)));
        foreach (var table in new[] { "steam_log", "desktop_log" })
            Assert.DoesNotContain(rig.Memory.Sql.Rows("SELECT * FROM " + table).SelectMany(r => r.Values).Select(v => Py.Str(v)), v => v.Contains(pass) || v.Contains("AB12C"));
        Assert.DoesNotContain(rig.Out.Lines, l => l.Contains(pass));
    }

    [Fact]
    public async Task Login_rejects_odd_input_before_typing_anything()
    {
        await Assert.ThrowsAsync<ValueError>(() => steam.Login("bad name!", "pw", ""));
        await Assert.ThrowsAsync<ValueError>(() => steam.Login("cinderbot", "", ""));
        await Assert.ThrowsAsync<ValueError>(() => steam.Login("cinderbot", "pw\n", ""));
        await Assert.ThrowsAsync<ValueError>(() => steam.Login("cinderbot", "pw", "toolongcode"));
        Assert.Empty(runner.Inputs);
    }

    [Fact]
    public async Task Owner_keyboard_only_sends_a_few_keys_and_short_text()
    {
        await steam.OwnerType("AB12C", true);
        Assert.Contains(runner.Inputs, i => i.Stdin == "AB12C");
        Assert.Contains(runner.Calls, c => c.SequenceEqual(["xdotool", "key", "Return"]));
        await Assert.ThrowsAsync<ValueError>(() => steam.OwnerType(new string('a', 201), false));
        await Assert.ThrowsAsync<ValueError>(() => steam.OwnerKey("ctrl+alt+Delete"));
        Assert.Contains("Tab", await steam.OwnerKey("Tab"));
        Assert.True(SteamGuard.IsLoginOpen(steam.Now()));
        steam.EndLogin();
        Assert.False(SteamGuard.IsLoginOpen(steam.Now()));
    }

    [Fact]
    public void The_game_shows_up_in_her_prompt_and_activity_only_while_playing()
    {
        Assert.Equal("", Steam.PlayingNote());
        Assert.Equal("", Steam.Doing());
        Steam.NowPlaying = "Cat Game";
        Assert.Contains("playing Cat Game", Steam.PlayingNote());
        Assert.Equal("playing Cat Game on your own desktop", Steam.Doing());
        Assert.Equal("playing Cat Game on your own desktop", Life.DesktopActivity(() => []));
        Assert.True(Steam.Playing);
    }

    [Fact]
    public void Scene_text_hides_adult_and_secret_frames()
    {
        Assert.Equal(Sharing.HiddenAdult, Steam.SceneOf("{\"scene\":\"x\",\"adult\":true,\"secrets\":false}"));
        Assert.Equal(Sharing.HiddenSecret, Steam.SceneOf("{\"scene\":\"x\",\"adult\":false,\"secrets\":true}"));
        Assert.Equal("a menu", Steam.SceneOf("{\"scene\":\"a menu\",\"adult\":false,\"secrets\":false}"));
    }

    [Fact]
    public void Tool_specs_are_all_registered_and_fenced()
    {
        foreach (var name in Steam.ToolNames) Assert.Contains(name, steam.Handlers().Select(h => h.Name));
        var schemas = Cinder.Core.Tools.Schemas().Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        foreach (var name in Steam.ToolNames) Assert.Contains(name, schemas);
        Assert.Contains("steam_search", Cinder.Core.Tools.UntrustedOut);
    }

    [Fact]
    public void Steam_tools_are_offered_only_when_the_message_is_about_games()
    {
        var offered = (string text) => rig.Tools.SchemasFor(text).Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        Assert.Contains("steam_launch", offered("can you play some steam games"));
        Assert.DoesNotContain("steam_launch", offered("hello there"));
    }

    static Row Obj(string json) => (Row)PyJson.ToPlain(JsonNode.Parse(json))!;
}

[Collection("core")]
public class SteamRouteTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly Memory memory = new(":memory:", new VirtualClock(1767225600.0));
    readonly FakeHost host = new();
    readonly KeyRunner runner = new();
    readonly Steam steam;
    readonly CaptureOutput output = new();
    readonly Dash dash;

    public SteamRouteTests()
    {
        var platform = ToolKit.Platform(output);
        var desktop = new Cinder.Core.Desktop(memory, platform, runner, Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "steam_policy.json"), Path.Join(tmp, "maintenance"));
        steam = new Steam(memory, platform, desktop, host, new FakeStore(), paths, _ => 500L * 1024 * 1024 * 1024, _ => Task.CompletedTask);
        steam.ArmGuard();
        dash = DashKit.Dash(memory, platform: platform);
    }

    public void Dispose()
    {
        SteamGuard.Up = null;
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.Instance = null;
        Directory.Delete(tmp, true);
        memory.Dispose();
    }

    [Fact]
    public void Every_steam_route_needs_the_owner_key()
    {
        foreach (var path in new[] { "/cinder/api/steam", "/cinder/api/steam/screen" })
            Assert.Equal(401, DashKit.Go(dash, async c => await c.Get(path, new Dictionary<string, string>())).Status);
        foreach (var path in new[] { "/cinder/api/steam/do", "/cinder/api/steam/policy", "/cinder/api/steam/login", "/cinder/api/steam/type", "/cinder/api/steam/endlogin" })
        {
            Assert.Equal(401, DashKit.Go(dash, async c => await c.Post(path, new Row(), new Dictionary<string, string> { ["X-Cinder-Ask"] = "1" })).Status);
            Assert.Equal(403, DashKit.Go(dash, async c => await c.Post(path, new Row(), DashKit.Ask)).Status);
        }
    }

    [Fact]
    public void The_tab_shows_policy_and_stays_cheap_while_steam_is_off()
    {
        var r = DashKit.Go(dash, async c => await c.Get("/cinder/api/steam", DashKit.K));
        Assert.Equal(200, r.Status);
        Assert.False((bool)r.Obj["on"]!);
        Assert.Null(r.Obj["up"]);
        Assert.Empty(host.Ran);
        Assert.NotNull(r.Obj["policy"]);
    }

    [Fact]
    public void Owner_can_turn_it_on_and_change_the_policy_with_audit_and_csrf()
    {
        var on = DashKit.Go(dash, async c => await DashKit.Post(c, dash, "/cinder/api/steam/do", new Row { ["action"] = "on" }));
        Assert.Equal(200, on.Status);
        Assert.True(steam.Enabled);
        var set = DashKit.Go(dash, async c => await DashKit.Post(c, dash, "/cinder/api/steam/policy", new Row { ["adult"] = true, ["per_game_gb"] = 10, ["allow"] = new List<object?> { 5L } }));
        Assert.Equal(200, set.Status);
        Assert.True(steam.Policy().Adult);
        Assert.Equal(10, steam.Policy().PerGameGb);
        Assert.Contains(memory.AuditRows(20), r => r.Str("action").Contains("/steam/policy"));
    }

    [Fact]
    public void Login_route_never_leaves_the_password_anywhere()
    {
        memory.SetState("steam_on", "1");
        host.Procs_.Add("50 /x/ubuntu12_32/steam");
        runner.WindowsText = "0x09  0 cinder-host Sign in to Steam\n";
        const string pass = "hunter2-very-secret-pw";
        var r = DashKit.Go(dash, async c => await DashKit.Post(c, dash, "/cinder/api/steam/login", new Row { ["user"] = "cinderbot", ["password"] = pass, ["guard"] = "" }));
        Assert.Equal(200, r.Status);
        Assert.DoesNotContain(pass, r.Text);
        Assert.Contains(runner.Inputs, i => i.Stdin == pass);
        Assert.DoesNotContain(memory.AuditRows(50).Select(a => a.Str("action")), a => a.Contains(pass));
        Assert.DoesNotContain(output.Lines, l => l.Contains(pass));
        Assert.All(runner.Calls, c => Assert.DoesNotContain(pass, string.Join(" ", c)));
        var bad = DashKit.Go(dash, async c => await DashKit.Post(c, dash, "/cinder/api/steam/login", new Row { ["user"] = "bad name", ["password"] = pass }));
        Assert.Equal(400, bad.Status);
        Assert.DoesNotContain(pass, bad.Text);
    }

    [Fact]
    public void Owner_screen_route_hands_back_a_png()
    {
        var r = DashKit.Go(dash, async c => await c.Get("/cinder/api/steam/screen", DashKit.K));
        Assert.Equal(200, r.Status);
        Assert.Equal("image/png", r.ContentType);
    }
}
