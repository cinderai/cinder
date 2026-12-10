using System.Net;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record McPlan(McServer Server, McPack Pack, string Host, string Address);

public sealed record ModrinthFile(string ProjectId, string Slug, string Url, string FileName, string Sha512, long Size, string McVersion, string Loader);

public interface IPackFetcher
{
    Task<ModrinthFile> Version(string versionId);

    Task Download(ModrinthFile file, string dest, long cap);
}

public sealed partial class Launchers
{
    public static readonly string ModrinthProfiles = Environment.GetEnvironmentVariable("MC_PROFILES_DIR") is { Length: > 0 } custom ? custom : Shell.Home + "/.var/app/com.modrinth.ModrinthApp/data/ModrinthApp/profiles";
    public const string StageDir = Shell.Home + "/packs";
    public static readonly string[] LoaderWords = ["neoforge", "fabric", "forge", "quilt"];

    public Func<string, Task<IPAddress[]>> Resolver { get; set; } = McNet.SystemResolve;
    public PackStore? Packs { get; set; }
    public IPackFetcher? Fetcher { get; set; }

    static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");

    public async Task<McPlan> PlanJoin(string serverName, LauncherPolicy policy)
    {
        var server = policy.Server(serverName) ?? throw new ValueError(Py.F("that server isn't approved, approved: %s", policy.Servers.Count == 0 ? "none" : string.Join(", ", policy.Servers.Keys)));
        if (!server.Enabled) throw new ValueError("that server is switched off");
        var hp = McNet.Split(server.Address) ?? throw new ValueError("that server's address is malformed");
        if (!policy.McPorts.Contains(hp.Port)) throw new ValueError(Py.F("port %d isn't on the allowed port list", hp.Port));
        if (await McNet.Resolved(hp.Host, server.AllowPublic, Resolver) is { } why) throw new ValueError(why);
        var pack = policy.Pack(server.Pack) ?? throw new ValueError("that server has no modpack linked, link one first");
        if (pack.State != "installed") throw new ValueError(Py.F("the %s pack isn't installed (%s), install it first", pack.Name, pack.State));
        if (pack.Instance.Length == 0) throw new ValueError("the pack has no instance name");
        return new McPlan(server, pack, hp.Host, McNet.Canon(hp.Host, hp.Port));
    }

    public static bool LaunchMatches(McPack pack, IEnumerable<string> procs)
    {
        var java = procs.Where(l => Regex.IsMatch(l, @"(net\.minecraft\.client\.main\.Main|cpw\.mods\.bootstraplauncher|net\.neoforged\.fml|net\.fabricmc\.loader)")).ToList();
        if (java.Count == 0) return false;
        var dir = new Regex("/profiles/" + Regex.Escape(pack.Instance) + "(?=$|[\\s\"'/])", RegexOptions.IgnoreCase);
        if (java.Any(l => dir.IsMatch(l))) return true;
        if (pack.McVersion.Length == 0 && pack.Loader.Length == 0) return false;
        return java.Any(l =>
        {
            var low = l.ToLowerInvariant();
            return (pack.McVersion.Length == 0 || low.Contains(pack.McVersion)) && (pack.Loader.Length == 0 || low.Contains(pack.Loader)) && (pack.McVersion.Length > 0 || pack.Loader.Length > 0);
        });
    }

    public string ServersText()
    {
        var p = Policy();
        if (p.McServers.Count == 0) return "no servers are approved";
        return string.Join("\n", p.McServers.Select(s =>
        {
            var pack = p.Pack(s.Pack);
            return Py.F("%s%s, pack %s, up to %d min per session", s.Name, s.Enabled ? "" : " (off)", pack == null ? "none linked" : pack.Name + " (" + pack.State + ")", s.MaxMinutes);
        }));
    }

