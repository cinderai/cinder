using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public const int ChunkBody = 8 * 1024 * 1024;

    static Row McServerRow(McServer s) => new() { ["name"] = s.Name, ["address"] = s.Address, ["enabled"] = s.Enabled, ["allow_public"] = s.AllowPublic, ["pack"] = s.Pack, ["max_minutes"] = (long)s.MaxMinutes, ["notes"] = s.Notes };

    static Row McPackRow(McPack p) => new()
    {
        ["name"] = p.Name, ["source"] = p.Source, ["slug"] = p.Slug, ["version_id"] = p.VersionId, ["instance"] = p.Instance, ["loader"] = p.Loader, ["mc_version"] = p.McVersion,
        ["java"] = p.Java, ["state"] = p.State, ["error"] = p.Error, ["bytes"] = p.Bytes, ["has_file"] = p.FileId.Length > 0, ["notes"] = p.Notes,
    };

    Row McView(Launchers l)
    {
        var p = l.Policy();
        return new Row
        {
            ["servers"] = p.McServers.Select(McServerRow).ToList(),
            ["packs"] = p.McPacks.Select(McPackRow).ToList(),
            ["ports"] = p.McPorts.Select(x => (object?)(long)x).ToList(),
            ["cap_mb"] = (l.Packs?.Cap ?? PackStore.DefaultCap) / (1024 * 1024),
            ["on"] = l.Enabled("minecraft"),
            ["log"] = (Steam.Instance?.Recent(60) ?? []).Where(r => r.Str("tool").StartsWith("minecraft_") || r.Str("tool").StartsWith("mc_")).Take(20).Select(r => new Row { ["ts"] = r.Get("ts"), ["tool"] = r.Get("tool"), ["who"] = r.Get("user_id") ?? r.Get("user"), ["args"] = r.Get("args"), ["outcome"] = r.Get("outcome") }).ToList(),
        };
    }

    public Task<Reply> McTab(Req req) => Task.FromResult(Answer(McView(LaunchersOrFail())));

    static string One(JsonObject data, string key, int max = 200)
    {
        var raw = Get(data, key);
        if (raw is null) return "";
        if (raw is not string s) throw new Fail(400, Py.F("%s must be text", key));
        s = Py.Strip(s);
        if (s.Length > max) throw new Fail(400, Py.F("%s is too long", key));
        return s;
    }

    static bool Opt(JsonObject data, string key, bool fallback) => data[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    async Task<Reply> McRun(Func<Task<string>> run)
    {
        try
        {
            return Answer(new Row { ["ok"] = true, ["text"] = await run() });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
        catch (HttpRequestException)
        {
            throw new Fail(502, "couldn't reach modrinth");
        }
    }

    public Task<Reply> McServerSet(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        long max = 60;
        if (d.ContainsKey("max_minutes")) max = Py.Int(Get(d, "max_minutes"));
        return McRun(() => l.UpsertServer(new McServer { Name = One(d, "name"), Address = One(d, "address"), Enabled = Opt(d, "enabled", true), AllowPublic = Opt(d, "allow_public", false), Pack = One(d, "pack"), MaxMinutes = (int)Math.Clamp(max, 1, 240), Notes = One(d, "notes", 120) }));
    }

    public Task<Reply> McServerDel(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => Task.FromResult(l.RemoveServer(One(d, "name"))));
    }

    public Task<Reply> McPackSet(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => Task.FromResult(l.UpsertPack(new McPack
        {
            Name = One(d, "name"), Source = One(d, "source"), Slug = One(d, "slug"), VersionId = One(d, "version_id"), FileId = One(d, "file"), Instance = One(d, "instance"), Loader = One(d, "loader"),
            McVersion = One(d, "mc_version"), Java = One(d, "java"), Notes = One(d, "notes", 120),
        })));
    }

    public Task<Reply> McPackDel(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => Task.FromResult(l.RemovePack(One(d, "name"))));
    }

    public Task<Reply> McLinkSet(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => Task.FromResult(l.Link(One(d, "server"), One(d, "pack"))));
    }

    public Task<Reply> McInstall(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => l.InstallPack(One(d, "name")));
    }

    public Task<Reply> McJoin(Req req)
    {
        var l = LaunchersOrFail();
        var d = Body(req);
        return McRun(() => l.Launch("minecraft", One(d, "server")));
    }

    PackStore PacksOrFail() => LaunchersOrFail().Packs ?? throw new Fail(503, "pack uploads aren't set up here");

    public Task<Reply> McUploadBegin(Req req)
    {
        var packs = PacksOrFail();
        Body(req);
        try
        {
            return Task.FromResult(Answer(new Row { ["ok"] = true, ["id"] = packs.Begin(), ["cap"] = packs.Cap }));
        }
        catch (IOException)
        {
            throw new Fail(500, "couldn't make the packs folder");
        }
    }

    public Task<Reply> McUploadChunk(Req req)
    {
        var packs = PacksOrFail();
        var d = Body(req);
        byte[] chunk;
        try
        {
            chunk = Convert.FromBase64String(One(d, "data", ChunkBody));
        }
        catch (FormatException)
        {
            throw new Fail(400, "bad chunk");
        }
        try
        {
            return Task.FromResult(Answer(new Row { ["ok"] = true, ["size"] = packs.Append(One(d, "id", 32), chunk) }));
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
    }

    public Task<Reply> McUploadFinish(Req req)
    {
        var l = LaunchersOrFail();
        var packs = PacksOrFail();
        var d = Body(req);
        var id = One(d, "id", 32);
        var ext = Py.Lower(One(d, "ext", 8)).TrimStart('.');
        return McRun(() =>
        {
            var (fileId, bytes, sha, info) = packs.Finish(id, ext);
            try
            {
                var name = One(d, "name");
                var current = l.Policy().Pack(name);
                var pack = new McPack
                {
                    Name = name, Source = "local", FileId = fileId, Instance = One(d, "instance").Length > 0 ? One(d, "instance") : current?.Instance.Length > 0 ? current.Instance : info?.Name ?? "",
                    Loader = One(d, "loader").Length > 0 ? One(d, "loader") : info?.Loader ?? current?.Loader ?? "", McVersion = One(d, "mc_version").Length > 0 ? One(d, "mc_version") : McNet.Version(info?.McVersion) ?? current?.McVersion ?? "",
                    Java = One(d, "java").Length > 0 ? One(d, "java") : current?.Java ?? "", Notes = One(d, "notes", 120),
                };
                var text = l.UpsertPack(pack);
                var policy = l.Policy();
                if (policy.Pack(name) is { } saved)
                {
                    saved.Sha256 = sha;
                    saved.Bytes = bytes;
                    l.SavePolicy(policy);
                    if (current != null && current.FileId.Length > 0 && current.FileId != fileId && policy.McPacks.All(x => x.FileId != current.FileId)) packs.Delete(current.FileId);
                }
                return Task.FromResult(text + Py.F(" (%d MB, sha256 %s)", bytes / (1024 * 1024), sha[..12]));
            }
            catch
            {
                packs.Delete(fileId);
                throw;
            }
        });
    }
}
