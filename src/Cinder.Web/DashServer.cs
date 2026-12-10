using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    static double? Finite(object? x)
    {
        double v;
        try
        {
            v = Py.Float(x);
        }
        catch (PyError e) when (e is TypeError or ValueError)
        {
            return null;
        }
        return double.IsFinite(v) ? Py.Round(v, 1) : null;
    }

    public Row GateInfo(Memory memory)
    {
        var gate = Client.Gate;
        long? crew = null, unverified = null;
        if (gate != null && gate.HasGuild())
        {
            try
            {
                if (gate.Counts() is { } c)
                {
                    crew = c.Crew;
                    unverified = c.Unverified;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
            }
        }
        var rows = new Dictionary<long, long>();
        foreach (var r in memory.Sql.Rows("SELECT opted_in, COUNT(*) FROM consent GROUP BY opted_in"))
            rows[Py.Int(r.Values.ElementAt(0))] = Py.Int(r.Values.ElementAt(1));
        var last = Finite(memory.GetState("last_ping"));
        var hours = Config.PingHours != 0 ? Config.PingHours : 2.0;
        return new Row
        {
            ["enabled"] = gate != null && gate.Enabled(),
            ["crew"] = crew,
            ["unverified"] = unverified,
            ["opted_in"] = rows.TryGetValue(1, out var yes) ? yes : 0L,
            ["opted_out"] = rows.TryGetValue(0, out var no) ? no : 0L,
            ["pings"] = gate != null ? gate.PingsOn() : memory.GetState("pings") != "off",
            ["last_ping"] = last,
            ["next_ping"] = last is { } l && l != 0 ? l + hours * 3600 : Clock(),
        };
    }

    public List<Row> GateChanges()
    {
        var gate = Client.Gate;
        var everyone = gate?.GuildId();
        long? crew = null;
        if (gate != null && gate.HasGuild())
        {
            try
            {
                crew = gate.CrewId();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                crew = null;
            }
        }
        var byChannel = new OrderedDictionary<long, List<Row>>();
        foreach (var row in Memory.GateChanges())
        {
            var t = row.Long("target_id");
            var target = t == everyone ? "@everyone" : t == crew ? "crew" : "role";
            var id = row.Long("channel_id");
            if (!byChannel.TryGetValue(id, out var list)) byChannel[id] = list = new List<Row>();
            list.Add(new Row { ["target"] = target, ["perm"] = row.Get("perm"), ["before"] = row.Get("before") });
        }
        return byChannel.Select(kv => new Row { ["channel"] = ChannelName(kv.Key) is { Length: > 0 } n ? n : "gone", ["changes"] = kv.Value }).ToList();
    }

    public Task<Reply> ServerTab(Req req)
    {
        var memory = Memory;
        var info = GateInfo(memory);
        var guildInfo = Live!.GuildInfo();
        var answered = memory.Count("consent");
        var start = memory.GetState("verify_channel");
        var set = !string.IsNullOrEmpty(start);
        return Task.FromResult(Answer(new Row
        {
            ["gate"] = info,
            ["funnel"] = new List<Row>
            {
                new() { ["name"] = "people", ["value"] = guildInfo?["humans"]?.DeepClone() },
                new() { ["name"] = "verified (crew)", ["value"] = info["crew"] },
                new() { ["name"] = "answered consent", ["value"] = answered },
                new() { ["name"] = "opted in", ["value"] = info["opted_in"] },
            },
            ["start_here"] = new Row
            {
                ["set"] = set,
                ["channel"] = set ? ChannelName(Py.ParseInt(start!)) : null,
                ["made_by_setup"] = set ? memory.GetState("start_created") == start : false,
                ["post"] = !string.IsNullOrEmpty(memory.GetState("verify_message")),
            },
            ["changes"] = GateChanges(),
            ["guild"] = guildInfo,
            ["ping_hours"] = Config.PingHours,
            ["self_status"] = SelfStatus.On(memory),
        }));
    }

    public async Task<Reply> ServerPing(Req req)
    {
        Body(req);
        RateLimits.Hit("ping", 30.0);
        var sent = await Live!.PingNow();
        return Answer(new Row { ["ok"] = true, ["pinged"] = sent });
    }

    public async Task<Reply> ServerSetup(Req req)
    {
        var data = Body(req);
        if (!(data.TryGetPropertyValue("confirm", out var c) && PyJson.ToPlain(c) is "setup")) throw new Fail(400, "type setup to confirm");
        RateLimits.Hit("setup", 10.0);
        var report = await Live!.RunSetup(false);
        return Answer(new Row { ["ok"] = true, ["report"] = Py.Head(report, 4000) });
    }

    public async Task<Reply> ServerUndo(Req req)
    {
        var data = Body(req);
        if (!(data.TryGetPropertyValue("confirm", out var c) && PyJson.ToPlain(c) is "undo")) throw new Fail(400, "type undo to confirm");
        RateLimits.Hit("setup", 10.0);
        var report = await Live!.RunSetup(true);
        return Answer(new Row { ["ok"] = true, ["report"] = Py.Head(report, 4000) });
    }
}
