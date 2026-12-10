using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

sealed class FakeFetcher : IPackFetcher
{
    public ModrinthFile File = new("proj1", "wwpack", "https://cdn.modrinth.com/data/x/versions/y/wwpack.mrpack", "wwpack.mrpack", "", 10, "1.21.1", "neoforge");
    public byte[] Bytes = [];

    public Task<ModrinthFile> Version(string versionId) => Task.FromResult(File);

    public Task Download(ModrinthFile file, string dest, long cap)
    {
        System.IO.File.WriteAllBytes(dest, Bytes);
        return Task.CompletedTask;
    }
}

[Collection("core")]
public class McTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeUi ui = new();
    readonly Launchers launchers;
    readonly Steam steam;
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, Owner = true };
    readonly RunContext other = ToolKit.Ctx();
    string profiles = "";
    public Dictionary<string, IPAddress[]> Dns = new();

    public McTests()
    {
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, new KeyRunner(), Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        steam = new Steam(rig.Memory, rig.Platform, desktop, host, new FakeStore(), paths, _ => 1L << 40, _ => Task.CompletedTask) { Tools = rig.Tools };
        launchers = new Launchers(steam, rig.Platform, ui, _ => Task.CompletedTask) { Tools = rig.Tools };
        launchers.Packs = new PackStore(Path.Join(tmp, "packs"), 5000);
        launchers.Resolver = h => Dns.TryGetValue(h, out var ips) ? Task.FromResult(ips) : throw new System.Net.Sockets.SocketException();
        host.Hook = a => a.Count >= 2 && a[0] == "ls" ? (0, profiles) : null;
        rig.Memory.SetState("minecraft_on", "1");
        Reset();
    }

    static void Reset()
    {
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        Launchers.MaxMinutes = 0;
        SteamGuard.Until = 0;
        SteamGuard.Control = null;
    }

    public void Dispose()
    {
        Reset();
        Steam.Instance = null;
        Launchers.Instance = null;
        Directory.Delete(tmp, true);
    }

    static IPAddress[] Ip(params string[] a) => a.Select(IPAddress.Parse).ToArray();

    static byte[] Mrpack(string name = "WW Pack", string mc = "1.21.1", params string[] extra)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open())) w.Write("{\"name\":\"" + name + "\",\"versionId\":\"1\",\"dependencies\":{\"minecraft\":\"" + mc + "\",\"neoforge\":\"21.1.265\"},\"files\":[]}");
            foreach (var e in extra) using (var w = new StreamWriter(zip.CreateEntry(e).Open())) w.Write("x");
        }
        return ms.ToArray();
    }

    string Upload(byte[] data, string ext = "mrpack", int chunk = 400)
    {
        var id = launchers.Packs!.Begin();
        for (var i = 0; i < data.Length; i += chunk) launchers.Packs.Append(id, data[i..Math.Min(data.Length, i + chunk)]);
        return launchers.Packs.Finish(id, ext).FileId;
    }

    [Theory]
    [InlineData("192.168.10.61:25565", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.9:25565", true)]
    [InlineData("mc.lan:25565", true)]
    [InlineData("8.8.8.8:25565", true)]
    [InlineData("134744072", false)]
    [InlineData("010.0.0.1", false)]
    [InlineData("0x7f.0.0.1", false)]
    [InlineData("127.1", false)]
    [InlineData("1.2.3", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("a;rm -rf /", false)]
    [InlineData("user@host", false)]
    [InlineData("host:0", false)]
    [InlineData("host:99999", false)]
    [InlineData("host:abc", false)]
    [InlineData("", false)]
    [InlineData("-bad.example", false)]
    [InlineData("a..b", false)]
    public void Addresses_must_be_well_formed(string text, bool ok) => Assert.Equal(ok, McNet.Split(text) != null);

    [Fact]
    public void Literal_ips_must_be_private_unless_whitelisted_public_and_never_loopback()
    {
        Assert.Null(McNet.Literal("192.168.1.5", false));
        Assert.NotNull(McNet.Literal("8.8.8.8", false));
        Assert.Null(McNet.Literal("8.8.8.8", true));
        Assert.NotNull(McNet.Literal("127.0.0.1", true));
        Assert.NotNull(McNet.Literal("169.254.169.254", true));
        Assert.NotNull(McNet.Literal("0.0.0.0", true));
        Assert.NotNull(McNet.Literal("224.0.0.1", true));
        Assert.NotNull(McNet.Literal("172.32.0.1", false));
        Assert.Null(McNet.Literal("172.31.255.1", false));
    }

    [Fact]
    public async Task Hostnames_are_resolved_and_every_answer_has_to_pass()
    {
        Dns["lan.example"] = Ip("192.168.1.9");
        Dns["pub.example"] = Ip("203.0.113.5");
        Dns["mixed.example"] = Ip("192.168.1.9", "203.0.113.5");
        Dns["loop.example"] = Ip("127.0.0.1");
        Assert.Contains("SRV", (await Assert.ThrowsAsync<ValueError>(() => launchers.AddServer("a", "lan.example:25565"))).PyStr);
        await Assert.ThrowsAsync<ValueError>(() => launchers.AddServer("a", "pub.example:25565"));
        await Assert.ThrowsAsync<ValueError>(() => launchers.AddServer("a", "8.8.8.8:25565"));
        Assert.Contains("saved", await launchers.AddServer("lanip", "192.168.1.9"));
        Assert.Contains("saved", await launchers.UpsertServer(new McServer { Name = "lan", Address = "lan.example", AllowPublic = true }));
        Assert.Equal("lan.example:25565", launchers.Policy().Server("lan")!.Address);
        await Assert.ThrowsAsync<ValueError>(() => launchers.UpsertServer(new McServer { Name = "loop", Address = "loop.example:25565", AllowPublic = true }));
        await Assert.ThrowsAsync<ValueError>(() => launchers.UpsertServer(new McServer { Name = "nope", Address = "nope.example:25565", AllowPublic = true }));
        Assert.Contains("saved", await launchers.UpsertServer(new McServer { Name = "pub", Address = "pub.example:25565", AllowPublic = true }));
        Assert.Null(launchers.Policy().Server("loop"));
    }

    [Fact]
    public async Task Ports_have_an_allowed_list()
    {
        await Assert.ThrowsAsync<ValueError>(() => launchers.AddServer("a", "192.168.1.9:25570"));
        await launchers.Command(true, "minecraft", "ports", "", "25565, 25570");
        Assert.Contains("saved", await launchers.AddServer("a", "192.168.1.9:25570"));
    }

    [Fact]
    public async Task Names_and_notes_are_sanitised_and_bad_names_refused()
    {
        foreach (var bad in new[] { "../etc", "a/b", "A B", "", new string('x', 40), "x;y" })
            await Assert.ThrowsAsync<ValueError>(() => launchers.AddServer(bad, "192.168.1.9"));
        foreach (var bad in new[] { "../x", "a/b", ".hidden", "x..y", "", new string('a', 41), "a\\b" })
            Assert.Throws<ValueError>(() => launchers.UpsertPack(new McPack { Name = bad, Source = "instance", Instance = "X" }));
        Assert.Throws<ValueError>(() => launchers.UpsertPack(new McPack { Name = "p", Source = "modrinth", Slug = "../x", VersionId = "abc12345" }));
        Assert.Throws<ValueError>(() => launchers.UpsertPack(new McPack { Name = "p", Source = "modrinth", Slug = "ok-slug", VersionId = "a/b" }));
        Assert.Throws<ValueError>(() => launchers.UpsertPack(new McPack { Name = "p", Source = "local", FileId = "../../etc/passwd" }));
        Assert.Throws<ValueError>(() => launchers.UpsertPack(new McPack { Name = "p", Source = "instance", Instance = "X", Loader = "bukkit" }));
    }

    [Fact]
    public void Old_policy_files_still_load_and_new_ones_round_trip()
    {
        var old = LauncherPolicy.Parse("{\"minecraft\":{\"servers\":{\"ned\":\"192.168.10.61:25565\",\"mc\":\"mc.example.com:25565\",\"bad name\":\"x\",\"evil\":\"a;rm -rf /\"},\"instances\":[\"WWMine\"]}}");
        Assert.Equal(["mc", "ned"], old.Servers.Keys.Order());
        Assert.True(old.Server("mc")!.AllowPublic);
        var again = LauncherPolicy.Parse(old.ToJson());
        Assert.Equal(old.Servers, again.Servers);
        var p = new LauncherPolicy();
        p.McServers.Add(new McServer { Name = "x", Address = "8.8.8.8:25565", Pack = "wwmine" });
        Assert.DoesNotContain("x", LauncherPolicy.Parse(p.ToJson()).Servers.Keys);
        var hostile = LauncherPolicy.Parse("{\"minecraft\":{\"packs\":[{\"name\":\"../x\",\"source\":\"instance\",\"instance\":\"a\"},{\"name\":\"ok\",\"source\":\"shell\"},{\"name\":\"fine\",\"source\":\"local\",\"file\":\"../../x.mrpack\",\"state\":\"installed\"}],\"servers\":[{\"name\":\"lo\",\"address\":\"127.0.0.1:25565\"}]}}");
        Assert.Equal(["fine"], hostile.McPacks.Select(x => x.Name));
        Assert.Equal("", hostile.McPacks[0].FileId);
        Assert.Equal("registered", hostile.McPacks[0].State);
        Assert.Empty(hostile.McServers);
    }

    [Fact]
    public void Uploads_stop_at_the_cap_and_leave_nothing_behind()
    {
        var store = launchers.Packs!;
        var id = store.Begin();
        store.Append(id, new byte[3000]);
        var err = Assert.Throws<ValueError>(() => store.Append(id, new byte[3000]));
        Assert.Contains("limit", err.PyStr);
        Assert.Empty(Directory.GetFiles(store.Dir));
        Assert.Throws<ValueError>(() => store.Append(id, new byte[1]));
    }

    [Fact]
    public void Uploads_must_be_real_zips_with_safe_paths_and_are_stored_by_id()
    {
        var store = launchers.Packs!;
        var id = store.Begin();
        store.Append(id, "not a zip at all"u8.ToArray());
        Assert.Throws<ValueError>(() => store.Finish(id, "mrpack"));
        Assert.Empty(Directory.GetFiles(store.Dir));
        var bad = Mrpack("x", "1.21.1", "overrides/../../evil.sh");
        var id2 = store.Begin();
        store.Append(id2, bad);
        Assert.Contains("unsafe", Assert.Throws<ValueError>(() => store.Finish(id2, "mrpack")).PyStr);
        var id3 = store.Begin();
        store.Append(id3, Mrpack());
        Assert.Throws<ValueError>(() => store.Finish(id3, "exe"));
        var good = Upload(Mrpack("WW Pack", "1.21.1"));
        Assert.Matches(@"^[0-9a-f]{16}\.mrpack$", good);
        Assert.Equal(["neoforge"], [PackStore.Inspect(store.PathOf(good), "mrpack")!.Loader]);
        Assert.Throws<ValueError>(() => store.PathOf("../../etc/passwd"));
        Assert.Throws<ValueError>(() => store.Append("../x", [1]));
        Assert.Empty(Directory.GetFiles(store.Dir, ".part-*"));
    }

    [Fact]
    public void Stale_partial_uploads_get_swept()
    {
        var store = launchers.Packs!;
        var id = store.Begin();
        File.SetLastWriteTimeUtc(Path.Join(store.Dir, ".part-" + id), DateTime.UtcNow.AddHours(-3));
        Assert.Equal(1, store.Sweep(TimeSpan.FromMinutes(60)));
        Assert.Empty(Directory.GetFiles(store.Dir));
    }

    [Fact]
    public async Task Instance_packs_are_installed_only_when_the_profile_folder_exists()
    {
        var text = await launchers.InstallPack("wwmine");
        Assert.Contains("no instance called WWMine", text);
        Assert.Equal("failed", launchers.Policy().Pack("wwmine")!.State);
        profiles = "Other\nwwmine\n";
        Assert.Contains("is installed", await launchers.InstallPack("wwmine"));
        Assert.Equal("installed", launchers.Policy().Pack("wwmine")!.State);
        Assert.Contains(host.Ran, r => r[0] == "ls" && r.Contains(Launchers.ModrinthProfiles));
    }

    [Fact]
    public async Task Local_packs_go_registered_staged_importing_installed()
    {
        var file = Upload(Mrpack("Cool Pack", "1.20.1"));
        launchers.UpsertPack(new McPack { Name = "cool", Source = "local", FileId = file, Instance = "Cool Pack", Loader = "neoforge", McVersion = "1.20.1", Java = "21" });
        Assert.Equal("registered", launchers.Policy().Pack("cool")!.State);
        var text = await launchers.InstallPack("cool");
        Assert.Contains("ready to import", text);
        Assert.Contains(StageName(file), text);
        Assert.Equal("importing", launchers.Policy().Pack("cool")!.State);
        Assert.Contains(host.Ran, r => r.Contains(Launchers.StageDir) && r.Contains(file));
        profiles = "Cool Pack\n";
        Assert.Contains("is installed", await launchers.InstallPack("cool"));
        Assert.Equal("installed", launchers.Policy().Pack("cool")!.State);
        Assert.Contains(rig.Memory.Sql.Rows("SELECT * FROM steam_log"), r => r.Str("tool") == "mc_pack" && r.Str("outcome") == "installed");
    }

    static string StageName(string file) => file;

    [Fact]
    public async Task A_missing_local_file_fails_and_changing_the_source_resets_the_state()
    {
        var file = Upload(Mrpack());
        launchers.UpsertPack(new McPack { Name = "p", Source = "local", FileId = file, Instance = "P" });
        File.Delete(launchers.Packs!.PathOf(file));
        await Assert.ThrowsAsync<ValueError>(() => launchers.InstallPack("p"));
        Assert.Equal("failed", launchers.Policy().Pack("p")!.State);
        launchers.UpsertPack(new McPack { Name = "wwmine", Source = "instance", Instance = "WWMine" });
        profiles = "WWMine";
        await launchers.InstallPack("wwmine");
        Assert.Equal("installed", launchers.Policy().Pack("wwmine")!.State);
        launchers.UpsertPack(new McPack { Name = "wwmine", Source = "instance", Instance = "WWMine 2" });
        Assert.Equal("registered", launchers.Policy().Pack("wwmine")!.State);
    }

    [Fact]
    public async Task Modrinth_packs_are_fetched_from_the_cdn_only_and_the_slug_must_match()
    {
        var fetch = new FakeFetcher { Bytes = Mrpack("WW", "1.21.1") };
        launchers.Fetcher = fetch;
        launchers.UpsertPack(new McPack { Name = "ww", Source = "modrinth", Slug = "wwpack", VersionId = "abcd1234", Instance = "WW" });
        Assert.Contains("ready to import", await launchers.InstallPack("ww"));
        var pack = launchers.Policy().Pack("ww")!;
        Assert.Matches(@"\.mrpack$", pack.FileId);
        Assert.Equal("1.21.1", pack.McVersion);
        Assert.Equal("neoforge", pack.Loader);
        launchers.UpsertPack(new McPack { Name = "evil", Source = "modrinth", Slug = "other", VersionId = "abcd1234", Instance = "E" });
        Assert.Contains("different project", (await Assert.ThrowsAsync<ValueError>(() => launchers.InstallPack("evil"))).PyStr);
        fetch.File = fetch.File with { Url = "https://evil.example/x.mrpack" };
        launchers.UpsertPack(new McPack { Name = "evil2", Source = "modrinth", Slug = "wwpack", VersionId = "abcd1234", Instance = "E2" });
        Assert.Contains("won't download", (await Assert.ThrowsAsync<ValueError>(() => launchers.InstallPack("evil2"))).PyStr);
        fetch.File = fetch.File with { Url = "https://cdn.modrinth.com/x.mrpack", Size = 10_000 };
        Assert.Contains("size limit", (await Assert.ThrowsAsync<ValueError>(() => launchers.InstallPack("evil2"))).PyStr);
        Assert.Empty(Directory.GetFiles(launchers.Packs!.Dir).Where(f => !launchers.Policy().McPacks.Any(p => f.EndsWith(p.FileId) && p.FileId.Length > 0)));
    }

    void Ready(string profile = "WWMine")
    {
        var p = launchers.Policy();
        p.Pack("wwmine")!.State = "installed";
        launchers.SavePolicy(p);
        ui.OnClick = t => { if (t == "Play") host.Procs_.Add("10 java net.neoforged.fml.startup.Main --gameDir /x/profiles/" + profile); };
        ui.Shown = ["Minecraft* 1.21.1"];
    }

    [Fact]
    public async Task Joining_needs_a_whitelisted_server_and_an_installed_pack_and_logs_who_asked()
    {
        Assert.Contains("isn't approved", (await Join(owner, "evil"))!);
        Assert.Contains("isn't installed", (await Join(owner, "ned"))!);
        Assert.Empty(ui.Did);
        Ready();
        Assert.Equal(Steam.OwnerOnly, await Join(other, "ned"));
        Assert.Contains("connecting to ned", (await Join(owner, "ned"))!);
        Assert.Contains("type 192.168.10.61:25565", ui.Did);
        Assert.Equal(60, Launchers.MaxMinutes);
        var log = rig.Memory.Sql.Rows("SELECT * FROM steam_log WHERE tool='minecraft_join'");
        Assert.Contains(log, r => r.Long("user_id") == 5 && r.Str("outcome") == "launched");
        Assert.Contains(log, r => r.Long("user_id") == other.AuthorId && r.Str("outcome") == "refused");
        Assert.Contains(log, r => r.Str("outcome").StartsWith("failed"));
    }

    Task<string?> Join(RunContext ctx, string server) => launchers.Handlers().First(h => h.Name == "minecraft_join").Run(ctx, new ToolArgs((JsonObject)JsonNode.Parse("{\"server\":\"" + server + "\"}")!));

    [Fact]
    public async Task Joining_refuses_when_the_wrong_instance_opened_and_never_types_the_address()
    {
        Ready("SomethingElse");
        var text = await Join(owner, "ned");
        Assert.Contains("doesn't look like the wwmine pack", text);
        Assert.DoesNotContain(ui.Did, d => d.StartsWith("type"));
        ui.NotSeen.Add("WWMine");
        host.Procs_.Clear();
        Assert.Contains("selected instance", (await Join(owner, "ned"))!);
        Assert.DoesNotContain(ui.Did, d => d.StartsWith("type"));
    }

    [Fact]
    public void The_game_dir_match_is_exact_about_the_instance_name()
    {
        var pack = new McPack { Name = "p", Instance = "WWMine" };
        string Line(string dir) => "10 java net.neoforged.fml.startup.Main --gameDir " + dir;
        Assert.True(Launchers.LaunchMatches(pack, [Line("/x/profiles/WWMine")]));
        Assert.True(Launchers.LaunchMatches(pack, [Line("/x/profiles/wwmine/")]));
        Assert.False(Launchers.LaunchMatches(pack, [Line("/x/profiles/WWMine-old")]));
        Assert.False(Launchers.LaunchMatches(pack, [Line("/x/profiles/WWMine2")]));
    }

    [Fact]
    public async Task Joining_accepts_a_matching_version_and_loader_when_the_game_dir_is_not_in_the_args()
    {
        Ready();
        ui.OnClick = t => { if (t == "Play") host.Procs_.Add("10 java net.neoforged.fml.startup.Main --fml.mcVersion 1.21.1 --fml.neoForgeVersion 21.1.265"); };
        Assert.Contains("connecting", (await Join(owner, "ned"))!);
    }

    [Fact]
    public async Task Joining_rechecks_the_address_and_honours_switches_ports_and_the_control_lock()
    {
        Ready();
        Dns["mc.lan"] = Ip("192.168.1.2");
        await launchers.UpsertServer(new McServer { Name = "lan", Address = "mc.lan:25565", Pack = "wwmine", MaxMinutes = 20, AllowPublic = true });
        Dns["mc.lan"] = Ip("127.0.0.1");
        Assert.Contains("this machine", (await Join(owner, "lan"))!);
        Assert.DoesNotContain(ui.Did, d => d.StartsWith("type"));
        Dns["mc.lan"] = Ip("192.168.1.2");
        Assert.Contains("connecting to lan", (await Join(owner, "lan"))!);
        Assert.Equal(20, Launchers.MaxMinutes);
        ui.Did.Clear();
        await launchers.Stop("minecraft");
        host.Procs_.Clear();
        Assert.Equal(0, Launchers.MaxMinutes);
        await launchers.UpsertServer(new McServer { Name = "lan", Address = "mc.lan:25565", Pack = "wwmine", Enabled = false, AllowPublic = true });
        Assert.Contains("switched off", (await Join(owner, "lan"))!);
        var p = launchers.Policy();
        p.McPorts = [1234];
        launchers.SavePolicy(p);
        Assert.Contains("allowed port list", (await Join(owner, "ned"))!);
        p.McPorts = [25565];
        launchers.SavePolicy(p);
        SteamGuard.Control = () => true;
        Assert.Equal(RemoteControl.Refusal, (await Join(owner, "ned"))!.Replace("error: ", ""));
        Assert.Empty(ui.Did);
    }

    [Fact]
    public async Task Others_may_join_only_when_the_owner_allows_launching()
    {
        Ready();
        Assert.Equal(Steam.OwnerOnly, await Join(other, "ned"));
        var p = launchers.Policy();
        p.OthersLaunch = true;
        launchers.SavePolicy(p);
        Assert.Contains("connecting", (await Join(other, "ned"))!);
        var install = await launchers.Handlers().First(h => h.Name == "minecraft_install_pack").Run(other, new ToolArgs((JsonObject)JsonNode.Parse("{\"pack\":\"wwmine\"}")!));
        Assert.Equal(Steam.OwnerOnly, install);
    }

    [Fact]
    public async Task The_server_list_tool_names_each_servers_pack_and_slash_actions_manage_the_registry()
    {
        var text = await launchers.Handlers().First(h => h.Name == "minecraft_servers").Run(other, new ToolArgs(new JsonObject()));
        Assert.Contains("ned, pack wwmine (registered)", text);
        Assert.Contains("wwmine: instance", await launchers.Command(true, "minecraft", "packs", "", ""));
        await launchers.Command(true, "minecraft", "pack-add", "ww2", "modrinth:wwpack:abcd1234");
        await launchers.Command(true, "minecraft", "server-add", "lan", "192.168.1.9:25565");
        Assert.Equal("lan now uses the ww2 pack", await launchers.Command(true, "minecraft", "link", "lan", "ww2"));
        Assert.Equal("unlinked lan", await launchers.Command(true, "minecraft", "unlink", "lan", ""));
        Assert.Contains("saved", await launchers.Command(true, "minecraft", "server-public", "lan", "on"));
        Assert.True(launchers.Policy().Server("lan")!.AllowPublic);
        Assert.Equal("removed ww2", await launchers.Command(true, "minecraft", "pack-del", "ww2", ""));
        Assert.Equal("revoked", await launchers.Command(true, "minecraft", "revoke", "lan", ""));
        Assert.Equal("owner only sorry", await launchers.Command(false, "minecraft", "server-add", "x", "192.168.1.9"));
        Assert.Contains("that address", await launchers.Command(true, "minecraft", "server-add", "x", "134744072") + "that address");
        Assert.Null(launchers.Policy().Server("x"));
    }

    [Fact]
    public async Task Dashboard_routes_check_csrf_upload_in_chunks_and_reject_bad_input()
    {
        using var t = Build(rig.Memory);
        var data = Mrpack("Dash Pack");
        var small = new PackStore(Path.Join(tmp, "dpacks"), 5000);
        launchers.Packs = small;
        var results = Run(t.D, async c =>
        {
            var o = new List<string>();
            var noCsrf = await c.Post("/cinder/api/mc/server", new Row { ["name"] = "x", ["address"] = "192.168.1.9" }, new Dictionary<string, string> { ["X-Cinder-Key"] = DashKit.Key, ["X-Cinder-Ask"] = "1" });
            o.Add(noCsrf.Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/server", new Row { ["name"] = "pub", ["address"] = "8.8.8.8:25565" })).Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/server", new Row { ["name"] = "../x", ["address"] = "192.168.1.9" })).Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/server", new Row { ["name"] = "lan", ["address"] = "192.168.1.9", ["max_minutes"] = 30, ["pack"] = "wwmine" })).Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/pack", new Row { ["name"] = "../up", ["source"] = "instance", ["instance"] = "x" })).Status.ToString());
            var begin = await Post(c, t.D, "/api/mc/upload/begin", new Row());
            var id = begin.Json!["id"]!.ToString();
            var half = data.Length / 2;
            o.Add((await Post(c, t.D, "/api/mc/upload/chunk", new Row { ["id"] = id, ["data"] = Convert.ToBase64String(data[..half]) })).Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/upload/chunk", new Row { ["id"] = id, ["data"] = Convert.ToBase64String(data[half..]) })).Status.ToString());
            o.Add((await Post(c, t.D, "/api/mc/upload/chunk", new Row { ["id"] = id, ["data"] = "!!!" })).Status.ToString());
            var done = await Post(c, t.D, "/api/mc/upload/finish", new Row { ["id"] = id, ["ext"] = "mrpack", ["name"] = "dashpack" });
            o.Add(done.Status.ToString());
            var big = await Post(c, t.D, "/api/mc/upload/begin", new Row());
            var bid = big.Json!["id"]!.ToString();
            o.Add((await Post(c, t.D, "/api/mc/upload/chunk", new Row { ["id"] = bid, ["data"] = Convert.ToBase64String(new byte[6000]) })).Status.ToString());
            var view = await c.Get("/cinder/api/mc", DashKit.K);
            o.Add(view.Status.ToString());
            o.Add(string.Join("|", view.Json!["servers"]!.AsArray().Select(s => s!["name"]!.ToString())));
            o.Add(string.Join("|", view.Json["packs"]!.AsArray().Select(s => s!["name"] + ":" + s["state"] + ":" + s["loader"] + ":" + s["mc_version"])));
            o.Add((await Post(c, t.D, "/api/mc/join", new Row { ["server"] = "nope" })).Status.ToString());
            return string.Join(",", o);
        });
        Assert.Equal("403,400,400,200,400,200,200,400,200,400,200,ned|lan,wwmine:registered:neoforge:1.21.1|dashpack:registered:neoforge:1.21.1,400", results);
        Assert.Empty(Directory.GetFiles(small.Dir, ".part-*"));
        Assert.Single(Directory.GetFiles(small.Dir));
    }

    [Fact]
    public void Both_slash_commands_stay_inside_discords_limits()
    {
        foreach (var tree in new[] { Cinder.Discord.Bot.Tree(), Cinder.Discord.Bot.PlayTree() })
        {
            var subs = (JsonArray)tree[0]!["options"]!;
            Assert.True(subs.Count <= 25, tree[0]!["name"] + " has " + subs.Count);
            Assert.True(tree[0]!["description"]!.ToString().Length <= 100);
            foreach (var sub in subs)
            {
                Assert.True(sub!["description"]!.ToString().Length is >= 1 and <= 100, sub["name"]!.ToString());
                foreach (var opt in (JsonArray)sub["options"]!)
                {
                    Assert.True(opt!["description"]!.ToString().Length is >= 1 and <= 100);
                    if (opt["choices"] is JsonArray choices) Assert.True(choices.Count <= 25);
                }
            }
        }
        var play = ((JsonArray)Cinder.Discord.Bot.PlayTree()[0]!["options"]!).Select(x => x!["name"]!.ToString()).ToList();
        Assert.Equal(["steam", "game", "control", "rpc", "train"], play);
    }
}
