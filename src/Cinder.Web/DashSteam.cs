using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    Steam SteamOrFail() => Steam.Instance ?? throw new Fail(503, "steam isn't set up here");

    static string Said(object? v) => v is null ? "" : Py.Str(v);

    public async Task<Reply> SteamTab(Req req)
    {
        var steam = SteamOrFail();
        var policy = steam.Policy();
        var on = steam.Enabled;
        Row view = new() { ["on"] = on, ["policy"] = PolicyRow(policy), ["summary"] = policy.Summary(), ["playing"] = Steam.NowPlaying, ["login_open"] = SteamGuard.IsLoginOpen(steam.Now()) };
        if (on)
        {
            var s = await steam.Status();
            view["up"] = s.Up;
            view["logged_in"] = s.LoggedIn;
            view["account"] = s.Account;
            view["login_window"] = s.LoginWindow;
            view["free_gb"] = Math.Round(s.Free / 1073741824.0, 1);
            view["used_gb"] = Math.Round(s.Used / 1073741824.0, 1);
            view["games"] = s.Apps.Select(a => new Row { ["appid"] = a.AppId, ["name"] = a.Name, ["state"] = a.State, ["percent"] = (long)a.Percent }).ToList();
            var session = steam.Session;
            view["session"] = session == null ? null : new Row { ["goal"] = session.Goal, ["done"] = session.Done, ["reason"] = session.Reason, ["steps"] = (long)session.Steps, ["ends"] = session.Ends, ["profile"] = session.Profile };
        }
        if (steam.Fast != null)
        {
            view["fast"] = steam.Fast.Perception.Health(steam.Reflex?.Stats());
            view["profiles"] = steam.ProfileNames().Select(x => (object?)x).ToList();
        }
        view["log"] = steam.Recent(15).Select(r => new Row { ["ts"] = r.Get("ts"), ["tool"] = r.Get("tool"), ["outcome"] = r.Get("outcome") }).ToList();
        return Answer(view);
    }

    static Row PolicyRow(SteamPolicy p) => new()
    {
        ["adult"] = p.Adult,
        ["multiplayer"] = p.Multiplayer,
        ["others_launch"] = p.OthersLaunch,
        ["per_game_gb"] = p.PerGameGb,
        ["library_gb"] = p.LibraryGb,
        ["install_via"] = p.InstallVia,
        ["steamcmd_user"] = p.SteamcmdUser,
        ["allow"] = p.Allow.Select(x => (object?)x).ToList(),
        ["deny"] = p.Deny.Select(x => (object?)x).ToList(),
    };

    public async Task<Reply> SteamDo(Req req)
    {
        var steam = SteamOrFail();
        var data = Body(req);
        var action = Said(Get(data, "action"));
        long appid = 0;
        if (data["appid"] != null)
        {
            try
            {
                appid = Py.Int(PyJson.ToPlain(data["appid"]));
            }
            catch (Exception e) when (e is TypeError or ValueError)
            {
                throw new Fail(400, "appid must be a number");
            }
        }
        var text = await steam.Command(true, action, appid, Said(Get(data, "value")));
        return Answer(new Row { ["ok"] = true, ["text"] = text });
    }

    public Task<Reply> SteamPolicySet(Req req)
    {
        var steam = SteamOrFail();
        var data = Body(req);
        var policy = SteamPolicy.Parse(data.ToJsonString());
        steam.SavePolicy(policy);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["policy"] = PolicyRow(policy) }));
    }

    public async Task<Reply> SteamLogin(Req req)
    {
        var steam = SteamOrFail();
        var data = Body(req);
        try
        {
            var text = await steam.Login(Said(Get(data, "user")), Said(Get(data, "password")), Said(Get(data, "guard")));
            return Answer(new Row { ["ok"] = true, ["text"] = text });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
    }

    public async Task<Reply> SteamType(Req req)
    {
        var steam = SteamOrFail();
        var data = Body(req);
        try
        {
            var key = Said(Get(data, "key"));
            var text = key.Length > 0 ? await steam.OwnerKey(key) : await steam.OwnerType(Said(Get(data, "text")), data["enter"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var e) && e);
            return Answer(new Row { ["ok"] = true, ["text"] = text });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
    }

    public async Task<Reply> SteamEndLogin(Req req)
    {
        Body(req);
        SteamOrFail().EndLogin();
        return Answer(new Row { ["ok"] = true });
    }

    public async Task<Reply> SteamScreen(Req req)
    {
        var steam = SteamOrFail();
        try
        {
            return Reply.Bytes(await steam.OwnerShot(), "image/png");
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
    }
}

public partial class Dash
{
    Launchers LaunchersOrFail() => Launchers.Instance ?? throw new Fail(503, "launchers aren't set up here");

    public async Task<Reply> LaunchersTab(Req req)
    {
        var l = LaunchersOrFail();
        var policy = l.Policy();
        var now = Clock();
        var view = new Row { ["requests"] = (await l.Live()).Select(r => RobloxApprovals.View(r, now)).ToList(), ["policy"] = LauncherRow(policy), ["summary"] = policy.Summary(), ["playing"] = Steam.OtherNow, ["login_open"] = SteamGuard.IsLoginOpen(Steam.Instance?.Now() ?? 0) };
        foreach (var name in Launchers.Names)
        {
            var on = l.Enabled(name);
            var row = new Row { ["on"] = on };
            if (on)
            {
                var (up, playing, label) = await l.Probe(name);
                row["up"] = up;
                row["playing"] = playing ? label : "";
                if (name == "roblox")
                {
                    var stats = l.RobloxStats();
                    row["restarts"] = stats.Restarts;
                    row["avg_life"] = Math.Round(stats.AverageLife);
                    row["runs"] = stats.Runs;
                    row["gave_up"] = stats.GaveUp;
                }
            }
            view[name] = row;
        }
        return Answer(view);
    }

    static Row LauncherRow(LauncherPolicy p) => new()
    {
        ["others_launch"] = p.OthersLaunch,
        ["roblox_chat"] = p.RobloxChat,
        ["places"] = p.Places.Select(x => new Row { ["id"] = x.Id, ["name"] = x.Name }).ToList(),
        ["servers"] = p.McServers.Select(McServerRow).ToList(),
        ["packs"] = p.McPacks.Select(McPackRow).ToList(),
        ["instances"] = p.Instances.Select(x => (object?)x).ToList(),
        ["singleplayer"] = p.Singleplayer,
    };

    public async Task<Reply> LaunchersDo(Req req)
    {
        var l = LaunchersOrFail();
        var data = Body(req);
        var text = await l.Command(true, Said(Get(data, "launcher")), Said(Get(data, "action")), Said(Get(data, "target")), Said(Get(data, "value")));
        return Answer(new Row { ["ok"] = true, ["text"] = text });
    }

    public async Task<Reply> LaunchersRequest(Req req)
    {
        var l = LaunchersOrFail();
        var data = Body(req);
        var text = await l.Answer(true, Said(Get(data, "id")), Said(Get(data, "decision")));
        return Answer(new Row { ["ok"] = true, ["text"] = text });
    }

    public Task<Reply> LaunchersPolicy(Req req)
    {
        var l = LaunchersOrFail();
        var policy = LauncherPolicy.Parse(Body(req).ToJsonString());
        l.SavePolicy(policy);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["policy"] = LauncherRow(policy) }));
    }
}

public partial class Dash
{
    public Task<Reply> RpcView(Req req)
    {
        var view = RpcPresence.Instance?.View() ?? new Row { ["on"] = RpcPresence.On(Memory), ["server_up"] = false, ["active"] = false, ["activities"] = new List<Row>() };
        return Task.FromResult(Answer(view));
    }

    public Task<Reply> RpcSet(Req req)
    {
        var data = Body(req);
        var text = RpcPresence.Command(Memory, true, Said(Get(data, "mode")));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["text"] = text, ["on"] = RpcPresence.On(Memory) }));
    }
}