    string PacksText()
    {
        var p = Policy();
        if (p.McPacks.Count == 0) return "no packs are registered";
        return string.Join("\n", p.McPacks.Select(k => Py.F("%s: %s, %s %s %s, %s%s", k.Name, k.Source, k.Loader.Length > 0 ? k.Loader : "loader?", k.McVersion.Length > 0 ? k.McVersion : "mc?", k.Java.Length > 0 ? "java " + k.Java : "", k.State, k.Error.Length > 0 ? " (" + k.Error + ")" : "")));
    }

    public async Task<string> UpsertServer(McServer input)
    {
        var policy = Policy();
        var name = McNet.ServerName(input.Name) ?? throw new ValueError("server names are 1-32 letters, numbers, - or _");
        var hp = McNet.Split(input.Address) ?? throw new ValueError("the address looks wrong, use host:port with a dotted ip or a name");
        if (!policy.McPorts.Contains(hp.Port)) throw new ValueError(Py.F("port %d isn't on the allowed port list (%s)", hp.Port, string.Join(", ", policy.McPorts)));
        if (!input.AllowPublic && !McNet.IsLiteral(hp.Host)) throw new ValueError("a host name can redirect through DNS SRV records, so use the LAN IP, or tick public for a name you trust");
        if (await McNet.Resolved(hp.Host, input.AllowPublic, Resolver) is { } why) throw new ValueError(why);
        var pack = "";
        if (input.Pack.Length > 0)
        {
            var found = policy.Pack(input.Pack) ?? throw new ValueError("that pack isn't registered");
            pack = found.Name;
        }
        var server = policy.McServers.FirstOrDefault(x => x.Name == name);
        if (server == null) policy.McServers.Add(server = new McServer { Name = name });
        server.Address = McNet.Canon(hp.Host, hp.Port);
        server.Enabled = input.Enabled;
        server.AllowPublic = input.AllowPublic;
        server.Pack = pack;
        server.MaxMinutes = Math.Clamp(input.MaxMinutes, 1, 240);
        server.Notes = Regex.Replace(input.Notes ?? "", @"[^\w .,'()+:-]", "").Trim();
        if (server.Notes.Length > 120) server.Notes = server.Notes[..120];
        SavePolicy(policy);
        steam.Note(0, "mc_server", name, "saved");
        return Py.F("saved %s at %s", name, server.Address);
    }

    public Task<string> AddServer(string name, string address)
    {
        var existing = Policy().Server(name);
        return UpsertServer(new McServer { Name = name, Address = address, Pack = existing?.Pack ?? "", AllowPublic = existing?.AllowPublic ?? false, Enabled = true, MaxMinutes = existing?.MaxMinutes ?? 60, Notes = existing?.Notes ?? "" });
    }

    public string RemoveServer(string name)
    {
        var policy = Policy();
        var n = McNet.ServerName(name) ?? "";
        if (policy.McServers.RemoveAll(x => x.Name == n) == 0) return "no such server";
        SavePolicy(policy);
        steam.Note(0, "mc_server", n, "removed");
        return "revoked";
    }

