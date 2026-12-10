using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class FakeUi : ILauncherUi
{
    public readonly List<string> Did = new();
    public List<string> Shown = new();
    public HashSet<string> Missing = new();
    public Action<string>? OnClick;

    public Task<bool> Click(string text)
    {
        Did.Add("click " + text);
        OnClick?.Invoke(text);
        return Task.FromResult(!Missing.Contains(text));
    }

    public Task<bool> Seen(string text) => Task.FromResult(!Missing.Contains(text) && !NotSeen.Contains(text));

    public HashSet<string> NotSeen = new();

    public Task Type(string text)
    {
        Did.Add("type " + text);
        return Task.CompletedTask;
    }

    public Task Key(string key)
    {
        Did.Add("key " + key);
        return Task.CompletedTask;
    }

    public Task<List<string>> Titles() => Task.FromResult(Shown.ToList());
}

[Collection("core")]
public class LauncherTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeUi ui = new();
    readonly Launchers launchers;
    readonly Steam steam;
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, Owner = true };
    readonly RunContext other = ToolKit.Ctx();

    public LauncherTests()
    {
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, new KeyRunner(), Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        steam = new Steam(rig.Memory, rig.Platform, desktop, host, new FakeStore(), paths, _ => 1L << 40, _ => Task.CompletedTask) { Tools = rig.Tools };
        launchers = new Launchers(steam, rig.Platform, ui, _ => Task.CompletedTask) { Tools = rig.Tools };
        Reset();
    }

    static void Reset()
    {
        Steam.OtherNow = "";
        Steam.SteamNow = "";
        Launchers.OtherKind = "";
        Launchers.RobloxChatOn = false;
        SteamGuard.Until = 0;
    }

    public void Dispose()
    {
        Reset();
        Steam.Instance = null;
        Launchers.Instance = null;
        Directory.Delete(tmp, true);
    }

    void Installed()
    {
        var p = launchers.Policy();
        p.Pack("wwmine")!.State = "installed";
        launchers.SavePolicy(p);
    }

    Task<string?> Tool(string name, RunContext ctx, string json) => launchers.Handlers().First(h => h.Name == name).Run(ctx, new ToolArgs((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!));

    [Fact]
    public void Policy_defaults_to_neds_server_and_no_roblox_experiences()
    {
        var p = new LauncherPolicy();
        Assert.Equal("192.168.10.61:25565", p.Servers["ned"]);
        Assert.Empty(p.Places);
        Assert.False(p.RobloxChat);
        var q = LauncherPolicy.Parse(p.ToJson());
        Assert.Equal(p.Servers, q.Servers);
        Assert.Contains("voice always off", p.Summary());
    }

    [Fact]
    public void Policy_drops_bad_addresses_and_odd_names()
    {
        var p = LauncherPolicy.Parse("{\"minecraft\":{\"servers\":{\"ok\":\"mc.example.com:25565\",\"bad name\":\"x\",\"evil\":\"a;rm -rf /\"}},\"roblox\":{\"places\":[{\"id\":5,\"name\":\"Cool <b>Game</b>\"},{\"id\":-1,\"name\":\"x\"}]}}");
        Assert.Equal(["ok"], p.Servers.Keys);
        Assert.Single(p.Places);
        Assert.DoesNotContain("<", p.Places[0].Name);
        Assert.Empty(LauncherPolicy.Parse("{oops").Places);
    }

    [Fact]
    public async Task Launchers_start_off_and_only_the_owner_launches()
    {
        Assert.Contains("is off", (await Tool("launcher_launch", owner, "{\"launcher\":\"roblox\",\"target\":\"5\"}"))!);
        rig.Memory.SetState("roblox_on", "1");
        Assert.Equal(Steam.OwnerOnly, await Tool("launcher_launch", other, "{\"launcher\":\"roblox\",\"target\":\"5\"}"));
        Assert.Equal(Steam.OwnerOnly, await Tool("launcher_install", other, "{\"launcher\":\"roblox\"}"));
    }

    [Fact]
    public async Task Roblox_only_opens_approved_experiences_through_sober_in_the_cinder_flatpak_dir()
    {
        rig.Memory.SetState("roblox_on", "1");
        Assert.Contains("approved list", (await Tool("launcher_launch", owner, "{\"launcher\":\"roblox\",\"target\":\"5\"}"))!);
        Assert.Empty(host.Started);
        Assert.Equal("approved", await launchers.Command(true, "roblox", "approve", "5", "Obby Fun"));
        ui.Shown = ["Roblox"];
        var text = await Tool("launcher_launch", owner, "{\"launcher\":\"roblox\",\"target\":\"5\"}");
        Assert.Contains("Obby Fun is open", text);
        var (unit, argv) = host.Started.Single();
        Assert.Equal(Launchers.SoberUnit, unit);
        Assert.Contains("roblox://placeId=5", argv);
        Assert.Contains("FLATPAK_USER_DIR=" + Launchers.FlatpakDir, argv);
        Assert.Equal("Obby Fun", Steam.NowPlaying);
        Assert.Contains("playing Obby Fun", Steam.Doing());
    }

    [Fact]
    public async Task Minecraft_joins_only_approved_servers_and_types_only_the_policy_address()
    {
        rig.Memory.SetState("minecraft_on", "1");
        Installed();
        Assert.Contains("isn't approved", (await Tool("launcher_launch", owner, "{\"launcher\":\"minecraft\",\"target\":\"evil 1.2.3.4\"}"))!);
        Assert.Empty(ui.Did);
        ui.OnClick = t => { if (t == "Play") host.Procs_.Add("10 java net.neoforged.fml.startup.Main --gameDir /x/profiles/WWMine"); };
        ui.Shown = ["Minecraft* 1.21.1"];
        var text = await Tool("launcher_launch", owner, "{\"launcher\":\"minecraft\",\"target\":\"ned\"}");
        Assert.Contains("connecting to ned", text);
        Assert.Equal(["click WWMine", "click Play", "click Multiplayer", "click Direct Connection", "key ctrl+a", "type 192.168.10.61:25565", "click Join Server"], ui.Did);
        Assert.Equal("Minecraft on ned", Steam.NowPlaying);
    }

    [Fact]
    public async Task Minecraft_reports_a_missing_instance_instead_of_guessing()
    {
        rig.Memory.SetState("minecraft_on", "1");
        Installed();
        ui.Missing.Add("WWMine");
        var text = await Tool("launcher_launch", owner, "{\"launcher\":\"minecraft\",\"target\":\"ned\"}");
        Assert.Contains("couldn't find the WWMine instance", text);
        Assert.DoesNotContain(ui.Did, d => d.StartsWith("type"));
    }

    [Fact]
    public async Task Singleplayer_can_be_switched_off()
    {
        rig.Memory.SetState("minecraft_on", "1");
        var p = launchers.Policy();
        p.Singleplayer = false;
        launchers.SavePolicy(p);
        Assert.Contains("singleplayer is off", (await Tool("launcher_launch", owner, "{\"launcher\":\"minecraft\",\"target\":\"singleplayer\"}"))!);
    }

    [Fact]
    public async Task Stop_closes_the_app_and_clears_the_playing_note()
    {
        rig.Memory.SetState("roblox_on", "1");
        Steam.OtherNow = "Obby Fun";
        Assert.Equal("closed roblox", await launchers.Stop("sober"));
        Assert.Equal("", Steam.OtherNow);
        Assert.Contains(host.Ran, r => r.SequenceEqual(["flatpak", "kill", Launchers.Sober]));
        Assert.Contains(Launchers.SoberUnit, host.Stopped);
    }

    [Fact]
    public async Task Chat_keys_and_typing_are_blocked_while_in_a_game_unless_roblox_chat_is_on()
    {
        Assert.False(Launchers.Chatty("slash"));
        Assert.Null(Launchers.TypingBlocked());
        rig.Memory.SetState("roblox_on", "1");
        Steam.OtherNow = "Obby";
        Launchers.OtherKind = "roblox";
        Assert.True(Launchers.Chatty("slash"));
        Assert.True(Launchers.Chatty("return"));
        Assert.False(Launchers.Chatty("w"));
        Assert.NotNull(Launchers.TypingBlocked());
        await launchers.Command(true, "roblox", "chat", "", "on");
        Assert.False(Launchers.Chatty("slash"));
        Assert.Null(Launchers.TypingBlocked());
        Launchers.RobloxChatOn = false;
        Assert.True(Launchers.Chatty("m"));
        Assert.True(Launchers.Chatty("shift+slash"));
        Launchers.OtherKind = "minecraft";
        Assert.True(Launchers.Chatty("t"));
        Assert.True(Launchers.Chatty("shift+t"));
        Assert.False(Launchers.Chatty("m"));
    }

    [Fact]
    public async Task The_key_tool_refuses_chat_keys_in_a_game()
    {
        rig.Memory.SetState("desktop_on", "1");
        Steam.OtherNow = "Obby";
        Launchers.OtherKind = "roblox";
        Assert.Contains("chat keys are off", await steam.Desktop.Key(owner, "slash"));
        Assert.Contains("chat keys are off", await steam.Desktop.Key(owner, "shift+slash"));
        Assert.DoesNotContain("chat keys", await steam.Desktop.Key(owner, "w"));
    }

    [Fact]
    public void The_session_loop_refuses_chat_keys_in_a_game()
    {
        Launchers.OtherKind = "minecraft";
        Assert.Throws<ValueError>(() => steam.BlockedKey("slash"));
        steam.BlockedKey("w");
    }

    [Fact]
    public async Task Refresh_finds_what_she_is_playing_from_processes_and_windows()
    {
        rig.Memory.SetState("minecraft_on", "1");
        host.Procs_.Add("9 flatpak run com.modrinth.ModrinthApp");
        host.Procs_.Add("10 java -cp x net.minecraft.client.main.Main");
        await launchers.Refresh();
        Assert.Equal("Minecraft", Steam.OtherNow);
        Assert.Equal("minecraft", Launchers.OtherKind);
        host.Procs_.Clear();
        await launchers.Refresh();
        Assert.Equal("", Steam.OtherNow);
    }

    [Fact]
    public async Task Login_hides_her_screen_and_starts_the_app_without_any_secret()
    {
        var text = await launchers.OpenLogin("minecraft");
        Assert.Contains("hidden from her", text);
        Assert.True(SteamGuard.IsLoginOpen(steam.Now()));
        Assert.Equal(Launchers.ModrinthUnit, host.Started.Single().Unit);
        Assert.True(SteamGuard.IsLoginTitle("Sign in to your account"));
        Assert.True(SteamGuard.IsLoginTitle("Microsoft account"));
    }

    [Fact]
    public async Task Slash_command_is_owner_only_apart_from_status()
    {
        Assert.Equal("owner only sorry", await launchers.Command(false, "roblox", "launch", "5", ""));
        Assert.Equal("owner only sorry", await launchers.Command(false, "minecraft", "approve", "x", "1.2.3.4"));
        Assert.Contains("roblox is off", await launchers.Command(false, "roblox", "status", "", ""));
        await launchers.Command(true, "minecraft", "approve", "friend", "192.168.10.77:25565");
        Assert.Equal("192.168.10.77:25565", launchers.Policy().Servers["friend"]);
        await launchers.Command(true, "minecraft", "revoke", "friend", "");
        Assert.DoesNotContain("friend", launchers.Policy().Servers.Keys);
        Assert.Contains("roblox chat off", await launchers.Command(true, "roblox", "chat", "", "off"));
    }

    [Fact]
    public async Task Install_reports_a_missing_flatpak_with_the_exact_command()
    {
        host.Hook = a => a.Contains("info") ? (1, "") : null;
        var err = await Assert.ThrowsAsync<ValueError>(() => launchers.Install("roblox"));
        Assert.Contains("sudo flatpak install flathub org.vinegarhq.Sober", err.PyStr);
    }

    [Fact]
    public async Task Flatpak_apps_start_without_the_documents_portal()
    {
        host.Procs_.Clear();
        await launchers.OpenLogin("roblox");
        await launchers.OpenLogin("minecraft");
        var sober = host.Started.First(s => s.Unit == Launchers.SoberUnit).Argv;
        var mod = host.Started.First(s => s.Unit == Launchers.ModrinthUnit).Argv;
        Assert.Equal(["env", "FLATPAK_USER_DIR=" + Launchers.FlatpakDir, "flatpak", "run", "--no-documents-portal", Launchers.Sober], sober);
        Assert.Contains("--no-documents-portal", mod);
        Assert.Contains("--env=WEBKIT_DISABLE_DMABUF_RENDERER=1", mod);
        Assert.Equal(Launchers.Modrinth, mod[^1]);
    }
}
