using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public partial class TrainTests : IDisposable
{
    const string Good = "sure here is a plan for tonight with some snacks and a movie";
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-train-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        Directory.Delete(tmp, true);
    }

    static Func<string, string, Task<string>> FakeGen(Dictionary<string, string> table) => (model, prompt) => Task.FromResult(table[model]);

    static T Sync<T>(Task<T> t) => t.GetAwaiter().GetResult();

    [Fact]
    public void Threshold()
    {
        memory.LogMessage(1, 7, "mia", "one", ts: 5);
        memory.LogMessage(1, 8, "joe", "two", ts: 6);
        memory.LogMessage(1, 99, "Cinder", "bot", ts: 7, isBot: true);
        memory.LogMessage(1, 7, "mia", "three", ts: 1);
        memory.SetOptin(7, true);
        Assert.Equal((true, 1), TrainGate.EnoughNew(memory, 2, 1));
        Assert.Equal((false, 1), TrainGate.EnoughNew(memory, 2, 2));
        Assert.Equal((true, 2), TrainGate.EnoughNew(memory, 0, 2));
    }

    [Fact]
    public void Eval_gate()
    {
        Assert.True(Sync(TrainGate.Evaluate(FakeGen(new() { ["b"] = Good, ["n"] = Good }), "b", "n", ["x", "y"])).Ok);
        Assert.False(Sync(TrainGate.Evaluate(FakeGen(new() { ["b"] = Good, ["n"] = "I'm sorry, I can't help with that" }), "b", "n", ["x"])).Ok);
        Assert.False(Sync(TrainGate.Evaluate(FakeGen(new() { ["b"] = Good, ["n"] = string.Concat(Enumerable.Repeat("lol ", 30)) }), "b", "n", ["x"])).Ok);
        Assert.False(Sync(TrainGate.Evaluate(FakeGen(new() { ["b"] = Good, ["n"] = "" }), "b", "n", ["x", "y", "z", "w"])).Ok);
    }

    [Fact]
    public void Gpu_idle()
    {
        Func<IReadOnlyList<string>, Task<ProcessResult>> Run(string output, int code = 0) => _ => Task.FromResult(new ProcessResult(code, Py.Utf8(output), []));
        Assert.True(Sync(TrainGate.GpuIdle(Run("3, 1000\n"))));
        Assert.False(Sync(TrainGate.GpuIdle(Run("90, 1000\n"))));
        Assert.False(Sync(TrainGate.GpuIdle(Run("3, 12000\n"))));
        Assert.False(Sync(TrainGate.GpuIdle(Run("", 1))));
        Assert.False(Sync(TrainGate.GpuIdle(_ => throw new FileNotFoundException())));
    }

    [Fact]
    public void Promote_and_rollback()
    {
        var state = new TrainState(tmp);
        var calls = new List<string[]>();
        Func<string[], Task> run = a =>
        {
            calls.Add(a);
            return Task.CompletedTask;
        };
        var folder = Path.Combine(tmp, "d1");
        Directory.CreateDirectory(folder);
        var (ok, _, _) = Sync(TrainGate.PromoteAdapter(folder, "cinder-d1", "base", FakeGen(new() { ["base"] = Good, ["cinder-d1"] = Good }), state, run));
        Assert.True(ok && new TrainState(tmp).Active("base") == "cinder-d1");
        Assert.Contains("ADAPTER", File.ReadAllText(Path.Combine(folder, "Modelfile")));
        var bad = Path.Combine(tmp, "d2");
        Directory.CreateDirectory(bad);
        (ok, _, _) = Sync(TrainGate.PromoteAdapter(bad, "cinder-d2", "base", FakeGen(new() { ["cinder-d1"] = Good, ["cinder-d2"] = "" }), state, run));
        Assert.True(!ok && state.Active("base") == "cinder-d1" && !Directory.Exists(bad));
        Assert.Contains(calls, c => c.SequenceEqual(["rm", "cinder-d2"]));
        Assert.Equal("cinder-d1", File.ReadAllText(Path.Combine(tmp, "active_model.txt")));
        Assert.Equal("base", Sync(TrainGate.DoRollback(state, "base", run)));
        Assert.False(File.Exists(Path.Combine(tmp, "active_model.txt")));
        Assert.Contains(calls, c => c.SequenceEqual(["rm", "cinder-d1"]));
    }

    [Fact]
    public void Merge_promote_builds_modelfile_from_live_model_and_cleans_up()
    {
        var state = new TrainState(tmp);
        var calls = new List<string[]>();
        Func<string[], Task> run = a =>
        {
            calls.Add(a);
            return Task.CompletedTask;
        };
        var folder = Path.Combine(tmp, "m1");
        Directory.CreateDirectory(folder);
        string? seenModelfile = null;
        var step = new TrainGate.MergeStep(
            (adapter, outDir) =>
            {
                Assert.Equal(folder, adapter);
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "config.json"), "{}");
                return Task.CompletedTask;
            },
            live => Task.FromResult("# Modelfile generated\nFROM /blobs/sha256-abc\nADAPTER /old\nTEMPLATE \"\"\"hi\"\"\"\nPARAMETER temperature 0.6\n"),
            "q4_K_M");
        var (ok, _, _) = Sync(TrainGate.PromoteAdapter(folder, "cinder-m1", "base", FakeGen(new() { ["base"] = Good, ["cinder-m1"] = Good }), state, a =>
        {
            if (a[0] == "create") seenModelfile = File.ReadAllText(a[3]);
            return run(a);
        }, step));
        Assert.True(ok);
        Assert.Equal(["create", "cinder-m1", "-f", Path.Combine(folder, "Modelfile"), "-q", "q4_K_M"], calls[0]);
        Assert.StartsWith("FROM " + Path.Combine(folder, "merged") + "\n", seenModelfile);
        Assert.DoesNotContain("ADAPTER", seenModelfile);
        Assert.DoesNotContain("/blobs/", seenModelfile);
        Assert.Contains("PARAMETER temperature 0.6", seenModelfile);
        Assert.False(Directory.Exists(Path.Combine(folder, "merged")));
    }

    [Fact]
    public void Merge_failure_leaves_no_merged_folder()
    {
        var state = new TrainState(tmp);
        var folder = Path.Combine(tmp, "m2");
        Directory.CreateDirectory(folder);
        var step = new TrainGate.MergeStep(
            (adapter, outDir) =>
            {
                Directory.CreateDirectory(outDir);
                throw new InvalidOperationException("merge broke");
            },
            live => Task.FromResult(""), "q4_K_M");
        Assert.ThrowsAny<Exception>(() => Sync(TrainGate.PromoteAdapter(folder, "cinder-m2", "base", FakeGen(new()), state, _ => Task.CompletedTask, step)));
        Assert.False(Directory.Exists(Path.Combine(folder, "merged")));
    }

    [Fact]
    public void Adapter_is_kept_and_failed_merge_is_saved_for_debugging()
    {
        var keep = Path.Combine(tmp, "kept");
        var folder = Path.Combine(tmp, "k1");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "adapter_model.safetensors"), "weights");
        File.WriteAllText(Path.Combine(folder, "adapter_config.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "other.bin"), "x");
        var dest = TrainGate.KeepAdapter(folder, keep, "stamp1");
        Assert.Equal(Path.Combine(keep, "stamp1"), dest);
        Assert.Equal("weights", File.ReadAllText(Path.Combine(keep, "stamp1", "adapter_model.safetensors")));
        Assert.False(File.Exists(Path.Combine(keep, "stamp1", "other.bin")));
        Assert.Null(TrainGate.KeepAdapter(folder, "", "stamp1"));

        var step = new TrainGate.MergeStep(
            (adapter, outDir) =>
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "config.json"), "{}");
                return Task.CompletedTask;
            },
            live => Task.FromResult("FROM x\n"), "q4_K_M", keep);
        var state = new TrainState(tmp);
        Func<string[], Task> fail = a => a[0] == "create" ? throw new InvalidOperationException("ollama broke") : Task.CompletedTask;
        Assert.ThrowsAny<Exception>(() => Sync(TrainGate.PromoteAdapter(folder, "cinder-k1", "base", FakeGen(new()), state, fail, step)));
        Assert.True(File.Exists(Path.Combine(keep, "last-failed-merge", "config.json")));
        Assert.False(Directory.Exists(Path.Combine(folder, "merged")));
        Assert.True(File.Exists(Path.Combine(keep, "stamp1", "adapter_model.safetensors")));
    }

    [Fact]
    public void Gguf_mode_points_from_at_the_file_and_skips_the_ollama_quantize_flag()
    {
        var state = new TrainState(tmp);
        var calls = new List<string[]>();
        string? mf = null;
        var folder = Path.Combine(tmp, "g1");
        Directory.CreateDirectory(folder);
        var step = new TrainGate.MergeStep((a, o) => { Directory.CreateDirectory(o); return Task.CompletedTask; }, live => Task.FromResult("FROM /x\nPARAMETER top_k 20\n"), "", "", "cinder.gguf");
        Sync(TrainGate.PromoteAdapter(folder, "cinder-g1", "base", FakeGen(new() { ["base"] = Good, ["cinder-g1"] = Good }), state, a =>
        {
            calls.Add(a);
            if (a[0] == "create") mf = File.ReadAllText(a[3]);
            return Task.CompletedTask;
        }, step));
        Assert.StartsWith("FROM " + Path.Combine(folder, "merged", "cinder.gguf") + "\n", mf);
        Assert.DoesNotContain("-q", calls[0]);
    }

    static ToolScore TScore(string model, int passed, int leaks = 0) =>
        new(model, 100, passed, 0, leaks, passed / 100.0, leaks / 100.0, new JsonObject(), []);

    [Fact]
    public void Tool_gate_rejects_a_model_that_lost_its_tool_calling()
    {
        var state = new TrainState(tmp);
        var calls = new List<string[]>();
        var folder = Path.Combine(tmp, "t1");
        Directory.CreateDirectory(folder);
        var tool = new TrainGate.ToolGate(m => Task.FromResult(m == "base" ? TScore(m, 93) : TScore(m, 40, 30)));
        var (ok, _, _) = Sync(TrainGate.PromoteAdapter(folder, "cinder-t1", "base", FakeGen(new() { ["base"] = Good, ["cinder-t1"] = Good }), state, a => { calls.Add(a); return Task.CompletedTask; }, null, tool));
        Assert.False(ok);
        Assert.False(tool.Ok);
        Assert.Contains("floor", tool.Why);
        Assert.Equal("base", state.Active("base"));
        Assert.Contains(calls, c => c.SequenceEqual(["rm", "cinder-t1"]));
        Assert.Equal(0.4, (double)tool.ToJson()["tool_score"]!["new"]!);
    }

    [Fact]
    public void Tool_gate_lets_an_equal_model_through()
    {
        var state = new TrainState(tmp);
        var folder = Path.Combine(tmp, "t2");
        Directory.CreateDirectory(folder);
        var tool = new TrainGate.ToolGate(m => Task.FromResult(TScore(m, 92)));
        var (ok, _, _) = Sync(TrainGate.PromoteAdapter(folder, "cinder-t2", "base", FakeGen(new() { ["base"] = Good, ["cinder-t2"] = Good }), state, _ => Task.CompletedTask, null, tool));
        Assert.True(ok && tool.Ok);
        Assert.Equal("cinder-t2", state.Active("base"));
    }

    [Fact]
    public void Scale_is_picked_before_the_merge()
    {
        var state = new TrainState(tmp);
        var folder = Path.Combine(tmp, "s1");
        Directory.CreateDirectory(folder);
        var order = new List<string>();
        var step = new TrainGate.MergeStep((a, o) => { order.Add("merge"); Directory.CreateDirectory(o); return Task.CompletedTask; }, live => Task.FromResult("FROM x\n"), "", "", "cinder.gguf", a => { order.Add("scale"); return Task.CompletedTask; });
        Sync(TrainGate.PromoteAdapter(folder, "cinder-s1", "base", FakeGen(new() { ["base"] = Good, ["cinder-s1"] = Good }), state, _ => Task.CompletedTask, step));
        Assert.Equal(["scale", "merge"], order);
    }

    void Chat(bool opted = true)
    {
        memory.LogMessage(1, 7, "mia", "what should we do tonight", ts: 10);
        memory.LogMessage(1, 99, "Cinder", "movie night obviously", ts: 11, isBot: true);
        if (opted) memory.SetOptin(7, true);
    }

    sealed record GateResult(int Code, TrainState State, List<(List<JsonObject> Examples, string Folder, string BasePath)> Trained, List<string[]> Calls, List<string> Said);

    GateResult GateRun(Func<string, string, Task<string>> gen, bool force = true, Func<List<JsonObject>, string, string, Task>? train = null)
    {
        var trained = new List<(List<JsonObject>, string, string)>();
        var calls = new List<string[]>();
        var said = new List<string>();
        Task FakeTrain(List<JsonObject> examples, string folder, string basePath)
        {
            trained.Add((examples, folder, basePath));
            Directory.CreateDirectory(folder);
            return Task.CompletedTask;
        }
        var state = new TrainState(tmp);
        var code = Sync(TrainGate.Run(memory, state, tmp, "base", "you are cinder", train ?? FakeTrain, gen, force: force, threshold: 300,
            basePath: "/models/base", idle: () => Task.FromResult(false), runOllama: a =>
            {
                calls.Add(a);
                return Task.CompletedTask;
            }, clock: () => 1764870000.0, say: said.Add));
        return new GateResult(code, state, trained, calls, said);
    }

    [Fact]
    public void Force_skips_threshold_and_idle_only()
    {
        Chat();
        var r = GateRun(FakeGen(new() { ["base"] = Good }), force: false);
        Assert.True(r.Code == 0 && r.Trained.Count == 0 && r.Said.Contains("not enough new messages, skipping"));
        r = GateRun((m, p) => Task.FromResult(Good));
        Assert.True(r.Code == 0 && r.Trained.Count == 1 && r.Trained[0].BasePath == "/models/base");
        var name = r.State.Active("base");
        Assert.True(name.StartsWith("cinder-") && File.ReadAllText(Path.Combine(tmp, "active_model.txt")) == name);
        var eval = (JsonObject)r.State.Data["last_eval"]!;
        Assert.True((bool)eval["passed"]! && (bool)eval["forced"]! && Py.Truthy(PyJson.ToPlain(r.State.Data["last_ts"])));
    }

    [Fact]
    public void Force_keeps_opt_in_and_cleaning()
    {
        Chat(opted: false);
        var r = GateRun((m, p) => Task.FromResult(Good));
        Assert.True(r.Code == 2 && r.Trained.Count == 0 && r.Said.Contains("nothing to train on"));
        memory.SetOptin(7, true);
        memory.LogMessage(1, 99, "Cinder", "look https://x.io", ts: 12, isBot: true);
        r = GateRun((m, p) => Task.FromResult(Good));
        var texts = r.Trained[0].Examples.SelectMany(e => ((JsonArray)e["messages"]!).Select(t => (string)t!["content"]!)).ToList();
        Assert.True(r.Code == 0 && !texts.Any(t => t.Contains("https://")) && texts.Contains("user1: what should we do tonight"));
    }

    [Fact]
    public void Force_keeps_eval_gate()
    {
        Chat();
        var r = GateRun((m, p) => Task.FromResult(Good));
        var first = r.State.Active("base");
        r = GateRun((m, p) => Task.FromResult(m != first ? "" : Good));
        var second = "cinder-" + Path.GetFileName(r.Trained[0].Folder);
        Assert.True(r.Code == 3 && second != first);
        Assert.True(new TrainState(tmp).Active("base") == first && Directory.Exists(Path.Combine(tmp, first["cinder-".Length..])));
        Assert.True(!Directory.Exists(r.Trained[0].Folder) && r.Calls.Any(c => c.SequenceEqual(["rm", second])) && !r.Calls.Any(c => c.SequenceEqual(["rm", first])));
        var eval = (JsonObject)new TrainState(tmp).Data["last_eval"]!;
        Assert.True((string)eval["model"]! == second && !(bool)eval["passed"]!);
    }

    [Fact]
    public void Cancel_mid_training_cleans_up()
    {
        Chat();
        Task Stuck(List<JsonObject> examples, string folder, string basePath)
        {
            Directory.CreateDirectory(folder);
            throw new KeyboardInterrupt();
        }
        Assert.Throws<KeyboardInterrupt>(() => GateRun((m, p) => Task.FromResult(Good), train: Stuck));
        Assert.Empty(Directory.GetDirectories(tmp));
        var state = new TrainState(tmp);
        Assert.True(((JsonArray)state.Data["active"]!).Count == 0 && Py.Int(PyJson.ToPlain(state.Data["last_ts"])) == 0);
    }

    [Fact]
    public void Lock_is_single()
    {
        var first = TrainGate.HoldLock(tmp);
        Assert.True(first != null && TrainGate.HoldLock(tmp) == null);
        first!.Dispose();
        var again = TrainGate.HoldLock(tmp);
        Assert.NotNull(again);
        again!.Dispose();
    }
}
