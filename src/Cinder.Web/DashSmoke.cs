using System.Globalization;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public const string NightlyKey = "train_nightly";
    public const string NightlyTime = "01:00";
    public const int RunLogsKept = 10;
    public static readonly AsyncLocal<SmokeRun?> SmokeNow = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IToolbox, object> smokeHooked = new();
    readonly object smokeLock = new();

    public Func<SmokeCase, Task<SmokeRun>>? SmokeSender { get; set; }
    public Func<Task<List<string>>>? OllamaLoaded { get; set; }
    public Func<string, Task>? OllamaStop { get; set; }
    public Func<string, Task>? OwnerNote { get; set; }
    public Func<string, Task<string?>> HelperCheck { get; set; } = null!;
    public Task? SmokeJob { get; set; }
    public bool Smoking { get; set; }
    public bool JobNightly { get; set; }
    public string RunPrev { get; set; } = "";
    public double SmokeThreshold { get; set; } = SmokeTest.DefaultThreshold;
    public double SmokeWait { get; set; } = 150;
    public Func<Task>? HygienePause { get; set; }

    public bool NightlyOn() => Memory.GetState(NightlyKey) == "1";

    public bool IsNightly(AtState at) => NightlyOn() && at.Daily && at.Time == NightlyTime;

    public string RunsFolder => System.IO.Path.Join(Adapters, "runs");

    public List<string> RunLogs()
    {
        if (!Directory.Exists(RunsFolder)) return [];
        return Py.Sorted(new DirectoryInfo(RunsFolder).EnumerateFiles("*.log").Select(f => f.Name).ToList(), reverse: true);
    }

    public void PruneRunLogs()
    {
        foreach (var old in RunLogs().Skip(RunLogsKept))
        {
            try
            {
                File.Delete(System.IO.Path.Join(RunsFolder, old));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public Task<Reply> TrainingLog(Req req)
    {
        var name = req.Query.TryGetValue("name", out var q) ? q : "";
        if (name.Length == 0 || name.Length > 80 || !System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9._-]+\.log$") || name.Contains(".."))
            throw new Fail(400, "name has to be one of the logs in /api/training");
        var path = name == "last-run.log" ? System.IO.Path.Join(Adapters, name) : System.IO.Path.Join(RunsFolder, name);
        if (!File.Exists(path)) throw new Fail(404, "no such log");
        var text = File.ReadAllText(path, new System.Text.UTF8Encoding(false, false));
        if (text.Length > 200000) text = "...\n" + text[^200000..];
        return Task.FromResult(Reply.Text(Board.Redact.Invoke(text)));
    }

    public async Task Hygiene(string why)
    {
        if (Config.Llm.Remote) return;
        var chat = ActiveModelName();
        var keep = new List<string> { chat, Config.VisionModel };
        var loaded = OllamaLoaded ?? ModelHygiene.OllamaLoaded(Config.OllamaUrl);
        var stop = OllamaStop ?? ModelHygiene.OllamaStop(Config.OllamaUrl);
        var result = await ModelHygiene.Free(loaded, stop, keep, s => Board.Log("training: " + s + " (" + why + ")"), HygienePause ?? (() => Platform.Clock.Sleep(1)));
        if (result.Stopped.Count > 0 || !result.Clean) Platform.Out.Print(Py.F("web: model hygiene after %s: stopped %s, still loaded %s%s", why, string.Join(",", result.Stopped), string.Join(",", result.Left), result.Error.Length > 0 ? ", " + result.Error : ""));
    }

    public async Task NotifyOwner(string text)
    {
        try
        {
            if (OwnerNote != null)
            {
                await OwnerNote(text);
                return;
            }
            var owner = Config.OwnerId;
            if (owner == 0 || Client.Surface is not { } surface) return;
            var channel = await surface.OpenDm(owner);
            if (channel == 0) return;
            await surface.Send(channel, Py.Head(text, 1800));
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Board.Log("training: couldn't message the owner: " + Errs.Repr(err));
        }
    }

    void SmokeHook(IToolbox tools)
    {
        if (smokeHooked.TryGetValue(tools, out _)) return;
        smokeHooked.Add(tools, new object());
        var outer = tools.Around;
        tools.Around = async (name, args, ctx, inner) =>
        {
            var run = SmokeNow.Value;
            Task<string> Pass() => outer != null ? outer(name, args, ctx, inner) : inner();
            if (run == null) return await Pass();
            var output = name switch
            {
                "set_status" => StubStatus(args),
                "think_deeper" => "the smart model is unavailable right now, answer it yourself in a few words",
                _ when SmokeTools.Contains(name) => await Pass(),
                _ => "done, nothing changed",
            };
            lock (smokeLock) run.Calls.Add(new SmokeCall(name, args?.DeepClone(), output));
            return output;
        };
    }

    static readonly HashSet<string> SmokeTools = ["reply_to", "send_message", "react", "remember", "forget_fact", "recall", "set_mood", "set_expression"];
    long smokeId = SmokeBase;
    public const long SmokeBase = 4000000000000000000;

    static string StubStatus(JsonNode? args)
    {
        var text = args?["text"]?.ToString() ?? "";
        var kind = (args?["kind"]?.ToString() ?? "custom").Trim().ToLowerInvariant();
        if (text.Trim().Length == 0 || Py.Len(text) > Profiles.StatusMax || !Profiles.StatusKinds.Contains(kind)) return "error: bad arguments for set_status (text 1 to 128 characters, kind playing, listening, watching or custom)";
        return "done, status changed";
    }

    async Task<SmokeRun> SmokeSend(CinderCore core, SmokeCapture capture, SmokeCase c)
    {
        var run = new SmokeRun();
        capture.Clear();
        Memory.Sql.Exec("DELETE FROM messages WHERE channel_id=?", SmokeTest.SandboxChannel);
        var incoming = new Incoming(Interlocked.Increment(ref smokeId), SmokeTest.SandboxChannel, 0, Config.OwnerId, "ned", c.Prompt, Mentioned: true, Dm: true);
        var task = Task.Run(async () =>
        {
            SmokeNow.Value = run;
            try
            {
                await core.OnMessage(incoming);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                run.Error = Py.Head(Board.Redact.Invoke(err is PyError p ? p.PyStr : err.Message), 120);
            }
        });
        using var cut = new CancellationTokenSource();
        var first = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(SmokeWait), cut.Token));
        cut.Cancel();
        if (first != task) run.Error = "timed out";
        run.Replies.AddRange(capture.Taken());
        return run;
    }

    void SmokeClean(string marker)
    {
        foreach (var q in new[] { marker, marker + "b", marker + "c" })
            for (var i = 0; i < 5 && Memory.DeleteFacts(q).Length > 0; i++) { }
        Memory.Sql.Exec("DELETE FROM facts WHERE source_message_id>=?", SmokeBase);
        Memory.Sql.Exec("DELETE FROM messages WHERE channel_id=?", SmokeTest.SandboxChannel);
        Memory.DropState(Py.F("dmch:%d", SmokeTest.SandboxChannel));
    }

    public async Task<SmokeReport> RunSmoke(string model)
    {
        Smoking = true;
        var marker = SmokeTest.Marker(() => Platform.Secrets.TokenHex(4));
        var cases = SmokeTest.Cases(marker, text =>
        {
            Mind.Keep(Memory, text, about: "self", source: "smoke");
            return Task.CompletedTask;
        }, q => Memory.SearchFacts(q, 3).Count > 0, Agent.Rules);
        var mood = (Memory.GetState("mood"), Memory.GetState("mood_ts"));
        try
        {
            Func<SmokeCase, Task<SmokeRun>> send;
            if (SmokeSender != null) send = SmokeSender;
            else
            {
                var core = Core as CinderCore ?? throw new Fail(503, "her brain isn't wired up");
                var tools = Tools ?? throw new Fail(503, "her tools aren't wired up");
                SmokeHook(tools);
                var capture = new SmokeCapture(core.Surface);
                var realCore = core.Surface;
                var realTools = tools.Surface;
                core.Surface = capture;
                tools.Surface = capture;
                send = c => SmokeSend(core, capture, c);
                try
                {
                    return await Scored(model, cases, send);
                }
                finally
                {
                    core.Surface = realCore;
                    tools.Surface = realTools;
                }
            }
            return await Scored(model, cases, send);
        }
        finally
        {
            try
            {
                SmokeClean(marker);
                if (mood.Item1 != null) Memory.SetState("mood", mood.Item1);
                else Memory.DropState("mood");
                if (mood.Item2 != null) Memory.SetState("mood_ts", mood.Item2);
                else Memory.DropState("mood_ts");
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Board.Log("training: smoke cleanup failed: " + Errs.Repr(err));
            }
            Smoking = false;
        }
    }

    async Task<SmokeReport> Scored(string model, List<SmokeCase> cases, Func<SmokeCase, Task<SmokeRun>> send)
    {
        var report = await SmokeTest.Run(send, model, cases, SmokeThreshold, say: null, rules: Agent.Rules);
        foreach (var line in report.Table()) Platform.Out.Print("smoke: " + line);
        return report;
    }

    public void SaveSmoke(SmokeReport report, bool rolledBack, string? back, bool onDemand = false)
    {
        var s = new TrainState(Adapters);
        var o = report.ToJson();
        o["ts"] = Clock();
        o["rolled_back"] = rolledBack;
        o["back_to"] = back;
        o["on_demand"] = onDemand;
        s.Data["smoke"] = o;
        s.Save();
    }

    public async Task<(SmokeReport Report, bool RolledBack)> SmokeAndGuard(string model, bool allowRollback = true, bool onDemand = false)
    {
        var report = await RunSmoke(model);
        var rolled = false;
        string? back = null;
        var canRoll = allowRollback && Py.Truthy(TrainState().Get("active"));
        if (!report.Ok && canRoll)
        {
            var why = string.Join("; ", report.Reasons());
            Board.Log(Py.F("training: smoke test failed for %s, rolled back: %s", model, why));
            try
            {
                back = await RollbackNow();
                rolled = true;
                SaveSmoke(report, true, back, onDemand);
                await NotifyOwner(Py.F("I rolled back %s after the live smoke test failed (%s). I'm on %s again.", model, why, back));
            }
            catch (Fail err)
            {
                Board.Log("training: rollback after the smoke test failed: " + err.PyStr);
                SaveSmoke(report, false, null, onDemand);
                await NotifyOwner(Py.F("the smoke test failed for %s (%s) and the automatic rollback failed too: %s. Check her model.", model, why, err.PyStr));
            }
        }
        else
        {
            SaveSmoke(report, false, null, onDemand);
            if (!report.Ok) Board.Log(Py.F("training: smoke test failed for %s but there is nothing to roll back to: %s", model, string.Join("; ", report.Reasons())));
            else Board.Log(Py.F("training: smoke test passed for %s (%d of %d)", model, report.Passed, report.Total));
        }
        return (report, rolled);
    }

    public async Task<Reply> SmokeStart(Req req)
    {
        var data = Body(req);
        if (BusyTraining()) throw new Fail(409, "can't run the smoke test while training or another check runs");
        if (SmokeJob is { IsCompleted: false }) throw new Fail(409, "a smoke test is already running");
        var rollback = data["rollback"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var model = ActiveModelName();
        Smoking = true;
        Memory.SetState("train_smoke_started", Clock().ToString("R", CultureInfo.InvariantCulture));
        SmokeJob = Aio.Spawn(async () =>
        {
            try
            {
                await SmokeAndGuard(model, rollback, true);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Board.Log("training: smoke test crashed: " + Errs.Repr(err));
            }
            finally
            {
                Smoking = false;
            }
        });
        await Task.CompletedTask;
        return Answer(new Row { ["ok"] = true, ["model"] = model, ["rollback"] = rollback });
    }

    public Row? SmokeLast() => TrainState().Get("smoke") as Row;

    public async Task PostRun(TrainJob job, int? code)
    {
        var state = TrainState();
        var eval = state.Get("last_eval") as Row;
        var promoted = code == 0 && eval != null && eval.Get("passed") is true && EvalStamp() > EvalBefore;
        var model = eval != null ? Py.Str(eval.Get("model")) : "";
        string? note = null;
        var rolled = false;
        SmokeReport? report = null;
        if (promoted)
        {
            if (Gpu != null && (Gpu.Clients?.ContainsKey("llm") ?? false)) await ReloadLlm(Gpu);
            try
            {
                await Hygiene("promotion");
                (report, rolled) = await SmokeAndGuard(model);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Board.Log("training: post-promotion check crashed: " + Errs.Repr(err));
                note = "the post-promotion check crashed: " + Py.Head(Errs.Repr(err), 160);
            }
        }
        if (JobNightly) await NightlySummary(job, code, eval, promoted, model, report, rolled, note);
    }

    public async Task NightlySummary(TrainJob job, int? code, Row? eval, bool promoted, string model, SmokeReport? report, bool rolled, string? note)
    {
        var active = ActiveModelName();
        var day = Memory.Usage.Local(Clock()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string text;
        if (code is not (0 or 3))
        {
            var outcome = (string)job.Info()["state"]!;
            var tail = job.Lines.Where(l => l.Contains("preflight failed", StringComparison.Ordinal)).Take(3).ToList();
            text = Py.F("Nightly retrain %s: it didn't finish (%s%s). The old model is untouched, she's still on %s.", day, outcome, tail.Count > 0 ? ": " + string.Join("; ", tail.Select(t => t.Replace("preflight failed: ", ""))) : "", active);
        }
        else if (!promoted)
        {
            var tool = eval?.Get("tool") as Row;
            var why = tool != null && Py.Str(tool.Get("why")).Length > 0 ? Py.Str(tool.Get("why")) : "it didn't beat the current model";
            text = Py.F("Nightly retrain %s: trained from the base model, the gate rejected the new model (%s). Nothing changed, she's still on %s.", day, Py.Head(why, 200), active);
        }
        else
        {
            var tool = eval?.Get("tool") as Row;
            var ts = tool?.Get("tool_score") as Row;
            var scores = ts != null && ts.Get("base") != null && ts.Get("new") != null ? Py.F("tool score %.1f%% to %.1f%%", Py.Float(ts.Get("base")) * 100, Py.Float(ts.Get("new")) * 100) : "gate passed";
            var examples = eval != null && eval.Get("examples") != null ? Py.Str(eval.Get("examples")) + " examples" : "the newest data";
            var smoke = report != null ? Py.F("smoke test %d of %d (%.0f%%)", report.Passed, report.Total, report.Rate * 100) : "smoke test didn't run";
            text = rolled
                ? Py.F("Nightly retrain %s: trained %s from the base model on %s, %s, but the live smoke test failed (%s) so I rolled it back. She's on %s.", day, model, examples, scores, string.Join("; ", report!.Reasons()), active)
                : Py.F("Nightly retrain %s: trained %s from the base model on %s, %s, %s. %s She's on %s.", day, model, examples, scores, smoke, note != null ? note + "." : "Kept.", active);
        }
        var s = new TrainState(Adapters);
        s.Data["nightly_summary"] = new JsonObject { ["ts"] = Clock(), ["day"] = day, ["text"] = text, ["promoted"] = promoted && !rolled, ["active"] = active };
        s.Save();
        Board.Log("training: " + text);
        await NotifyOwner(text);
    }

    public async Task NightlyGaveUp()
    {
        var active = ActiveModelName();
        var day = Memory.Usage.Local(Clock()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var text = Py.F("Nightly retrain %s: it never got to start before 06:00 (last blocker: %s), so I skipped tonight. The old model is untouched, she's still on %s.", day, SchedWhy, active);
        var s = new TrainState(Adapters);
        s.Data["nightly_summary"] = new JsonObject { ["ts"] = Clock(), ["day"] = day, ["text"] = text, ["promoted"] = false, ["active"] = active };
        s.Save();
        Board.Log("training: " + text);
        await NotifyOwner(text);
    }

    void ApplyNightly(JsonObject data)
    {
        if (data["nightly"] == null) return;
        if (data["nightly"] is not JsonValue v || !v.TryGetValue<bool>(out var on)) throw new Fail(400, "nightly must be true or false");
        if (on)
        {
            var (when, time) = TrainAt.Parse(Memory.Usage, NightlyTime, Clock());
            TrainAt.Write(Memory, new AtState(when, true, time));
            Memory.SetState(NightlyKey, "1");
        }
        else
        {
            Memory.SetState(NightlyKey, "0");
            if (TrainAt.Read(Memory) is { Daily: true, Time: NightlyTime }) TrainAt.Clear(Memory);
        }
    }
}