    public string UpsertPack(McPack input)
    {
        var policy = Policy();
        var name = McNet.PackName(input.Name) ?? throw new ValueError("pack names are letters, numbers, spaces, . _ - up to 40");
        if (input.Source is not ("modrinth" or "local" or "instance")) throw new ValueError("source is modrinth, local or instance");
        if (input.Loader.Length > 0 && !LoaderWords.Contains(input.Loader)) throw new ValueError("loader is neoforge, fabric, forge or quilt");
        if (input.McVersion.Length > 0 && McNet.Version(input.McVersion) == null) throw new ValueError("the minecraft version looks wrong");
        if (input.Java.Length > 0 && !Regex.IsMatch(input.Java, @"^\d{1,2}$")) throw new ValueError("java is a number like 21");
        var pack = policy.Pack(name);
        var fresh = pack == null;
        if (pack == null) policy.McPacks.Add(pack = new McPack { Name = name });
        var changed = fresh || pack.Source != input.Source || pack.Slug != input.Slug || pack.VersionId != input.VersionId || pack.Instance != input.Instance || (input.FileId.Length > 0 && pack.FileId != input.FileId);
        switch (input.Source)
        {
            case "modrinth":
                pack.Slug = McNet.Slug(input.Slug) ?? throw new ValueError("the modrinth project slug looks wrong");
                pack.VersionId = McNet.VersionId(input.VersionId) ?? throw new ValueError("the modrinth version id looks wrong");
                break;
            case "local":
                if (input.FileId.Length > 0)
                {
                    if (!PackStore.GoodFile(input.FileId) || Packs == null || !File.Exists(Packs.PathOf(input.FileId))) throw new ValueError("that pack file isn't in the packs folder, upload it first");
                    pack.FileId = input.FileId;
                }
                else if (pack.FileId.Length == 0) throw new ValueError("upload the .mrpack or .zip first");
                break;
            default:
                if (Regex.Replace(input.Instance, @"[^\w .'()+-]", "").Trim().Length == 0) throw new ValueError("name the instance as it is in the modrinth app");
                break;
        }
        pack.Source = input.Source;
        pack.Instance = Regex.Replace(input.Instance, @"[^\w .'()+-]", "").Trim();
        if (pack.Instance.Length > 60) pack.Instance = pack.Instance[..60];
        if (pack.Instance.Length == 0) pack.Instance = name;
        pack.Loader = input.Loader;
        pack.McVersion = input.McVersion;
        pack.Java = input.Java;
        pack.Notes = Regex.Replace(input.Notes ?? "", @"[^\w .,'()+:-]", "").Trim();
        if (changed)
        {
            pack.State = "registered";
            pack.Error = "";
        }
        SavePolicy(policy);
        steam.Note(0, "mc_pack", name, "saved");
        return Py.F("saved pack %s (%s)", name, pack.State);
    }

    public string RemovePack(string name)
    {
        var policy = Policy();
        var pack = policy.Pack(name);
        if (pack == null) return "no such pack";
        policy.McPacks.Remove(pack);
        foreach (var s in policy.McServers.Where(s => string.Equals(s.Pack, pack.Name, StringComparison.OrdinalIgnoreCase))) s.Pack = "";
        if (pack.FileId.Length > 0 && policy.McPacks.All(x => x.FileId != pack.FileId)) Packs?.Delete(pack.FileId);
        SavePolicy(policy);
        steam.Note(0, "mc_pack", pack.Name, "removed");
        return "removed " + pack.Name;
    }

    public string Link(string server, string pack)
    {
        var policy = Policy();
        var s = policy.Server(server) ?? throw new ValueError("that server isn't approved");
        if (pack.Length == 0) s.Pack = "";
        else s.Pack = (policy.Pack(pack) ?? throw new ValueError("that pack isn't registered")).Name;
        SavePolicy(policy);
        steam.Note(0, "mc_link", s.Name + ">" + s.Pack, "saved");
        return s.Pack.Length == 0 ? "unlinked " + s.Name : Py.F("%s now uses the %s pack", s.Name, s.Pack);
    }

    public async Task<bool> ProfileExists(string instance)
    {
        var (code, output) = await Host.Run(["ls", "-1", "--", ModrinthProfiles], 15);
        if (code != 0) return false;
        var want = Norm(instance);
        return want.Length > 0 && output.Split('\n').Any(l => Norm(l.Trim()) == want);
    }

