using Cinder.Core;

namespace Cinder.Tests;

[Collection("core")]
public class GameGpuTests : IDisposable
{
    const long Gb = 1024L * 1024 * 1024;
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeStore store = new();
    readonly Steam steam;
    readonly GpuManager gpu;
    readonly List<string> log = [];
    readonly string maintenance;
    string? blocker;
    double now = 1000;

    sealed class Model(List<string> log, string name) : IModelService
    {
        public string Name { get; } = name;

        public Task Load(CancellationToken ct = default)
        {
            log.Add("load " + Name);
            return Task.CompletedTask;
        }

        public Task Unload(CancellationToken ct = default)
        {
            log.Add("unload " + Name);
            return Task.CompletedTask;
        }

        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    public GameGpuTests()
    {
        var lib = Path.Join(tmp, "lib");
        Directory.CreateDirectory(Path.Join(lib, "steamapps"));
        maintenance = Path.Join(tmp, "maintenance");
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, new KeyRunner(), Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), lib, "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), maintenance);
        steam = new Steam(rig.Memory, rig.Platform, desktop, host, store, paths, _ => 500 * Gb, _ => Task.CompletedTask) { Tools = rig.Tools };
        steam.ArmGuard();
        rig.Memory.SetState("steam_on", "1");
        host.Files[Path.Join(tmp, ".steam", "registry.vdf")] = "\"Registry\"\n{\n\t\"HKCU\"\n\t{\n\t\t\"Software\"\n\t\t{\n\t\t\t\"Valve\"\n\t\t\t{\n\t\t\t\t\"Steam\"\n\t\t\t\t{\n\t\t\t\t\t\"ActiveUser\"\t\t\"12345\"\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
        host.Files[Path.Join(tmp, ".steam", "debian-installation", "config", "loginusers.vdf")] = "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"AccountName\"\t\t\"cinderbot\"\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}\n";
        var clients = new[] { "llm", "image", "whisper", "tts", "vision" }.ToDictionary(n => n, n => (IModelService)new Model(log, n));
        gpu = new GpuManager(clients, sizes: new Dictionary<string, int> { ["llm"] = 5500, ["image"] = 7700, ["whisper"] = 1500, ["tts"] = 3000, ["vision"] = 4000 });
        steam.Gpu = new GameLease(gpu, rig.Platform, maintenance, () => blocker, () => now);
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.OtherNow = "";
        File.WriteAllText(Path.Join(lib, "steamapps", "appmanifest_8.acf"), AcfText.Make(8, "Cat Game", 4, 2 * Gb, 0, 0, "game"));
        store.Info[8] = new StoreInfo(8, "Cat Game", "game", true, "", 0, "", [], [2], true, true, "a cat game", 2);
    }

    public void Dispose()
    {
        SteamGuard.Up = null;
        SteamGuard.Until = 0;
        Steam.NowPlaying = "";
        Steam.OtherNow = "";
        Steam.Instance = null;
        Directory.Delete(tmp, true);
    }

    async Task Warm()
    {
        foreach (var n in new[] { "llm", "image", "whisper" }) await gpu.Ensure(n);
        log.Clear();
    }

    [Fact]
    public async Task Launch_takes_the_slot_unloads_the_side_models_and_starts_steam_with_the_gpu()
    {
        await Warm();
        await steam.Launch(8);
        Assert.True(steam.Gpu!.Held);
        Assert.Equal(5000, gpu.Leases["game"]);
        Assert.Equal(["unload image", "unload whisper"], log);
        Assert.Equal(["llm"], gpu.Resident);
        Assert.Equal([true], host.StartedGpu);
        Assert.True(steam.ClientGpu);
    }

