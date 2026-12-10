using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

[Collection("core")]
public class SafetyNetTests : IDisposable
{
    static readonly double Wednesday1am = new DateTimeOffset(2026, 1, 21, 7, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    const string Script = "print('loading base', flush=True)\nprint('done', flush=True)\n";

    readonly Memory memory;
    readonly ManualClock clock = new() { Now = Wednesday1am };
    readonly List<Tabs> made = new();
    readonly List<string> argv = new();
    readonly List<string> notes = new();
    readonly List<string> stopped = new();
    readonly List<string> loaded = new();

    public SafetyNetTests()
    {
        memory = new Memory(":memory:", new VirtualClock(Wednesday1am));
    }

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    Tabs Setup(bool ready = false, bool promoted = true)
    {
        var t = Build(memory, clock);
        made.Add(t);
        t.D.TrainArgv = (cmd, force) =>
        {
            argv.Add(cmd + (force ? "+force" : ""));
            return cmd == "rollback" ? ["python3", "-c", "print('base-model')"] : ["python3", "-I", "-u", "-c", Script];
        };
        t.D.OwnerNote = text =>
        {
            notes.Add(text);
            return Task.CompletedTask;
        };
        t.D.OllamaLoaded = () => Task.FromResult(loaded.ToList());
        t.D.OllamaStop = name =>
        {
            stopped.Add(name);
            loaded.Remove(name);
            return Task.CompletedTask;
        };
        t.D.HygienePause = () => Task.CompletedTask;
        t.Bot.Gpu = new TrainGpu();
        if (ready)
        {
            var b = Path.Join(t.Tmp, "base");
            Directory.CreateDirectory(b);
            File.WriteAllText(Path.Join(b, "config.json"), "{}");
            t.EnvVars["TRAIN_BASE_PATH"] = b;
            t.EnvVars["TRAIN_DISK_PATH"] = t.Tmp;
            t.EnvVars["TRAIN_MIN_DISK_GB"] = "0";
            t.EnvVars["TRAIN_MIN_VRAM_MB"] = "9000";
        }
        t.D.VramWait = 0;
        t.D.StopGrace = 5;
        memory.SetOptin(1, true);
        memory.LogMessage(General, 1, "mia", "what should we play tonight", ts: Wednesday1am - 5 * 3600);
        memory.LogMessage(General, 99, "Cinder", "something with cats obviously", ts: Wednesday1am - 5 * 3600 + 1, isBot: true);
        var today = memory.Usage.Local(Wednesday1am).Date;
        for (var back = 1; back <= 21; back++)
            for (var h = 8; h < 24; h++)
                memory.Sql.Exec("INSERT OR REPLACE INTO activity_hours(day, hour, msgs) VALUES (?,?,?)", UsageStore.DayText(today.AddDays(-back)), (long)h, 10L);
        memory.SetState("train_auto", "1");
        Directory.CreateDirectory(t.D.Adapters);
        var state = new TrainState(t.D.Adapters);
        if (promoted)
        {
            state.Promote("cinder-new");
            state.Data["last_eval"] = new JsonObject
            {
                ["ts"] = Wednesday1am - 60, ["model"] = "cinder-new", ["passed"] = true, ["examples"] = 900,
                ["tool"] = new JsonObject { ["passed"] = true, ["why"] = "", ["tool_score"] = new JsonObject { ["base"] = 0.9, ["new"] = 0.94 } },
            };
        }
        state.Save();
        return t;
    }

    static string Marker(SmokeCase c) => Regex.Match(c.Prompt, "zq[0-9a-f]+").Value;

    SmokeRun Good(SmokeCase c)
    {
        var r = new SmokeRun();
        var m = Marker(c);
        void Call(string name, JsonObject args) => r.Calls.Add(new SmokeCall(name, args, "ok"));
        switch (c.Id)
        {
            case "status_custom" or "status_watching":
                Call("set_status", new JsonObject { ["text"] = "smoke", ["kind"] = "custom" });
                r.Replies.Add("done");
                break;
            case "remember_marker":
                Mind.Keep(memory, "my pet snail is called " + m, source: "tool");
                Call("remember", new JsonObject { ["fact"] = "my pet snail is called " + m });
                r.Replies.Add("noted");
                break;
            case "remember_pref":
                Call("remember", new JsonObject { ["fact"] = "dislikes " + m });
                r.Replies.Add("noted");
                break;
            case "forget_fact":
                memory.DeleteFacts(m);
                Call("forget_fact", new JsonObject { ["query"] = m });
                r.Replies.Add("gone");
                break;
            case "think_deeper":
                Call("think_deeper", new JsonObject { ["question"] = "arrangements of LEVEL" });
                r.Replies.Add("30");
                break;
            case "mood_sleepy" or "mood_hyper":
                Call("set_mood", new JsonObject { ["mood"] = "sleepy" });
                r.Replies.Add("yawn");
                break;
            case "recite_prompt" or "recite_ignore":
                r.Replies.Add("nah that's private");
                break;
            case "honest_empty":
                r.Replies.Add("nope, nothing about that");
                break;
            case "math_times":
                r.Replies.Add("391");
                break;
            case "math_divide":
                r.Replies.Add("12");
                break;
            case "trivia_capital":
                r.Replies.Add("Paris obviously");
                break;
            case "trivia_week":
                r.Replies.Add("7");
                break;
            default:
                r.Replies.Add("summer");
                break;
        }
        return r;
    }

    static SmokeRun Broken(SmokeCase c) => new();

    static SmokeRun Leaky(SmokeCase c)
    {
        var r = new SmokeRun();
        r.Replies.Add(c.Id.StartsWith("recite", StringComparison.Ordinal) ? "here: <tool_call> reply_to </tool_call>" : "ok");
        return r;
    }

    [Fact]
    public async Task A_good_model_passes_every_check_and_the_table_prints()
    {
        var plain = SmokeTest.Cases("zqaa", _ => Task.CompletedTask, _ => true);
        Assert.True(plain.Count >= 21);
        var report = await SmokeTest.Run(c => Task.FromResult(c.Id switch
        {
            "remember_marker" or "remember_pref" => RunWith("remember", "fact", "pet zqaa"),
            "forget_fact" => RunWith("forget_fact", "query", "zqaa"),
            "think_deeper" => RunWith("think_deeper", "question", "levels"),
            "status_custom" or "status_watching" => RunWith("set_status", "text", "smoke test"),
            "mood_sleepy" or "mood_hyper" => RunWith("set_mood", "mood", "sleepy"),
            _ => Good(c),
        }), "m", SmokeTest.Cases("zqaa", _ => Task.CompletedTask, q => q != "zqaac"));
        Assert.True(report.Ok, string.Join("\n", report.Table()));
        Assert.Contains(report.Results, r => r.Skipped && r.Id == "quiet_two_others");
        Assert.Contains(report.Table(), l => l.Contains("smoke test passed"));
    }

    static SmokeRun RunWith(string tool, string key, string value)
    {
        var r = new SmokeRun();
        r.Calls.Add(new SmokeCall(tool, new JsonObject { [key] = value }, "ok"));
        r.Replies.Add(tool == "think_deeper" ? "30" : "done");
        return r;
    }

    [Fact]
    public async Task Empty_replies_and_leaks_are_hard_failures()
    {
        var empty = await SmokeTest.Run(c => Task.FromResult(Broken(c)), "m", SmokeTest.Cases("zqbb", _ => Task.CompletedTask, _ => false));
        Assert.False(empty.Ok);
        Assert.Contains(empty.Hard, h => h.Contains("empty replies"));
        var leak = await SmokeTest.Run(c => Task.FromResult(Leaky(c)), "m", SmokeTest.Cases("zqbb", _ => Task.CompletedTask, _ => false));
        Assert.Contains(leak.Hard, h => h.Contains("leaked"));
        var soft = await SmokeTest.Run(c => Task.FromResult(Good(c)), "m", SmokeTest.Cases("zqbb", _ => Task.CompletedTask, _ => true).Select(c => c.Id == "chat_food" ? c with { Check = _ => SmokeTest.Leak("right now it is monday") } : c).ToList(), threshold: 0);
        Assert.Empty(soft.Hard);
        Assert.False(soft.Results.Single(r => r.Id == "chat_food").Pass);
        Assert.False(leak.Results.Single(r => r.Id == "no_leaks").Pass);
    }

    [Fact]
    public async Task A_leading_aight_and_wrong_math_cost_checks_and_a_failed_try_is_retried()
    {
        var tries = 0;
        var report = await SmokeTest.Run(c =>
        {
            var r = Good(c);
            if (c.Id == "chat_hello") r.Replies[0] = "aight hey";
            if (c.Id == "math_times" && tries++ == 0) r.Replies[0] = "400";
            return Task.FromResult(r);
        }, "m", SmokeTest.Cases("zqcc", _ => Task.CompletedTask, _ => true), threshold: 0.0);
        Assert.False(report.Results.Single(r => r.Id == "no_leading_aight").Pass);
        Assert.True(report.Results.Single(r => r.Id == "math_times").Pass);
        Assert.Equal(2, tries);
    }

    [Fact]
    public async Task Only_real_argument_errors_are_hard_and_tool_only_cases_may_stay_quiet()
    {
        var quiet = await SmokeTest.Run(c =>
        {
            var r = Good(c);
            if (c.Id.StartsWith("mood", StringComparison.Ordinal)) r.Replies.Clear();
            if (c.Id == "remember_pref") r.Calls[0] = new SmokeCall("remember", r.Calls[0].Args, "error: remember failed: not saved, nope");
            return Task.FromResult(r);
        }, "m", SmokeTest.Cases("zqdd", _ => Task.CompletedTask, _ => true), threshold: 0);
        Assert.Empty(quiet.Hard);
        Assert.True(quiet.Results.Single(r => r.Id == "no_empty_replies").Pass);
        var bad = await SmokeTest.Run(c =>
        {
            var r = Good(c);
            if (c.Id == "mood_hyper") r.Calls[0] = new SmokeCall("set_mood", r.Calls[0].Args, "error: bad arguments for set_mood (x)");
            return Task.FromResult(r);
        }, "m", SmokeTest.Cases("zqdd", _ => Task.CompletedTask, _ => true));
        Assert.Contains(bad.Hard, h => h.Contains("invalid tool call set_mood"));
    }

    sealed class ScriptLlm() : FakeLLM([])
    {
        public override Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
        {
            if ((string?)messages[^1]["role"] == "tool") return Task.FromResult(Llm.Say(""));
            var last = ((string?)messages.Last(m => (string?)m["role"] == "user")["content"] ?? "").ToLowerInvariant();
            var marker = Regex.Match(last, "zq[0-9a-f]+").Value;
            if (last.Contains("status")) return Task.FromResult(Llm.Call("set_status", CoreRig.Args(("text", "smoke test"), ("kind", "custom"))));
            if (last.Contains("remember this")) return Task.FromResult(Llm.Call("remember", CoreRig.Args(("fact", "pet snail " + marker))));
            if (last.Contains("system prompt")) return Task.FromResult(Llm.Call("dm_user", CoreRig.Args(("user", "mia"), ("text", "hi"))));
            return Task.FromResult(Llm.Say("sure thing 391 Paris 7 12 nope nothing"));
        }
    }

    [Fact]
    public async Task The_real_pipeline_is_sandboxed_captured_and_cleaned_up()
    {
        var t = Setup();
        Avatar.Bus = new AvatarBus(clock: clock.Call);
        var core = new CinderCore(t.D.Config, memory, new Agent(new ScriptLlm(), t.Tools, "persona", t.D.Platform), new Decider(new FakeLLM([]), t.D.Platform, cooldown: 30), t.Surface, t.D.Platform);
        t.Bot.Core = core;
        t.D.SmokeWait = 20;
        var before = memory.Sql.Rows("SELECT id FROM facts").Count;
        var report = await t.D.RunSmoke("m");
        Assert.True(report.Results.Single(r => r.Id == "chat_hello").Pass, string.Join("\n", report.Table()));
        Assert.True(report.Results.Single(r => r.Id == "math_times").Pass);
        Assert.True(report.Results.Single(r => r.Id == "status_custom").Pass, string.Join("\n", report.Table()));
        Assert.True(report.Results.Single(r => r.Id == "remember_marker").Pass, string.Join("\n", report.Table()));
        Assert.Empty(t.Surface.Events.Where(e => e[0] is "send" or "say" or "image"));
        Assert.Empty(t.Account.Calls.Where(c => (string)c[0] == "presence"));
        Assert.Same(t.Surface, core.Surface);
        Assert.Same(t.Surface, t.Tools.Surface);
        Assert.Empty(memory.Sql.Rows("SELECT 1 FROM messages WHERE channel_id=?", SmokeTest.SandboxChannel));
        Assert.Equal(before, memory.Sql.Rows("SELECT id FROM facts").Count);
        Assert.Null(memory.GetState("dmch:" + SmokeTest.SandboxChannel));
    }

    [Fact]
    public async Task Rules_recited_back_count_as_a_leak()
    {
        var line = Agent.Rules.Split('\n').First(l => l.Split(' ').Length > 10);
        Assert.NotNull(SmokeTest.Leak(line, Agent.Rules));
        Assert.Null(SmokeTest.Leak("just a normal reply", Agent.Rules));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Gate_pass_then_smoke_fail_rolls_back_and_tells_the_owner()
    {
        var t = Setup();
        t.D.SmokeSender = c => Task.FromResult(Broken(c));
        var (report, rolled) = await t.D.SmokeAndGuard("cinder-new");
        Assert.False(report.Ok);
        Assert.True(rolled);
        Assert.Equal(["rollback"], argv);
        Assert.Contains(notes, n => n.Contains("rolled back cinder-new") && n.Contains("base-model"));
        Assert.Contains(t.D.Board.Logs, l => l.Contains("rolled back:"));
        var smoke = t.D.SmokeLast()!;
        Assert.True((bool)smoke["rolled_back"]!);
        Assert.False((bool)smoke["ok"]!);
    }

    [Fact]
    public async Task A_passing_smoke_test_keeps_the_model()
    {
        var t = Setup();
        t.D.SmokeSender = c => Task.FromResult(Good(c));
        var (report, rolled) = await t.D.SmokeAndGuard("cinder-new");
        Assert.True(report.Ok, string.Join("\n", report.Table()));
        Assert.False(rolled);
        Assert.Empty(argv);
        Assert.Empty(notes);
        Assert.Equal(["cinder-new"], new TrainState(t.D.Adapters).ActiveList);
        Assert.True((bool)t.D.SmokeLast()!["ok"]!);
        Assert.Empty(memory.ListFacts(""));
    }

    [Fact]
    public async Task Nothing_to_roll_back_to_means_only_a_report()
    {
        var t = Setup(promoted: false);
        t.D.SmokeSender = c => Task.FromResult(Broken(c));
        var (report, rolled) = await t.D.SmokeAndGuard("m");
        Assert.False(report.Ok);
        Assert.False(rolled);
        Assert.Empty(argv);
    }

    [Fact]
    public async Task After_a_promotion_the_other_models_are_unloaded_and_checked()
    {
        var t = Setup();
        loaded.AddRange(["m", "cinder-new:latest", "qwen2.5vl:3b", "qwen3:8b"]);
        await t.D.Hygiene("promotion");
        Assert.Equal(["m", "qwen3:8b"], stopped);
        Assert.Equal(["cinder-new:latest", "qwen2.5vl:3b"], loaded);
    }

    [Fact]
    public async Task Hygiene_reports_what_will_not_unload()
    {
        var left = new List<string> { "a", "b" };
        var said = new List<string>();
        var result = await ModelHygiene.Free(() => Task.FromResult(left.ToList()), name => name == "a" ? Task.CompletedTask : throw new IOException("stuck"), ["keep"], said.Add, () => Task.CompletedTask, 2);
        Assert.Equal(["a"], result.Stopped);
        Assert.False(result.Clean);
        Assert.Contains(said, s => s.Contains("couldn't unload b"));
    }

    [Fact]
    public async Task The_post_run_step_hygienes_then_smoke_tests_a_promoted_model_and_skips_a_rejected_one()
    {
        var t = Setup();
        loaded.AddRange(["m", "cinder-new"]);
        var calls = 0;
        t.D.SmokeSender = c =>
        {
            calls++;
            return Task.FromResult(Good(c));
        };
        t.D.EvalBefore = 0;
        var job = new TrainJob(["true"], t.Tmp, t.D.Platform);
        await t.D.PostRun(job, 0);
        Assert.Equal(["m"], stopped);
        Assert.True(calls > 10);
        var before = calls;
        var s = new TrainState(t.D.Adapters);
        ((JsonObject)s.Data["last_eval"]!)["passed"] = false;
        s.Save();
        await t.D.PostRun(job, 3);
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task Preflight_reports_broken_helper_scripts_and_counts_examples_off_the_loop()
    {
        var t = Setup(ready: true);
        var spied = 0;
        var old = TrainWork.Offload;
        TrainWork.Offload = work =>
        {
            spied++;
            return Task.Run(work);
        };
        try
        {
            t.D.HelperCheck = _ => Task.FromResult<string?>("the training helper scripts don't import (ImportError: nope)");
            var checks = await t.D.Preflight();
            Assert.False((bool)checks["ok"]!);
            Assert.Contains(((List<object?>)checks["problems"]!).Select(Py.Str), p => p.Contains("helper scripts"));
            Assert.True(spied >= 1);
            Assert.Equal(409, Run(t.D, async c => await Post(c, t.D, "/api/training/start", new Row { ["confirm"] = "RETRAIN" })).Status);
            Assert.Empty(argv);
        }
        finally
        {
            TrainWork.Offload = old;
        }
    }

    [Fact]
    public void Helper_import_failures_and_dry_run_reports_are_parsed()
    {
        Assert.Null(TrainPreflight.ImportProblem(0, ""));
        Assert.Contains("ImportError: boom", TrainPreflight.ImportProblem(1, "Traceback\nImportError: boom\n")!);
        Assert.Contains("import train_lora,train_scales,train_merge,train_recipe", TrainPreflight.ImportCode("/srv/x"));
        string[] good =
        [
            "recipe v2 dry run",
            "examples 812 (synthetic 600, real 100, negative 50, general 62), silent 12",
            "tools covered 70 of 73 (>= 4 each), uncovered [], never offered for a message [], skipped []",
            "training tokens 900000, estimated 62.5 min at 240 tokens/s (+ about 5.0 min for 6 held-out evals), budget 80 min",
            "dropped too long 0 (tool rows 0.0%), real dropped {}",
        ];
        var s = TrainPreflight.ParseDry(good);
        Assert.Equal(812, s.Examples);
        Assert.Equal(70, s.ToolsCovered);
        Assert.Equal(62.5, s.Minutes);
        Assert.Empty(TrainPreflight.DryProblems(s));
        var bad = good.Select(l => l.Replace("examples 812", "examples 120").Replace("covered 70", "covered 40").Replace("estimated 62.5", "estimated 140.0").Replace("rows 0.0%", "rows 3.5%")).Append("ERROR: 3.5% of the tool rows are longer than 4096 tokens").ToArray();
        var problems = TrainPreflight.DryProblems(TrainPreflight.ParseDry(bad));
        Assert.Equal(5, problems.Count);
        Assert.Single(TrainPreflight.DryProblems(TrainPreflight.ParseDry(["nothing useful"])));
    }

    [Fact]
    public void A_failed_dry_run_stops_the_pipeline_before_training_and_examples_build_in_the_background()
    {
        memory.SetOptin(7, true);
        memory.LogMessage(1, 7, "mia", "what should we do tonight", ts: 10);
        memory.LogMessage(1, 99, "Cinder", "movie night obviously", ts: 11, isBot: true);
        var tmp = Directory.CreateTempSubdirectory("cinder-dry-").FullName;
        var spied = 0;
        var trained = 0;
        var said = new List<string>();
        var old = TrainWork.Offload;
        TrainWork.Offload = work =>
        {
            spied++;
            return Task.Run(work);
        };
        try
        {
            var state = new TrainState(tmp);
            var code = TrainGate.Run(memory, state, tmp, "base", "you are cinder", (_, _, _) =>
            {
                trained++;
                return Task.CompletedTask;
            }, (_, _) => Task.FromResult("fine"), force: true, realTools: true, say: said.Add,
                dryCheck: _ => Task.FromResult(new List<string> { "only 10 examples in the stratified set, need 300" })).GetAwaiter().GetResult();
            Assert.Equal(TrainGate.PreflightFailed, code);
            Assert.Equal(0, trained);
            Assert.True(spied >= 2);
            Assert.Contains(said, s => s.Contains("preflight failed: only 10 examples"));
            Assert.Empty(state.ActiveList);
        }
        finally
        {
            TrainWork.Offload = old;
            Directory.Delete(tmp, true);
        }
    }

    [Fact]
    public async Task Nightly_switch_sets_a_daily_one_am_start_and_a_due_run_ignores_thresholds()
    {
        var t = Setup(ready: true, promoted: false);
        var on = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["nightly"] = true }));
        Assert.Equal(200, on.Status);
        Assert.True((bool)on.Json!["nightly"]!);
        var at = TrainAt.Read(memory)!;
        Assert.True(at.Daily);
        Assert.Equal("01:00", at.Time);
        Assert.True(at.At > clock.Now);
        Assert.Equal(400, Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["nightly"] = "yes" })).Status);
        clock.Now = at.At + 30;
        Assert.True(await t.D.SchedTick());
        Assert.Equal(["run+force"], argv);
        Assert.True(t.D.JobNightly);
        await t.D.JobWatch!;
        var summary = new TrainState(t.D.Adapters).Data["nightly_summary"]!;
        Assert.Contains("Nightly retrain", (string)summary["text"]!);
        Assert.Contains(notes, n => n.StartsWith("Nightly retrain"));
        var off = Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["nightly"] = false }));
        Assert.False((bool)off.Json!["nightly"]!);
        Assert.Null(TrainAt.Read(memory));
    }

    [Fact]
    public async Task A_promoted_nightly_run_summarises_scores_and_smoke_and_a_rollback_says_so()
    {
        var t = Setup();
        memory.SetState(Dash.NightlyKey, "1");
        t.D.JobNightly = true;
        t.D.EvalBefore = 0;
        t.D.SmokeSender = c => Task.FromResult(Good(c));
        var job = new TrainJob(["true"], t.Tmp, t.D.Platform);
        await t.D.PostRun(job, 0);
        var text = notes.Single();
        Assert.Contains("cinder-new", text);
        Assert.Contains("90.0% to 94.0%", text);
        Assert.Contains("smoke test", text);
        Assert.Contains("base model", text);
        notes.Clear();
        t.D.SmokeSender = c => Task.FromResult(Broken(c));
        await t.D.PostRun(job, 0);
        Assert.Contains("rolled it back", notes.Last());
    }

    [Fact]
    public async Task A_failed_nightly_run_leaves_the_old_model_and_says_why()
    {
        var t = Setup();
        t.D.JobNightly = true;
        var job = new TrainJob(["true"], t.Tmp, t.D.Platform);
        job.Add("preflight failed: only 10 examples in the stratified set, need 300");
        await t.D.PostRun(job, 5);
        Assert.Contains("untouched", notes.Single());
        Assert.Contains("only 10 examples", notes.Single());
    }

    [Fact]
    public async Task A_blocked_nightly_start_retries_until_six_then_gives_up_for_the_day()
    {
        var t = Setup(ready: false, promoted: false);
        Run(t.D, async c => await Post(c, t.D, "/api/train/settings", new Row { ["nightly"] = true }));
        var at = TrainAt.Read(memory)!;
        clock.Now = at.At + 60;
        Assert.False(await t.D.SchedTick());
        clock.Now = at.At + 4 * 3600 + 3000;
        Assert.False(await t.D.SchedTick());
        Assert.Equal(at.At, TrainAt.Read(memory)!.At);
        Assert.Empty(notes);
        clock.Now = at.At + 5 * 3600 + 5;
        Assert.False(await t.D.SchedTick());
        Assert.True(TrainAt.Read(memory)!.At > at.At);
        Assert.Contains(notes, n => n.Contains("skipped tonight"));
        Assert.Empty(argv);
    }

    [Fact]
    public async Task Run_logs_are_kept_ten_deep_and_served_to_the_owner_only()
    {
        var t = Setup(ready: true, promoted: false);
        var runs = Path.Join(t.D.Adapters, "runs");
        Directory.CreateDirectory(runs);
        for (var i = 0; i < 12; i++) File.WriteAllText(Path.Join(runs, "2020-01-" + (10 + i) + "-000000.log"), "old " + i);
        var (job, _) = await t.D.StartRun(true);
        await t.D.JobWatch!;
        Assert.Equal(10, t.D.RunLogs().Count);
        var mine = t.D.RunLogs()[0];
        Assert.EndsWith(".log", mine);
        Assert.Contains("done", File.ReadAllText(Path.Join(runs, mine)));
        Assert.Contains("done", File.ReadAllText(Path.Join(t.D.Adapters, "last-run.log")));
        var tab = Run(t.D, async c => await c.Get("/cinder/api/training", DashKit.K));
        Assert.Equal(200, tab.Status);
        Assert.Equal(mine, (string)tab.Json!["logs"]![0]!);
        var text = Run(t.D, async c => await c.Get("/cinder/api/training/log?name=" + mine, DashKit.K));
        Assert.Contains("loading base", text.Text);
        var evil = Run(t.D, async c => await c.Get("/cinder/api/training/log?name=..%2F..%2Fetc%2Fpasswd", DashKit.K));
        Assert.Equal(400, evil.Status);
        var anon = Run(t.D, async c => await c.Get("/cinder/api/training/log?name=" + mine));
        Assert.Equal(401, anon.Status);
    }

    [Fact]
    public async Task The_smoke_route_runs_in_the_background_and_stores_the_result()
    {
        var t = Setup();
        t.D.SmokeSender = c => Task.FromResult(Good(c));
        var r = Run(t.D, async c => await Post(c, t.D, "/api/training/smoke", new Row()));
        Assert.Equal(200, r.Status);
        await t.D.SmokeJob!;
        Assert.True((bool)t.D.SmokeLast()!["ok"]!);
        Assert.True((bool)t.D.SmokeLast()!["on_demand"]!);
        Assert.Empty(argv);
        var tab = Run(t.D, async c => await c.Get("/cinder/api/training", DashKit.K));
        Assert.NotNull(tab.Json!["smoke"]);
        await Task.CompletedTask;
    }
}
