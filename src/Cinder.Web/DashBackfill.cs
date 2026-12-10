using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    Backfill Back() => Client.Backfill ?? throw new Fail(503, "backfill isn't available");

    public Task<Reply> BackfillGet(Req req) => Task.FromResult(Answer(PyJson.ToPlain(Back().Status())));

    public Task<Reply> BackfillPost(Req req)
    {
        var data = Body(req);
        var job = Back();
        var action = PyJson.ToPlain(data["action"]) as string;
        switch (action)
        {
            case "start":
                if (!Client.IsReady) throw new Fail(409, "not connected to discord yet");
                if (!job.Start(Flag(data, "force"))) throw new Fail(409, "already running");
                Platform.Out.Print("web: backfill started");
                break;
            case "stop":
                job.Stop();
                Platform.Out.Print("web: backfill stop asked");
                break;
            case "status":
                break;
            default:
                throw new Fail(400, "action is start, stop or status");
        }
        return Task.FromResult(Answer(PyJson.ToPlain(job.Status())));
    }
}
