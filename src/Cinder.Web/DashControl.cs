using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public const int ControlBody = 256 * 1024;

    RemoteControl ControlOrFail() => RemoteControl.Instance ?? throw new Fail(503, "remote control isn't set up here");

    static double Minutes(JsonObject data, double fallback)
    {
        if (!data.ContainsKey("minutes")) return fallback;
        try
        {
            return Py.Float(PyJson.ToPlain(data["minutes"]));
        }
        catch (Exception e) when (e is TypeError or ValueError)
        {
            throw new Fail(400, "minutes must be a number");
        }
    }

    public Task<Reply> ControlTab(Req req) => Task.FromResult(Answer(ControlOrFail().Status()));

    public async Task<Reply> ControlFrame(Req req)
    {
        var rc = ControlOrFail();
        if (!rc.Active) throw new Fail(409, "control isn't running");
        try
        {
            var data = await rc.Frame();
            var (w, h) = rc.Size ?? (0, 0);
            return Reply.Bytes(data, "image/jpeg").With("X-Screen", Py.F("%dx%d", w, h));
        }
        catch (ValueError err)
        {
            throw new Fail(409, err.PyStr);
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
    }

    public async Task<Reply> ControlStart(Req req)
    {
        var rc = ControlOrFail();
        var data = Body(req);
        try
        {
            var text = await rc.Start(Minutes(data, RemoteControl.DefaultMinutes));
            return Answer(new Row { ["ok"] = true, ["text"] = text, ["screen"] = rc.Screen?.Status() });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
    }

    public Task<Reply> ScreenPage(Req req)
    {
        var rc = ControlOrFail();
        var nonce = Platform.Secrets.TokenUrlSafe(18);
        req.Items["nonce"] = nonce;
        var token = Mint();
        var reply = Reply.Text(WebUi.RenderScreen(nonce, WebUi.Escape(Base), token), 200, "text/html; charset=utf-8");
        SetCookie(req, reply, token);
        return Task.FromResult(reply);
    }

    public Task<Reply> ControlSelkies(Req req)
    {
        var rc = ControlOrFail();
        var data = Body(req);
        if (data["on"] is not JsonValue v || !v.TryGetValue<bool>(out var on)) throw new Fail(400, "on must be true or false");
        Memory.SetState(ScreenStream.EnabledKey, on ? "1" : "0");
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["screen"] = rc.Screen?.Status() }));
    }

    public Task<Reply> ControlExtend(Req req)
    {
        var rc = ControlOrFail();
        var data = Body(req);
        try
        {
            return Task.FromResult(Answer(new Row { ["ok"] = true, ["text"] = rc.Extend(Minutes(data, 15)) }));
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
    }

    public async Task<Reply> ControlEnd(Req req)
    {
        var rc = ControlOrFail();
        Body(req);
        return Answer(new Row { ["ok"] = true, ["text"] = await rc.End() });
    }

    public async Task<Reply> ControlKill(Req req)
    {
        var rc = ControlOrFail();
        Body(req);
        return Answer(new Row { ["ok"] = true, ["text"] = await rc.Kill() });
    }

    public async Task<Reply> ControlInput(Req req)
    {
        var rc = ControlOrFail();
        var data = Body(req);
        if (data["events"] is not JsonArray events) throw new Fail(400, "events must be a list");
        try
        {
            var n = await rc.Input(events);
            return Answer(new Row { ["ok"] = true, ["n"] = (long)n });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
    }

    public async Task<Reply> ControlText(Req req)
    {
        var rc = ControlOrFail();
        var data = Body(req);
        var text = Get(data, "text") as string ?? throw new Fail(400, "text must be text");
        var enter = data["enter"] is JsonValue v && v.TryGetValue<bool>(out var e) && e;
        try
        {
            ControlMap.CheckText(text);
            var n = await rc.Text(text, enter);
            return Answer(new Row { ["ok"] = true, ["n"] = (long)n });
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        catch (DesktopError err)
        {
            throw new Fail(502, err.PyStr);
        }
    }
}
