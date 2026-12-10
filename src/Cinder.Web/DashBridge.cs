using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Core.Bridge;

namespace Cinder.Web;

public partial class Dash
{
    public BridgeBus? Bridge { get; set; }

    public Task<Reply> BridgeView(Req req) =>
        Task.FromResult(Answer(Bridge?.Status() ?? new JsonObject { ["on"] = false, ["running"] = false, ["clients"] = new JsonArray() }));

    public async Task<Reply> BridgeDo(Req req)
    {
        var bridge = Bridge ?? throw new Fail(503, "the Cinder API isn't running, set CINDER_BRIDGE and restart");
        var data = Body(req);
        var what = Get(data, "do") as string ?? "";
        switch (what)
        {
            case "on":
            case "off":
                await bridge.SetOn(what == "on");
                break;
            case "say_on":
            case "say_off":
                bridge.SetSay(what == "say_on");
                break;
            case "kick":
                var game = Get(data, "game") as string ?? "";
                if (!await bridge.Kick(game)) throw new Fail(404, "no app with that name is connected");
                break;
            case "channel":
                var raw = Py.Strip(Get(data, "channel") as string ?? "");
                if (raw.Length > 0 && SnowflakeRe.Match(raw) == null) throw new Fail(400, "channel must be a discord channel id");
                Memory.SetState("bridge_channel", raw.Length > 0 ? raw : "0");
                break;
            default:
                throw new Fail(400, "do is on, off, say_on, say_off, kick or channel");
        }
        return Answer(bridge.Status());
    }
}
