using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public Initiative? TalkSpare { get; set; }

    public Initiative Talk()
    {
        if ((Client.Core as CinderCore)?.Initiative is { } found) return found;
        if (TalkSpare == null || TalkSpare.Memory != Memory) TalkSpare = new Initiative(Memory, clock: Platform.Clock.Time);
        return TalkSpare;
    }

    public Task<Reply> TalkTab(Req req)
    {
        var init = Talk();
        var data = init.Board();
        foreach (var node in (JsonArray)data["log"]!)
        {
            var row = (JsonObject)node!;
            var id = Py.Int(PyJson.ToPlain(row["channel_id"]));
            row["channel"] = id != 0 ? ChannelName(id) : "";
            row["channel_id"] = Py.Str(id);
        }
        return Task.FromResult(Answer(data));
    }

    public Task<Reply> TalkSet(Req req)
    {
        var data = Body(req);
        var init = Talk();
        if (data.ContainsKey("on")) init.SetOn(Flag(data, "on"));
        if (data.ContainsKey("preset"))
        {
            if (PyJson.ToPlain(data["preset"]) is not string preset || !Initiative.Presets.ContainsKey(preset)) throw new Fail(400, "preset is quiet, normal or chatty");
            init.SetPreset(preset);
        }
        var caps = data["caps"];
        if (caps != null)
        {
            if (caps is not JsonObject) throw new Fail(400, "caps must be an object");
            try
            {
                init.SetCaps((Row)PyJson.ToPlain(caps)!);
            }
            catch (ValueError err)
            {
                throw new Fail(400, err.PyStr);
            }
        }
        Platform.Out.Print("web: talk settings changed");
        return Task.FromResult(Answer(new JsonObject { ["ok"] = true, ["talk"] = init.Board() }));
    }

    public Task<Reply> TalkUnquiet(Req req)
    {
        Body(req);
        var init = Talk();
        init.Unquiet(why: "dashboard");
        return Task.FromResult(Answer(new JsonObject { ["ok"] = true, ["quiet"] = init.Quiet() }));
    }
}