    public async Task<string> InstallPack(string name)
    {
        var policy = Policy();
        var pack = policy.Pack(name) ?? throw new ValueError("that pack isn't registered");
        if (SteamGuard.ControlOn) throw new ValueError(RemoteControl.Refusal);
        void Save(string state, string error = "")
        {
            pack.State = state;
            pack.Error = error;
            SavePolicy(policy);
            steam.Note(0, "mc_pack", pack.Name, state);
        }
        try
        {
            if (pack.State is "registered" or "failed")
            {
                if (pack.Source == "modrinth" && pack.FileId.Length == 0) await Fetch(pack);
                if (pack.Source == "local" && (pack.FileId.Length == 0 || Packs == null || !File.Exists(Packs.PathOf(pack.FileId)))) throw new ValueError("the pack file is missing, upload it again");
                if (pack.Source != "instance") Save("staged");
            }
            var where = "";
            if (pack.Source != "instance" && pack.State is "staged" or "importing" && Packs != null && pack.FileId.Length > 0)
            {
                var src = Packs.PathOf(pack.FileId);
                var (code, _) = await Host.Run(["/bin/bash", "-c", "mkdir -p \"$1\" && cp -f -- \"$2\" \"$1/$3\" && chmod 644 \"$1/$3\"", "stage", StageDir, src, pack.FileId], 120);
                where = code == 0 ? StageDir + "/" + pack.FileId : src;
            }
            if (await ProfileExists(pack.Instance))
            {
                Save("installed");
                return Py.F("%s is installed, instance %s exists in the modrinth app", pack.Name, pack.Instance);
            }
            if (pack.Source == "instance")
            {
                Save("failed", "instance " + pack.Instance + " not in the app");
                return Py.F("there is no instance called %s in her modrinth app yet. create it there (Take control on the dashboard), then install again", pack.Instance);
            }
            Save("importing");
            return Py.F("%s is ready to import. in her modrinth app: Add instance, From file, pick %s (name it %s), then run install-pack again", pack.Name, where, pack.Instance);
        }
        catch (ValueError err)
        {
            Save("failed", Desktop.Short(err.PyStr, 80));
            throw;
        }
    }

    async Task Fetch(McPack pack)
    {
        if (Fetcher == null || Packs == null) throw new ValueError("downloading from modrinth isn't set up here, upload the .mrpack instead");
        var file = await Fetcher.Version(pack.VersionId);
        if (!string.Equals(file.Slug, pack.Slug, StringComparison.OrdinalIgnoreCase) && !string.Equals(file.ProjectId, pack.Slug, StringComparison.Ordinal)) throw new ValueError("that version belongs to a different project than the slug says");
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "cdn.modrinth.com" || !file.FileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) throw new ValueError("modrinth gave a file I won't download");
        if (file.Size > Packs.Cap) throw new ValueError("that pack is over the size limit");
        var id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) + ".mrpack";
        Directory.CreateDirectory(Packs.Dir);
        var dest = Packs.PathOf(id);
        try
        {
            await Fetcher.Download(file, dest, Packs.Cap);
            var info = PackStore.Inspect(dest, "mrpack");
            pack.FileId = id;
            pack.Bytes = new FileInfo(dest).Length;
            if (pack.McVersion.Length == 0) pack.McVersion = McNet.Version(info?.McVersion ?? file.McVersion) ?? "";
            if (pack.Loader.Length == 0) pack.Loader = LoaderWords.Contains(info?.Loader ?? file.Loader) ? info?.Loader ?? file.Loader : "";
        }
        catch
        {
            if (File.Exists(dest)) File.Delete(dest);
            throw;
        }
    }

    async Task<string> McCommand(string action, string target, string value)
    {
        var policy = Policy();
        switch (action)
        {
            case "servers": return ServersText();
            case "packs": return PacksText();
            case "server-add": return await AddServer(target, value);
            case "server-del": return RemoveServer(target);
            case "server-public":
            {
                var s = policy.Server(target) ?? throw new ValueError("that server isn't approved");
                return await UpsertServer(new McServer { Name = s.Name, Address = s.Address, Enabled = s.Enabled, AllowPublic = value is "on" or "true" or "yes", Pack = s.Pack, MaxMinutes = s.MaxMinutes, Notes = s.Notes });
            }
            case "pack-add":
            {
                var parts = value.Split(':');
                var pack = new McPack { Name = target };
                if (parts[0] == "modrinth" && parts.Length >= 3) (pack.Source, pack.Slug, pack.VersionId) = ("modrinth", parts[1], parts[2]);
                else if (parts[0] == "instance" && parts.Length >= 2) (pack.Source, pack.Instance) = ("instance", string.Join(":", parts[1..]));
                else throw new ValueError("value is modrinth:<slug>:<version id> or instance:<name>; upload .mrpack files on the dashboard");
                return UpsertPack(pack);
            }
            case "pack-del": return RemovePack(target);
            case "link": return Link(target, value);
            case "unlink": return Link(target, "");
            case "install-pack" or "pack-done": return await InstallPack(target);
            case "ports":
            {
                var ports = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => int.TryParse(x, out var n) && n is > 0 and < 65536 ? n : 0).Where(n => n > 0).Distinct().ToList();
                if (ports.Count == 0) throw new ValueError("give ports like 25565,25566");
                policy.McPorts = ports;
                SavePolicy(policy);
                return "allowed ports: " + string.Join(", ", ports);
            }
        }
        return "unknown action";
    }
}