    [Fact]
    public async Task Training_gate_and_flag_refuse_a_launch()
    {
        File.WriteAllText(maintenance, "");
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Launch(8));
        Assert.Contains("retrained", err.PyStr);
        File.Delete(maintenance);
        gpu.Held = "training";
        await Assert.ThrowsAsync<ValueError>(() => steam.Launch(8));
        Assert.False(steam.Gpu!.Held);
        Assert.Empty(host.Started);
    }

    [Fact]
    public async Task A_blocked_gpu_or_a_loading_model_refuses_a_launch()
    {
        blocker = "a picture batch is being made on the gpu, wait for it";
        var err = await Assert.ThrowsAsync<ValueError>(() => steam.Launch(8));
        Assert.Contains("picture batch", err.PyStr);
        Assert.Empty(host.Started);
        Assert.Empty(gpu.Leases);
    }

    [Fact]
    public async Task A_launch_that_fails_gives_the_slot_back()
    {
        host.Hook = a => a.Count >= 2 && a[0] == "steam" && a[1] == "-applaunch" ? (1, "no") : null;
        await Assert.ThrowsAsync<ValueError>(() => steam.Launch(8));
        Assert.False(steam.Gpu!.Held);
        Assert.False(steam.ClientGpu);
        Assert.Contains(Steam.UnitName, host.Stopped);
    }

    [Fact]
    public async Task Images_wait_while_a_game_holds_the_slot_and_chat_keeps_working()
    {
        await Warm();
        await steam.Launch(8);
        var err = await Assert.ThrowsAsync<RuntimeError>(() => gpu.Ensure("image"));
        Assert.Contains("game", err.PyStr);
        await gpu.Ensure("llm");
        await gpu.Ensure("whisper");
        Assert.Contains("llm", gpu.Resident);
        Assert.True(gpu.UsedMb() <= gpu.RoomMb());
    }

    [Fact]
    public async Task The_slot_is_released_when_the_game_has_closed_and_the_grace_passed()
    {
        await steam.Launch(8);
        host.Procs_.RemoveAll(p => p.Contains("SteamLaunch"));
        await steam.Status(false);
        Steam.NowPlaying = "";
        await steam.ReleaseIdle();
        Assert.True(steam.Gpu!.Held);
        now += GameLease.Grace + 1;
        await steam.ReleaseIdle();
        Assert.False(steam.Gpu.Held);
        Assert.Empty(gpu.Leases);
        Assert.False(steam.ClientGpu);
        Assert.Contains(Steam.UnitName, host.Stopped);
        await gpu.Ensure("image");
    }

    [Fact]
    public async Task A_running_game_keeps_the_slot()
    {
        await steam.Launch(8);
        now += GameLease.Grace * 5;
        await steam.Status(false);
        await steam.ReleaseIdle();
        Assert.True(steam.Gpu!.Held);
    }

    [Fact]
    public async Task A_client_that_was_started_without_the_gpu_is_restarted_with_it()
    {
        host.Procs_.Add("50 /x/ubuntu12_32/steam -silent");
        await steam.Launch(8);
        Assert.Contains(Steam.UnitName, host.Stopped);
        Assert.Equal([true], host.StartedGpu);
    }

    [Fact]
    public async Task Kill_gives_the_slot_back()
    {
        await steam.Launch(8);
        await steam.Kill();
        Assert.Empty(gpu.Leases);
        Assert.False(steam.ClientGpu);
    }

    [Fact]
    public void Only_game_units_lose_the_gpu_wall()
    {
        var plain = SandboxHost.Props();
        Assert.Contains("InaccessiblePaths=" + Shell.Gpu, plain);
        Assert.Contains("--setenv=__GLX_VENDOR_LIBRARY_NAME=mesa", plain);
        Assert.DoesNotContain(plain, p => p.StartsWith("--setenv") && p.Contains("nvidia"));
        var game = SandboxHost.Props(true);
        Assert.DoesNotContain("InaccessiblePaths=" + Shell.Gpu, game);
        Assert.Contains("InaccessiblePaths=" + SandboxHost.GameBlock, game);
        Assert.Contains("--setenv=__GLX_VENDOR_LIBRARY_NAME=nvidia", game);
        Assert.DoesNotContain("--setenv=__GLX_VENDOR_LIBRARY_NAME=mesa", game);
        Assert.Contains("--setenv=VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/nvidia_icd.json", game);
        Assert.Contains("NoNewPrivileges=yes", game);
        Assert.Contains("User=cinder", game);
        Assert.Contains("InaccessiblePaths=" + Shell.Gpu, Shell.Sandbox);
    }
}
