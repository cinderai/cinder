using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record RobloxPlace(long Id, string Name);

public sealed class LauncherPolicy
{
    public bool OthersLaunch { get; set; }
    public List<RobloxPlace> Places { get; set; } = new();
    public bool RobloxChat { get; set; }
    public List<McServer> McServers { get; set; } = [new() { Name = "ned", Address = "192.168.10.61:25565", Pack = "wwmine", MaxMinutes = 60, Notes = "ned's own server" }];
    public List<McPack> McPacks { get; set; } = [new() { Name = "wwmine", Source = "instance", Instance = "WWMine", Loader = "neoforge", McVersion = "1.21.1", Java = "21", Notes = "the WW server pack, ModSync wants the exact server version" }];
    public List<int> McPorts { get; set; } = [McNet.DefaultPort];
    public List<string> Instances { get; set; } = ["WWMine"];
    public bool Singleplayer { get; set; } = true;

    public Dictionary<string, string> Servers => McServers.Where(x => x.Enabled).ToDictionary(x => x.Name, x => x.Address);

    public McServer? Server(string name) => McServers.FirstOrDefault(x => x.Name == Py.Lower(Py.Strip(name)));

    public McPack? Pack(string name) => McPacks.FirstOrDefault(x => string.Equals(x.Name, Py.Strip(name), StringComparison.OrdinalIgnoreCase));

