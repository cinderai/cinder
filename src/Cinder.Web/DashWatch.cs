using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public const string ToolLastKey = "toolcheck_last";
    public const string WatchLastKey = "train_watch_last";
    public Func<string, Task<ToolScore>>? ToolQuickRun { get; set; }
    public Task? ToolQuickJob { get; set; }

    Func<string, Task<ToolScore>> QuickRunner() => ToolQuickRun ?? (model => ToolCheck.Run(model, ToolCheck.OllamaChat(Config.OllamaUrl), Agent.ReadPersona(Config.PersonaPath), quick: true, say: s => Platform.Out.Print(s)));

    public string ActiveModelName() => TrainState().Get("active") is List<object?> list && list.Count > 0 ? Py.Str(list[^1]) : Config.LocalModel;

    public async Task<Reply> ToolQuick(Req req)
    {
        Body(req);
        if (BusyTraining()) throw new Fail(409, "can't check while training");
        if (Config.Llm.Remote && ToolQuickRun == null) throw new Fail(409, Py.F("her chat runs on %s, the tool check only works with the local Ollama model", Config.Llm.Name));
        if (ToolQuickJob is { IsCompleted: false }) throw new Fail(409, "a tool check is already running");
        var model = ActiveModelName();
        Memory.SetState(ToolLastKey, new JsonObject { ["model"] = model, ["state"] = "running", ["ts"] = Clock() }.ToJsonString());
        var run = QuickRunner();
        ToolQuickJob = Aio.Spawn(async () =>
        {
            try
            {
                var score = await run(model);
                var o = score.ToJson();
                o["state"] = "done";
                o["ts"] = Clock();
                o["failed"] = new JsonArray(score.Detail.Where(r => !r.Pass).Take(12).Select(r => (JsonNode)JsonValue.Create(r.CaseId + ": " + r.Why)!).ToArray());
                Memory.SetState(ToolLastKey, o.ToJsonString());
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Memory.SetState(ToolLastKey, new JsonObject { ["model"] = model, ["state"] = "failed", ["error"] = Py.Head(Errs.Str(err), 200), ["ts"] = Clock() }.ToJsonString());
            }
        });
        return Answer(new Row { ["ok"] = true, ["model"] = model });
    }

    public object? ToolLast() => Memory.GetState(ToolLastKey) is { } raw ? PyJson.ToPlain(PyJson.Loads(raw)) : null;

    public Row WatchInfo()
    {
        var state = TrainState();
        var info = new Row { ["watch"] = state.Get("watch"), ["last"] = Memory.GetState(WatchLastKey) is { } raw ? PyJson.ToPlain(PyJson.Loads(raw)) : null };
        if (state.Get("watch") is Row w && Py.Truthy(w.Get("model")))
        {
            var model = Py.Str(w.Get("model"));
            var since = Py.Float(w.Get("since"));
            info["stats"] = ToolHealth.Stats(Memory, model, since, Clock()).ToJson();
        }
        return info;
    }

    public async Task<bool> WatchTick()
    {
        var state = TrainState();
        if (state.Get("watch") is not Row w || Py.Str(w.Get("state")) != "watching") return false;
        if (BusyTraining()) return false;
        var model = Py.Str(w.Get("model"));
        var prev = Py.Str(w.Get("prev"));
        var since = Py.Float(w.Get("since"));
        var until = Py.Float(w.Get("until"));
        var now = Clock();
        if (!(state.Get("active") is List<object?> list && list.Count > 0 && Py.Str(list[^1]) == model)) return false;
        var stats = ToolHealth.Stats(Memory, model, since, now);
        var before = ToolHealth.Stats(Memory, prev, since - 7 * 86400, since);
        var (bad, why) = ToolHealth.Verdict(stats, before);
        if (bad)
        {
            Board.Log(Py.F("training: %s is failing tool calls (%s), rolling back", model, why));
            Memory.SetState(WatchLastKey, new JsonObject { ["ts"] = now, ["model"] = model, ["outcome"] = "rolled_back", ["why"] = why, ["stats"] = stats.ToJson(), ["before"] = before.ToJson() }.ToJsonString());
            try
            {
                await RollbackNow();
            }
            catch (Fail err)
            {
                Board.Log("training: auto rollback failed: " + err.PyStr);
                Memory.SetState(WatchLastKey, new JsonObject { ["ts"] = now, ["model"] = model, ["outcome"] = "rollback_failed", ["why"] = why + "; " + err.PyStr }.ToJsonString());
            }
            return true;
        }
        if (now >= until)
        {
            Memory.SetState(WatchLastKey, new JsonObject { ["ts"] = now, ["model"] = model, ["outcome"] = "cleared", ["why"] = why, ["stats"] = stats.ToJson(), ["before"] = before.ToJson() }.ToJsonString());
            var s = new TrainState(Adapters);
            s.Data.Remove("watch");
            s.Save();
            Board.Log(Py.F("training: %s passed its 24 hour watch", model));
        }
        return false;
    }
}