public sealed class ModrinthFetcher(HttpClient? http = null) : IPackFetcher
{
    readonly HttpClient http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

    public async Task<ModrinthFile> Version(string versionId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.modrinth.com/v2/version/" + Uri.EscapeDataString(versionId));
        req.Headers.UserAgent.ParseAdd("cinder-bot/1");
        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode) throw new ValueError("modrinth doesn't know that version id");
        var v = System.Text.Json.Nodes.JsonNode.Parse(await res.Content.ReadAsStringAsync()) as System.Text.Json.Nodes.JsonObject ?? throw new ValueError("modrinth sent something odd");
        var files = v["files"] as System.Text.Json.Nodes.JsonArray ?? [];
        var file = files.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(f => f["primary"]?.GetValue<bool>() == true) ?? files.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault() ?? throw new ValueError("that version has no file");
        var projectId = v["project_id"]?.ToString() ?? "";
        var slug = "";
        using (var preq = new HttpRequestMessage(HttpMethod.Get, "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId)))
        {
            preq.Headers.UserAgent.ParseAdd("cinder-bot/1");
            using var pres = await http.SendAsync(preq);
            if (pres.IsSuccessStatusCode && System.Text.Json.Nodes.JsonNode.Parse(await pres.Content.ReadAsStringAsync()) is System.Text.Json.Nodes.JsonObject p) slug = p["slug"]?.ToString() ?? "";
        }
        var games = v["game_versions"] as System.Text.Json.Nodes.JsonArray;
        var loaders = v["loaders"] as System.Text.Json.Nodes.JsonArray;
        return new ModrinthFile(projectId, slug, file["url"]?.ToString() ?? "", file["filename"]?.ToString() ?? "", (file["hashes"] as System.Text.Json.Nodes.JsonObject)?["sha512"]?.ToString() ?? "", file["size"]?.GetValue<long>() ?? 0,
            games?.FirstOrDefault()?.ToString() ?? "", loaders?.FirstOrDefault(l => l?.ToString() is "neoforge" or "fabric" or "forge" or "quilt")?.ToString() ?? "");
    }

    public async Task Download(ModrinthFile file, string dest, long cap)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, file.Url);
        req.Headers.UserAgent.ParseAdd("cinder-bot/1");
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        if (!res.IsSuccessStatusCode) throw new ValueError("the download failed");
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA512);
        long total = 0;
        await using (var input = await res.Content.ReadAsStreamAsync())
        await using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buf = new byte[81920];
            int n;
            while ((n = await input.ReadAsync(buf)) > 0)
            {
                total += n;
                if (total > cap) throw new ValueError("the download is over the size limit");
                hash.AppendData(buf, 0, n);
                await output.WriteAsync(buf.AsMemory(0, n));
            }
        }
        if (file.Sha512.Length > 0 && !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), file.Sha512, StringComparison.OrdinalIgnoreCase)) throw new ValueError("the download didn't match modrinth's checksum");
    }
}