    public static LauncherPolicy Parse(string? text)
    {
        var p = new LauncherPolicy();
        if (string.IsNullOrWhiteSpace(text)) return p;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return p;
        }
        if (node is not JsonObject o) return p;
        p.OthersLaunch = o["others_launch"] is JsonValue ov && ov.TryGetValue<bool>(out var b) && b;
        if (o["roblox"] is JsonObject r)
        {
            p.RobloxChat = r["chat"] is JsonValue cv && cv.TryGetValue<bool>(out var chat) && chat;
            if (r["places"] is JsonArray arr)
            {
                foreach (var it in arr.OfType<JsonObject>())
                {
                    if (it["id"] is JsonValue iv && iv.TryGetValue<long>(out var id) && id > 0)
                        p.Places.Add(new RobloxPlace(id, Clean(it["name"]?.ToString(), "an experience")));
                }
            }
        }
        if (o["minecraft"] is JsonObject m)
        {
            if (m["ports"] is JsonArray ports)
                p.McPorts = ports.Select(x => x is JsonValue v && v.TryGetValue<int>(out var n) && n is > 0 and < 65536 ? n : 0).Where(n => n > 0).Distinct().ToList();
            if (m["packs"] is JsonArray packs)
            {
                p.McPacks = [];
                foreach (var it in packs.OfType<JsonObject>())
                    if (ParsePack(it) is { } pack && p.McPacks.All(x => !string.Equals(x.Name, pack.Name, StringComparison.OrdinalIgnoreCase))) p.McPacks.Add(pack);
            }
            if (m["servers"] is JsonObject s)
            {
                p.McServers = [];
                foreach (var (k, v) in s)
                    if (McNet.ServerName(k) is { } name && Legacy(v?.ToString()) is { } addr) p.McServers.Add(new McServer { Name = name, Address = addr, AllowPublic = true, Pack = p.McPacks.FirstOrDefault()?.Name ?? "" });
            }
            else if (m["servers"] is JsonArray list)
            {
                p.McServers = [];
                foreach (var it in list.OfType<JsonObject>())
                    if (ParseServer(it, p) is { } server && p.McServers.All(x => x.Name != server.Name)) p.McServers.Add(server);
            }
            if (m["instances"] is JsonArray ins) p.Instances = ins.Select(x => Clean(x?.ToString(), "")).Where(x => x.Length > 0).ToList();
            if (m["singleplayer"] is JsonValue sv && sv.TryGetValue<bool>(out var sp)) p.Singleplayer = sp;
        }
        return p;
    }

    static string? Legacy(string? addr)
    {
        if (addr == null || !Regex.IsMatch(addr, @"^[A-Za-z0-9.-]{1,100}(:\d{1,5})?$")) return null;
        return McNet.Split(addr) is { } hp ? McNet.Canon(hp.Host, hp.Port) : null;
    }

    static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static bool Flag(JsonObject o, string key, bool fallback) => o[key] is JsonValue v && v.TryGetValue<bool>(out var f) ? f : fallback;

    static McServer? ParseServer(JsonObject o, LauncherPolicy p)
    {
        var name = McNet.ServerName(Str(o, "name"));
        var addr = McNet.Split(Str(o, "address"));
        if (name == null || addr == null) return null;
        var allowPublic = Flag(o, "allow_public", false);
        if (McNet.Literal(addr.Value.Host, allowPublic) != null) return null;
        if (!allowPublic && !McNet.IsLiteral(addr.Value.Host)) return null;
        var max = o["max_minutes"] is JsonValue mv && mv.TryGetValue<int>(out var mm) ? Math.Clamp(mm, 1, 240) : 60;
        return new McServer { Name = name, Address = McNet.Canon(addr.Value.Host, addr.Value.Port), Enabled = Flag(o, "enabled", true), AllowPublic = allowPublic, Pack = McNet.PackName(Str(o, "pack")) ?? "", MaxMinutes = max, Notes = Clean(Str(o, "notes"), "") };
    }

    static McPack? ParsePack(JsonObject o)
    {
        var name = McNet.PackName(Str(o, "name"));
        if (name == null) return null;
        var source = Str(o, "source");
        if (source is not ("modrinth" or "local" or "instance")) return null;
        var pack = new McPack { Name = name, Source = source, Notes = Clean(Str(o, "notes"), "") };
        if (Str(o, "slug").Length > 0) pack.Slug = McNet.Slug(Str(o, "slug")) ?? "";
        if (Str(o, "version_id").Length > 0) pack.VersionId = McNet.VersionId(Str(o, "version_id")) ?? "";
        if (Str(o, "file").Length > 0) pack.FileId = PackStore.GoodFile(Str(o, "file")) ? Str(o, "file") : "";
        pack.Instance = Clean(Str(o, "instance"), "");
        var loader = Str(o, "loader");
        pack.Loader = loader is "neoforge" or "fabric" or "forge" or "quilt" ? loader : "";
        pack.McVersion = McNet.Version(Str(o, "mc_version")) ?? "";
        pack.Java = Regex.IsMatch(Str(o, "java"), @"^\d{1,2}$") ? Str(o, "java") : "";
        var state = Str(o, "state");
        pack.State = state is "registered" or "staged" or "importing" or "installed" or "failed" ? state : "registered";
        pack.Error = Clean(Str(o, "error"), "");
        pack.Sha256 = Regex.IsMatch(Str(o, "sha256"), @"^[0-9a-f]{64}$") ? Str(o, "sha256") : "";
        pack.Bytes = o["bytes"] is JsonValue bv && bv.TryGetValue<long>(out var by) && by > 0 ? by : 0;
        if (source == "modrinth" && (pack.Slug.Length == 0 || pack.VersionId.Length == 0)) return null;
        if (source == "local" && pack.FileId.Length == 0 && pack.State != "registered") pack.State = "registered";
        if (source == "instance" && pack.Instance.Length == 0) return null;
        return pack;
    }

    public static string Clean(string? text, string fallback)
    {
        var t = Regex.Replace(text ?? "", @"[^\w .'()+-]", "").Trim();
        return t.Length == 0 ? fallback : t.Length > 60 ? t[..60] : t;
    }

    public string ToJson() => new JsonObject
    {
        ["others_launch"] = OthersLaunch,
        ["roblox"] = new JsonObject
        {
            ["chat"] = RobloxChat,
            ["voice"] = false,
            ["places"] = new JsonArray(Places.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name }).ToArray()),
        },
        ["minecraft"] = new JsonObject
        {
            ["ports"] = new JsonArray(McPorts.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["servers"] = new JsonArray(McServers.Select(x => (JsonNode)new JsonObject
            {
                ["name"] = x.Name, ["address"] = x.Address, ["enabled"] = x.Enabled, ["allow_public"] = x.AllowPublic, ["pack"] = x.Pack, ["max_minutes"] = x.MaxMinutes, ["notes"] = x.Notes,
            }).ToArray()),
            ["packs"] = new JsonArray(McPacks.Select(x => (JsonNode)new JsonObject
            {
                ["name"] = x.Name, ["source"] = x.Source, ["slug"] = x.Slug, ["version_id"] = x.VersionId, ["file"] = x.FileId, ["instance"] = x.Instance, ["loader"] = x.Loader,
                ["mc_version"] = x.McVersion, ["java"] = x.Java, ["state"] = x.State, ["error"] = x.Error, ["sha256"] = x.Sha256, ["bytes"] = x.Bytes, ["notes"] = x.Notes,
            }).ToArray()),
            ["instances"] = new JsonArray(Instances.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["singleplayer"] = Singleplayer,
        },
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    public string Summary() => string.Format(CultureInfo.InvariantCulture,
        "others may launch {0}; roblox places {1}, chat {2}, voice always off; minecraft servers {3}, packs {4}, singleplayer {5}",
        OthersLaunch ? "yes" : "no", Places.Count == 0 ? "none approved" : string.Join(", ", Places.Select(x => x.Id + " " + x.Name)), RobloxChat ? "on" : "off",
        McServers.Count == 0 ? "none" : string.Join(", ", McServers.Select(x => x.Name + "=" + x.Address + (x.Enabled ? "" : " (off)"))), McPacks.Count == 0 ? "none" : string.Join(", ", McPacks.Select(x => x.Name + " " + x.State)), Singleplayer ? "on" : "off");
}

public interface ILauncherUi
{
    Task<bool> Click(string text);

    Task<bool> Seen(string text);

    Task Type(string text);

    Task Key(string key);

    Task<List<string>> Titles();
}

public sealed class DesktopUi(Desktop desktop) : ILauncherUi
{
    public async Task<bool> Click(string text)
    {
        var (_, lines) = await desktop.Capture();
        var hits = Desktop.FindText(lines, text);
        if (hits.Count == 0) return false;
        await desktop.Press(hits[0].Long("x"), hits[0].Long("y"));
        return true;
    }

    public async Task<bool> Seen(string text)
    {
        var (_, lines) = await desktop.Capture();
        return Desktop.FindText(lines, text).Count > 0;
    }

    public async Task Type(string text) => await desktop.Xdo(["type", "--delay", "20", "--", text], 20);

    public Task Key(string key) => desktop.Xdo(["key", key]);

    public async Task<List<string>> Titles()
    {
        try
        {
            return (await desktop.WindowList()).Select(w => w.Str("title")).ToList();
        }
        catch (DesktopError)
        {
            return [];
        }
    }
}

public sealed partial class Launchers : IToolGroup
{
    public const string Sober = "org.vinegarhq.Sober";
    public const string Modrinth = "com.modrinth.ModrinthApp";
    public const string SoberUnit = "cinder-sober";
    public const string ModrinthUnit = "cinder-modrinth";
    public const string FlatpakDir = Shell.Home + "/.local/share/flatpak";
    public static readonly string[] Names = ["roblox", "minecraft"];
    public static readonly HashSet<string> ToolNames = ["launcher_status", "launcher_install", "launcher_launch", "launcher_stop", "minecraft_servers", "minecraft_install_pack", "minecraft_join", "roblox_play", "roblox_join", "game_session", "game_notes", "game_note", "game_profile", "desktop_click_desc", "desktop_find", "desktop_search", "desktop_scroll_to", "desktop_close_popup"];
    public static readonly Regex Trigger = new(@"\b(roblox|sober|minecraft|modrinth|launcher|server|obby|block game)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex SoberProc = new(@"(org\.vinegarhq\.Sober|/app/bin/sober|bwrap .*-- sober\b|/proc/self/exe roblox://)", RegexOptions.Compiled);
    static readonly Regex ModrinthProc = new(@"(com\.modrinth\.ModrinthApp|modrinth-app)", RegexOptions.Compiled);
    static readonly Regex JavaProc = new(@"(net\.minecraft\.client\.main\.Main|cpw\.mods\.bootstraplauncher|net\.neoforged\.fml|net\.fabricmc\.loader)", RegexOptions.Compiled);
    static readonly Regex RobloxWin = new(@"^(roblox|sober)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex McWin = new(@"^minecraft", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly HashSet<string> ChatKeys = ["slash", "kp_divide", "t", "return", "kp_enter"];

    public static Launchers? Instance { get; set; }

    public static bool RobloxChatOn { get; set; }

    static readonly HashSet<string> RobloxKeys = ["w", "a", "s", "d", "up", "down", "left", "right", "space", "shift", "shift_l", "e", "q", "r", "f", "escape", "0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];

    public static bool Chatty(string combo)
    {
        if (OtherKind.Length == 0 || (OtherKind == "roblox" && RobloxChatOn)) return false;
        var last = combo.ToLowerInvariant().Split('+').Last().Trim();
        if (OtherKind == "roblox") return !RobloxKeys.Contains(last);
        return ChatKeys.Contains(last);
    }

    public static string OtherKind { get; set; } = "";

    public static string? TypingBlocked() => Steam.OtherNow.Length > 0 && !(OtherKind == "roblox" && RobloxChatOn) ? "I'm not typing while I'm in a game, chat stays off" : null;

    public static JsonArray SpecList() =>
    [
        global::Cinder.Core.Tools.Spec("launcher_status", "See Roblox (Sober) and Minecraft (Modrinth App) on your computer: running, logged in, what you are playing. launcher is roblox or minecraft.", new() { ["launcher"] = global::Cinder.Core.Tools.Text }),
        global::Cinder.Core.Tools.Spec("launcher_install", "Check that a game launcher is ready (roblox or minecraft). The apps come installed, this tells you what is missing.", new() { ["launcher"] = global::Cinder.Core.Tools.Text }, ["launcher"]),
        global::Cinder.Core.Tools.Spec("launcher_launch", "Start a game. launcher roblox: target is an approved experience id, or home to just open Roblox. launcher minecraft: target is the name of an approved server, or singleplayer. Only ned can ask for this.", new() { ["launcher"] = global::Cinder.Core.Tools.Text, ["target"] = global::Cinder.Core.Tools.Text }, ["launcher", "target"]),
        global::Cinder.Core.Tools.Spec("launcher_stop", "Close Roblox or Minecraft. launcher is roblox or minecraft.", new() { ["launcher"] = global::Cinder.Core.Tools.Text }, ["launcher"]),
        global::Cinder.Core.Tools.Spec("roblox_play", "Open Roblox, or hop on a Roblox game by name. game is the game's name, or empty to just open Roblox. Games ned hasn't approved yet pop up on ned's Activity screen for a yes or no first, so say you are asking ned.", new() { ["game"] = global::Cinder.Core.Tools.Text }),
        global::Cinder.Core.Tools.Spec("roblox_join", "After roblox_play opened a game or Roblox home: click through loading screens and Play buttons and decline popups (chat, voice, age, camera) until you are in. game is its name, for your notes.", new() { ["game"] = global::Cinder.Core.Tools.Text }),
        global::Cinder.Core.Tools.Spec("minecraft_servers", "List the Minecraft servers ned approved and the modpack each one needs.", []),
        global::Cinder.Core.Tools.Spec("minecraft_install_pack", "Set up an approved Minecraft modpack so it can be played. pack is its name from minecraft_servers. Only ned can ask for this.", new() { ["pack"] = global::Cinder.Core.Tools.Text }, ["pack"]),
        global::Cinder.Core.Tools.Spec("minecraft_join", "Join an approved Minecraft server with the modpack it needs. server is its name from minecraft_servers. Only ned can ask for this.", new() { ["server"] = global::Cinder.Core.Tools.Text }, ["server"]),
    ];

    readonly Steam steam;
    readonly Platform platform;
    readonly Func<double, Task> sleep;
    public const int StartTries = 30;
    public const int PlayTries = 60;

    public Launchers(Steam steam, Platform platform, ILauncherUi ui, Func<double, Task>? sleep = null)
    {
        this.steam = steam;
        this.platform = platform;
        Ui = ui;
        this.sleep = sleep ?? (s => platform.Clock.Sleep(s));
        steam.Others = this;
        Instance = this;
        Requests = new RobloxApprovals(platform.Clock.Time, () => platform.Secrets.TokenUrlSafe(9));
        PolicyFile = Path.Join(Path.GetDirectoryName(steam.Paths.PolicyFile) ?? ".", "launcher_policy.json");
    }

    public ILauncherUi Ui { get; }
    public string PolicyFile { get; set; }
    public IToolbox? Tools { get; set; }
    public ISteamHost Host => steam.Host;
    public Memory Memory => steam.Memory;

    public static string Key(string launcher) => launcher + "_on";

    public bool Enabled(string launcher) => Memory.GetState(Key(launcher)) == "1";

    public LauncherPolicy Policy()
    {
        try
        {
            var p = LauncherPolicy.Parse(platform.Files.Exists(PolicyFile) ? platform.Files.ReadText(PolicyFile) : null);
            RobloxChatOn = p.RobloxChat;
            return p;
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException or PyError)
        {
            return new LauncherPolicy();
        }
    }

    public void SavePolicy(LauncherPolicy p)
    {
        platform.Files.MakeDirs(Path.GetDirectoryName(PolicyFile) ?? ".");
        platform.Files.WriteText(PolicyFile, p.ToJson());
        RobloxChatOn = p.RobloxChat;
    }

    public IReadOnlyList<ToolSpec> Handlers() =>
    [
        new("launcher_status", "Launchers.status", [], ["launcher"], (ctx, a) => Gate(ctx, "launcher_status", a.Get("launcher"), false, () => StatusText(Py.Str(a.Get("launcher", "") ?? "")))),
        new("launcher_install", "Launchers.install", ["launcher"], [], (ctx, a) => Gate(ctx, "launcher_install", a.Get("launcher"), true, () => Install(Py.Str(a.Get("launcher"))))),
        new("launcher_launch", "Launchers.launch", ["launcher", "target"], [], (ctx, a) => Gate(ctx, "launcher_launch", a.Get("launcher") + " " + a.Get("target"), true, () => Launch(Py.Str(a.Get("launcher")), Py.Str(a.Get("target"))), true)),
        new("launcher_stop", "Launchers.stop", ["launcher"], [], (ctx, a) => Gate(ctx, "launcher_stop", a.Get("launcher"), false, () => Stop(Py.Str(a.Get("launcher"))), true)),
        new("roblox_play", "Launchers.hop", [], ["game"], (ctx, a) => Hop(ctx, Py.Str(a.Get("game", "") ?? ""))),
        new("roblox_join", "Launchers.roblox_join", [], ["game"], (ctx, a) => Gate(ctx, "roblox_join", a.Get("game", ""), false, () => Join(Py.Str(a.Get("game", "") ?? "")), true)),
        new("minecraft_servers", "Launchers.servers", [], [], (ctx, a) => Gate(ctx, "minecraft_servers", "", false, () => Task.FromResult(ServersText()))),
        new("minecraft_install_pack", "Launchers.install_pack", ["pack"], [], (ctx, a) => Gate(ctx, "minecraft_install_pack", a.Get("pack"), true, () => InstallPack(Py.Str(a.Get("pack"))))),
        new("minecraft_join", "Launchers.join", ["server"], [], (ctx, a) => Gate(ctx, "minecraft_join", a.Get("server"), true, () => Launch("minecraft", Py.Str(a.Get("server")), ctx.AuthorId), true)),
    ];

    async Task<string?> Gate(RunContext ctx, string tool, object? args, bool ownerOnly, Func<Task<string>> run, bool launching = false)
    {
        var policy = Policy();
        var allowed = ctx.Owner || (!ownerOnly && !launching) || (launching && policy.OthersLaunch && tool != "launcher_install");
        if (!allowed)
        {
            steam.Note(ctx.AuthorId, tool, args, "refused");
            return Steam.OwnerOnly;
        }
        steam.Note(ctx.AuthorId, tool, args, "ok");
        try
        {
            return await run();
        }
        catch (ValueError err)
        {
            return "error: " + err.PyStr;
        }
    }

    static string Pick(string launcher)
    {
        var name = Py.Lower(Py.Strip(launcher));
        name = name switch { "sober" => "roblox", "modrinth" => "minecraft", var o => o };
        if (name is not ("roblox" or "minecraft")) throw new ValueError("launcher is roblox or minecraft");
        return name;
    }

    string Gated(string launcher)
    {
        var name = Pick(launcher);
        if (!Enabled(name)) throw new ValueError(Py.F("%s is off right now, ned has to turn it on", name));
        return name;
    }

    public async Task<(bool Up, bool Playing, string Label)> Probe(string launcher)
    {
        var procs = await Host.Procs();
        var titles = await Ui.Titles();
        if (launcher == "roblox")
        {
            var up = procs.Any(SoberProc.IsMatch);
            var playing = up && titles.Any(t => RobloxWin.IsMatch(t) && !SteamGuard.IsLoginTitle(t));
            return (up, playing, playing ? (Memory.GetState("roblox_label") ?? "Roblox") : "");
        }
        var mcUp = procs.Any(ModrinthProc.IsMatch);
        var java = procs.Any(JavaProc.IsMatch);
        return (mcUp, java, java ? (Memory.GetState("minecraft_label") ?? "Minecraft") : "");
    }

    public async Task Refresh()
    {
        var found = "";
        var kind = "";
        foreach (var name in Names)
        {
            if (!Enabled(name)) continue;
            var (_, playing, label) = await Probe(name);
            if (playing && found.Length == 0)
            {
                found = label;
                kind = name;
            }
        }
        Steam.OtherNow = found;
        OtherKind = kind;
        Policy();
    }

    public async Task<string> StatusText(string launcher)
    {
        var names = launcher.Length == 0 ? Names : [Pick(launcher)];
        var lines = new List<string>();
        foreach (var n in names)
        {
            if (!Enabled(n))
            {
                lines.Add(n + " is off");
                continue;
            }
            var (up, playing, label) = await Probe(n);
            lines.Add(Py.F("%s: %s%s%s", n, up ? "app running" : "app closed", playing ? ", playing " + label : "", n == "roblox" ? StatsText() : ""));
        }
        await Refresh();
        return string.Join("\n", lines);
    }

    public async Task<string> Install(string launcher)
    {
        var name = Pick(launcher);
        var app = name == "roblox" ? Sober : Modrinth;
        var (code, output) = await Host.Run(["env", "FLATPAK_USER_DIR=" + FlatpakDir, "flatpak", "info", app], 20);
        if (code != 0) throw new ValueError(Py.F("%s isn't installed for me, ned has to run: sudo flatpak install flathub %s", app, app));
        return Py.F("%s is installed (%s)", name, Desktop.Short(output.Split('\n').FirstOrDefault(l => l.Contains("Version")) ?? "ok", 60));
    }

    public async Task<string> Launch(string launcher, string target, long who = 0)
    {
        var name = Gated(launcher);
        if (SteamGuard.ControlOn) throw new ValueError(RemoteControl.Refusal);
        steam.GameWantedUntil = steam.Now() + 180;
        await Refresh();
        if (Steam.Playing && !(name == "roblox" && OtherKind == "roblox")) throw new ValueError(Py.F("I'm already playing %s, stop it first", Steam.NowPlaying));
        var policy = Policy();
        if (steam.Gpu != null) await steam.Gpu.Take();
        try
        {
            var said = name == "roblox" ? await LaunchRoblox(target, policy) : await LaunchMinecraft(target, policy, who);
            if (name == "minecraft") steam.Note(who, "minecraft_join", Py.Lower(Py.Strip(target)), "launched");
            return said;
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            if (name == "minecraft") steam.Note(who, "minecraft_join", Py.Lower(Py.Strip(target)), "failed: " + Desktop.Short(err is PyError p ? p.PyStr : err.Message, 80));
            if (!Steam.Playing) await steam.GiveGpu();
            throw;
        }
    }

    bool Gpu => steam.Gpu != null;

    async Task Fresh(string unit, string flatpakId, Regex proc)
    {
        if (!Gpu || !(await Host.Procs()).Any(proc.IsMatch)) return;
        await Host.Run(["flatpak", "kill", flatpakId], 20);
        await Host.Stop(unit);
    }

    static string[] Flatpak(string app, params string[] rest) =>
        ["env", "FLATPAK_USER_DIR=" + FlatpakDir, "flatpak", "run", "--no-documents-portal", .. (app == Modrinth ? new[] { "--env=WEBKIT_DISABLE_DMABUF_RENDERER=1" } : []), app, .. rest];

    async Task<string> LaunchRoblox(string target, LauncherPolicy policy)
    {
        long id = 0;
        var home = Py.Strip(target).Length == 0 || Py.Lower(Py.Strip(target)) == "home";
        RobloxPlace place;
        if (home) place = new RobloxPlace(0, "Roblox");
        else
        {
            if (!long.TryParse(Py.Strip(target), NumberStyles.None, CultureInfo.InvariantCulture, out id)) throw new ValueError("target is the experience id from its roblox link, or home");
            place = policy.Places.FirstOrDefault(p => p.Id == id) ?? TakeOnce(id) ?? throw new ValueError("that experience isn't on ned's approved list");
        }
        Memory.SetState("roblox_label", place.Name);
        await Fresh(SoberUnit, Sober, SoberProc);
        await Host.Start(SoberUnit, home ? Flatpak(Sober) : Flatpak(Sober, Py.F("roblox://placeId=%d", id)), Gpu);
        Want(id);
        for (var i = 0; i < PlayTries; i++)
        {
            await sleep(3);
            var (_, playing, _) = await Probe("roblox");
            if (playing)
            {
                Steam.OtherNow = place.Name;
                OtherKind = "roblox";
                return home ? "roblox is open" : Py.F("%s is open in roblox. Next: roblox_join to click through loading and popups, then game_session with game set to its name", place.Name);
            }
        }
        return Py.F("I told roblox to open %s but no window yet, look at the screen (it may want a login or an update)", place.Name);
    }

    public static string? ServerAddress(LauncherPolicy policy, string target) =>
        policy.Servers.TryGetValue(Py.Lower(Py.Strip(target)), out var a) ? a : null;

    async Task<string> LaunchMinecraft(string target, LauncherPolicy policy, long who)
    {
        var key = Py.Lower(Py.Strip(target));
        McPlan? plan = null;
        string instance;
        if (key == "singleplayer")
        {
            if (!policy.Singleplayer) throw new ValueError("singleplayer is off");
            instance = policy.Instances.FirstOrDefault() ?? throw new ValueError("no minecraft instance is approved");
        }
        else
        {
            plan = await PlanJoin(key, policy);
            instance = plan.Pack.Instance;
        }
        Memory.SetState("minecraft_label", plan != null ? "Minecraft on " + key : "Minecraft singleplayer");
        await Fresh(ModrinthUnit, Modrinth, ModrinthProc);
        var procs = await Host.Procs();
        if (!procs.Any(ModrinthProc.IsMatch)) await Host.Start(ModrinthUnit, Flatpak(Modrinth), Gpu);
        if (!await Wait(() => Click(instance), StartTries)) throw new ValueError(Py.F("I couldn't find the %s instance in the modrinth app, look at the screen", instance));
        await sleep(2);
        if (!await Ui.Seen(instance)) throw new ValueError(Py.F("I clicked %s but can't tell it is the selected instance, look at the screen", instance));
        if (!await Wait(() => Click("Play"), 10)) throw new ValueError("I couldn't find the Play button");
        var ready = false;
        for (var i = 0; i < PlayTries * 3 && !ready; i++)
        {
            await sleep(3);
            ready = (await Host.Procs()).Any(JavaProc.IsMatch) && (await Ui.Titles()).Any(McWin.IsMatch);
        }
        if (!ready) throw new ValueError("minecraft didn't open in time, it is slow without a gpu, look at the screen");
        if (plan != null && !LaunchMatches(plan.Pack, await Host.Procs())) throw new ValueError(Py.F("what opened doesn't look like the %s pack, not joining, look at the screen", plan.Pack.Name));
        await sleep(20);
        if (plan == null)
        {
            Steam.OtherNow = "Minecraft singleplayer";
            OtherKind = "minecraft";
            MaxMinutes = 0;
            return "minecraft is open on the title screen, pick a world under Singleplayer";
        }
        var again = await McNet.Resolved(plan.Host, plan.Server.AllowPublic, Resolver);
        if (again != null) throw new ValueError("the server address changed since it was approved: " + again);
        var joined = await Wait(() => Click("Multiplayer"), 10) && await Wait(() => Click("Direct Connection"), 10);
        if (!joined) throw new ValueError("minecraft is open but I couldn't reach the Direct Connection screen, look at the screen");
        await Ui.Key("ctrl+a");
        await Ui.Type(plan.Address);
        if (!await Wait(() => Click("Join Server"), 10)) await Ui.Key("Return");
        Steam.OtherNow = "Minecraft on " + key;
        OtherKind = "minecraft";
        MaxMinutes = plan.Server.MaxMinutes;
        return Py.F("minecraft is open and connecting to %s, look at the screen", key);
    }

    public static int MaxMinutes { get; set; }

    Task<bool> Click(string text) => Ui.Click(text);

    async Task<bool> Wait(Func<Task<bool>> attempt, int tries)
    {
        for (var i = 0; i < tries; i++)
        {
            if (await attempt()) return true;
            await sleep(3);
        }
        return false;
    }

    public async Task<string> Stop(string launcher)
    {
        var name = Pick(launcher);
        if (name == "roblox")
        {
            Unwant();
            await Host.Run(["flatpak", "kill", Sober], 20);
            await Host.Stop(SoberUnit);
        }
        else
        {
            await Host.Run(["/bin/bash", "-c", "pkill -TERM -f '[n]et.minecraft.client.main.Main|[b]ootstraplauncher'; pkill -TERM -f '[o]rg.neoforged'; true"], 20);
            await sleep(3);
            await Host.Run(["flatpak", "kill", Modrinth], 20);
            await Host.Stop(ModrinthUnit);
        }
        steam.Session?.Cancel("stopped");
        MaxMinutes = 0;
        Steam.OtherNow = "";
        OtherKind = "";
        if (!Steam.Playing) await steam.GiveGpu();
        return "closed " + name;
    }

    public async Task<string> OpenLogin(string launcher)
    {
        var name = Pick(launcher);
        SteamGuard.Until = steam.Now() + Steam.LoginWindowSeconds;
        var procs = await Host.Procs();
        if (name == "roblox" && !procs.Any(SoberProc.IsMatch)) await Host.Start(SoberUnit, Flatpak(Sober));
        if (name == "minecraft" && !procs.Any(ModrinthProc.IsMatch)) await Host.Start(ModrinthUnit, Flatpak(Modrinth));
        return Py.F("opened %s, her screen is hidden from her now. use the screen view and keyboard on the card to log in, then end the login", name);
    }

    public async Task<string> KillAll()
    {
        foreach (var n in Names) await Stop(n);
        return "closed roblox and minecraft";
    }

    public async Task<string> Command(bool owner, string launcher, string action, string target, string value)
    {
        var name = Pick(launcher);
        if (action == "status") return Py.F("%s is %s", name, Enabled(name) ? "on" : "off") + "\n" + (Enabled(name) ? await StatusText(name) : "") + "\n" + Policy().Summary();
        if (!owner) return "owner only sorry";
        var policy = Policy();
        try
        {
            switch (action)
            {
                case "on" or "off":
                    Memory.SetState(Key(name), action == "on" ? "1" : "0");
                    if (action == "off") await Stop(name);
                    return name + " " + action;
                case "policy": return policy.Summary();
                case "launch" or "join": return await Launch(name, target);
                case "stop": return await Stop(name);
                case "install": return await Install(name);
                case "login": return await OpenLogin(name);
                case "chat":
                    policy.RobloxChat = value is "on" or "true" or "yes";
                    SavePolicy(policy);
                    return Py.F("roblox chat %s (voice stays off no matter what)", policy.RobloxChat ? "on" : "off");
                case "approve":
                    if (name == "roblox")
                    {
                        var id = long.Parse(target, NumberStyles.None, CultureInfo.InvariantCulture);
                        policy.Places.RemoveAll(p => p.Id == id);
                        policy.Places.Add(new RobloxPlace(id, string.IsNullOrWhiteSpace(value) ? "experience " + id : value));
                        SavePolicy(policy);
                        return "approved";
                    }
                    return await AddServer(target, value);
                case "revoke":
                    if (name == "roblox") policy.Places.RemoveAll(p => p.Id.ToString(CultureInfo.InvariantCulture) == target);
                    else return RemoveServer(target);
                    SavePolicy(policy);
                    return "revoked";
                case "servers" or "packs" or "server-add" or "server-del" or "server-public" or "pack-add" or "pack-del" or "link" or "unlink" or "install-pack" or "pack-done" or "ports":
                    if (name != "minecraft") return "that is for minecraft";
                    return await McCommand(action, target, value);
            }
        }
        catch (Exception err) when (err is ValueError or FormatException or OverflowException)
        {
            return err is ValueError v ? v.PyStr : "that target looks wrong";
        }
        return "say status, on, off, launch, stop, install, login, chat, approve, revoke or policy";
    }

}
