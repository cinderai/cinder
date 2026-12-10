using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

public sealed class TrainLlm : ILlmClient, IModelService
{
    public int Unloaded;
    public string? Held { get; set; }
    public string Model => "m";
    public string Name => "llm";
    public JsonObject? LastStats => null;

    public Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default)
    {
        if (Held != null) throw new RuntimeError(Held);
        return Task.FromResult(new JsonObject { ["role"] = "assistant", ["content"] = "hi" });
    }

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);

    public Task Unload(CancellationToken ct = default)
    {
        Unloaded++;
        return Task.CompletedTask;
    }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class TrainGpu : IGpu
{
    public readonly TrainLlm Llm = new();
    public readonly List<string> Ensured = new();
    public int Released;
    public IReadOnlyDictionary<string, IModelService> Clients => new Dictionary<string, IModelService> { ["llm"] = Llm };
    public string? Held { get; set; }
    public bool Locked => false;
    public bool AnyLoading => false;
    public JsonObject Status() => new() { ["resident"] = new JsonArray(), ["used_mb"] = 0, ["budget_mb"] = 16000 };

    public Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default)
    {
        if (Held != null) throw new RuntimeError(Held);
        Ensured.Add(name);
        return Task.FromResult(new List<string>());
    }

    public Task Release(string name, CancellationToken ct = default) => Task.CompletedTask;

    public Task ReleaseAll(CancellationToken ct = default)
    {
        Released++;
        return Task.CompletedTask;
    }
}

[Collection("core")]
public class RetrainTests : IDisposable
{
    const string Script =
        "import sys, time, signal\n" +
        "signal.signal(signal.SIGTERM, lambda *a: (print('got term', flush=True), sys.exit(130)))\n" +
        "print('loading base', flush=True)\n" +
        "sys.stdout.write('step 1/3\\rstep 2/3\\rstep 3/3\\n'); sys.stdout.flush()\n" +
        "print('token=abcdefghijklmnop', flush=True)\n" +
        "time.sleep(%s)\n" +
        "print('promoted: cinder-x', flush=True)\n";

    readonly Memory memory = new(":memory:");
    readonly List<Tabs> made = new();

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    string Ready(Tabs t)
    {
        var b = Path.Join(t.Tmp, "base");
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Join(b, "config.json"), "{}");
        t.EnvVars["TRAIN_BASE_PATH"] = b;
        t.EnvVars["TRAIN_DISK_PATH"] = t.Tmp;
        t.EnvVars["TRAIN_MIN_DISK_GB"] = "0";
        t.EnvVars["TRAIN_MIN_VRAM_MB"] = "9000";
        t.EnvVars.Remove("TRAIN_PYTHON");
        return b;
    }

    Tabs Setup(int sleep = 30, bool ready = true)
    {
        var t = Build(memory);
        made.Add(t);
        if (ready) Ready(t);
        t.Bot.Gpu = new TrainGpu();
        memory.SetOptin(1, true);
        memory.LogMessage(General, 1, "mia", "what should we play tonight", ts: 10);
        memory.LogMessage(General, 99, "Cinder", "something with cats obviously", ts: 11, isBot: true);
        t.D.TrainArgv = (cmd, force) => ["python3", "-I", "-u", "-c", Py.F(Script, sleep), cmd, .. force ? new[] { "--force" } : []];
        t.D.StopGrace = 5;
        t.D.VramWait = 0;
        return t;
    }

    static TrainGpu G(Tabs t) => (TrainGpu)t.Bot.Gpu!;

    static async Task<(int Status, JsonNode? Json)> Get(LocalClient c, string path)
    {
        var r = await c.Get("/cinder" + path, DashKit.K);
        return (r.Status, r.Json);
    }

    static async Task<JsonNode> Until(LocalClient c, Func<JsonNode, bool> test, int tries = 100)
    {
        JsonNode? data = null;
        for (var i = 0; i < tries; i++)
        {
            data = (await Get(c, "/api/training")).Json!;
            if (test(data)) return data;
            await Task.Delay(50);
        }
        throw new Exception("never happened: " + data?.ToJsonString());
    }

    static Row Retrain => new() { ["confirm"] = "RETRAIN" };

    [Fact]
    public void Confirm_word()
    {
        var t = Setup();
        var output = Run(t.D, async c =>
        {
            var o = new List<(int Status, JsonNode? Json, byte[] Raw)>();
            foreach (var body in new[] { new Row(), new Row { ["confirm"] = "retrain" }, new Row { ["confirm"] = "RETRAIN " } })
                o.Add(await Post(c, t.D, "/api/training/start", body));
            return o;
        });
        Assert.Equal([400, 400, 400], output.Select(x => x.Status));
        Assert.Contains("RETRAIN", (string)output[0].Json!["error"]!);
        Assert.True(t.D.Job == null && G(t).Released == 0);
        Assert.Equal([0L, 0, 0], memory.AuditRows().Select(r => r.Long("ok")));
    }

    [Fact]
    public void Preflight_refusals()
    {
        var t = Setup();
        var ready = Path.Join(t.Tmp, "base");
        var env = t.EnvVars;
        var o = Run(t.D, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json)>();
            async Task Start(string key) => o[key] = await Post(c, t.D, "/api/training/start", Retrain) is var r ? (r.Status, r.Json) : default;
            env.Remove("TRAIN_BASE_PATH");
            await Start("unset");
            env["TRAIN_BASE_PATH"] = Path.Join(t.Tmp, "nope");
            await Start("missing");
            env["TRAIN_BASE_PATH"] = t.Tmp;
            await Start("not_hf");
            env["TRAIN_BASE_PATH"] = ready;
            env["TRAIN_DISK_PATH"] = Path.Join(t.Tmp, "gone");
            await Start("disk");
            env["TRAIN_DISK_PATH"] = t.Tmp;
            env["TRAIN_MIN_DISK_GB"] = "999999";
            await Start("full");
            env["TRAIN_MIN_DISK_GB"] = "0";
            t.D.ImportCheck = _ => Task.FromResult(new Row { ["peft"] = "ModuleNotFoundError: No module named 'peft'" });
            await Start("imports");
            o["check"] = await Get(c, "/api/training/check");
            return o;
        });
        Assert.All(o.Where(kv => kv.Key != "check"), kv => Assert.Equal(409, kv.Value.Status));
        Assert.Contains("TRAIN_BASE_PATH isn't set", (string)o["unset"].Json!["error"]!);
        Assert.Contains("doesn't exist", (string)o["missing"].Json!["error"]!);
        Assert.Contains("config.json", (string)o["not_hf"].Json!["error"]!);
        Assert.Contains("can't check free disk", (string)o["disk"].Json!["error"]!);
        Assert.Contains("GB free", (string)o["full"].Json!["error"]!);
        Assert.Contains("can't import peft", (string)o["imports"].Json!["error"]!);
        var check = o["check"].Json!;
        Assert.True(o["check"].Status == 200 && !(bool)check["ok"]! && (string?)check["info"]!["imports"]!["peft"] != "ok" && (string?)check["info"]!["imports"]!["torch"] == "ok");
        Assert.True(t.D.Job == null && G(t).Released == 0 && t.D.Blocked == null);
    }

    [Fact]
    public void No_opted_in_examples_refuses()
    {
        var t = Build(memory);
        made.Add(t);
        Ready(t);
        t.Bot.Gpu = new TrainGpu();
        memory.LogMessage(General, 2, "bo", "what should we play tonight", ts: 10);
        memory.LogMessage(General, 99, "Cinder", "something with cats obviously", ts: 11, isBot: true);
        var (status, data, _) = Run(t.D, c => Post(c, t.D, "/api/training/start", Retrain));
        Assert.True(status == 409 && ((string)data!["error"]!).Contains("no training examples"));
    }

    [Fact]
    public void Low_vram_after_unload_refuses_and_lets_go()
    {
        var t = Setup();
        t.D.Smi = () => Task.FromResult("RTX, 12000, 16000, 3\n");
        var (status, data, _) = Run(t.D, c => Post(c, t.D, "/api/training/start", Retrain));
        Assert.True(status == 409 && ((string)data!["error"]!).Contains("4000 MB VRAM free"));
        var gpu = G(t);
        Assert.True(gpu.Released == 1 && gpu.Llm.Unloaded == 1);
        Assert.True(gpu.Held == null && gpu.Llm.Held == null && t.D.Job == null);
    }

    [Fact]
    public void Force_run_lock_progress_cancel()
    {
        var t = Setup();
        var gpu = G(t);
        var llm = gpu.Llm;
        var o = Run(t.D, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json)>();
            async Task<(int, JsonNode?)> P(string path, Row? body = null)
            {
                var r = await Post(c, t.D, path, body);
                return (r.Status, r.Json);
            }
            o["start"] = await P("/api/training/start", Retrain);
            o["again"] = await P("/api/training/start", Retrain);
            o["check"] = await Get(c, "/api/training/check");
            o["rollback"] = await P("/api/training/rollback", new Row { ["confirm"] = "rollback" });
            await Assert.ThrowsAsync<RuntimeError>(() => gpu.Ensure("llm"));
            await Assert.ThrowsAsync<RuntimeError>(() => llm.Chat([]));
            o["image"] = await P("/api/images/make", new Row { ["prompt"] = "a cat" });
            o["live"] = (200, await Until(c, s => s["tail"]!.AsArray().Any(line => ((string)line!).Contains("step 3/3"))));
            o["cancel"] = await P("/api/training/cancel");
            o["after"] = await Get(c, "/api/training");
            o["cancel2"] = await P("/api/training/cancel");
            return o;
        });
        Assert.True(o["start"].Status == 200 && (long)o["start"].Json!["pid"]! != 0);
        Assert.True(o["again"].Status == 409 && ((string)o["again"].Json!["error"]!).Contains("already"));
        Assert.True(o["check"].Status == 409 && o["rollback"].Status == 409);
        Assert.True(o["image"].Status >= 500 && ((string)o["image"].Json!["error"]!).Contains("training"));
        var live = o["live"].Json!;
        Assert.True((string?)live["run"]!["state"] == "running" && (bool)live["run"]!["forced"]! && (bool)live["gpu_held"]!);
        var tail = live["tail"]!.AsArray().Select(x => (string)x!).ToHashSet();
        Assert.Subset(tail, new HashSet<string> { "loading base", "step 1/3", "step 2/3", "step 3/3" });
        Assert.DoesNotContain(tail, line => line.Contains("abcdefghijklmnop"));
        Assert.Equal(200, o["cancel"].Status);
        var after = o["after"].Json!;
        Assert.True((string?)after["run"]!["state"] == "cancelled" && !(bool)after["gpu_held"]!);
        Assert.Contains("got term", after["tail"]!.AsArray().Select(x => (string)x!));
        Assert.Equal(409, o["cancel2"].Status);
        Assert.True(gpu.Released == 1 && llm.Unloaded == 1);
        Assert.True(gpu.Held == null && llm.Held == null);
        Assert.Equal(["llm"], gpu.Ensured);
        var rows = memory.AuditRows().Select(r => ((string?)r.Get("action"), r.Long("ok"))).ToList();
        Assert.Contains(("/api/training/start", 1L), rows);
        Assert.Contains(("/api/training/start", 0L), rows);
        Assert.Contains(("/training/cancelled", 0L), rows);
        Assert.Contains(("/api/training/cancel", 1L), rows);
        Assert.StartsWith("loading base", File.ReadAllText(Path.Join(t.Data, "adapters", "last-run.log")));
    }

    [Fact]
    public void Run_finishes_and_lets_models_back()
    {
        var t = Setup(sleep: 0);
        var tab = Run(t.D, async c =>
        {
            await Post(c, t.D, "/api/training/start", Retrain);
            await t.D.JobWatch!;
            for (var i = 0; i < 100 && G(t).Ensured.Count == 0; i++) await Task.Delay(10);
            return (await Get(c, "/api/training")).Json!;
        });
        Assert.True((string?)tab["run"]!["state"] == "finished" && (long)tab["run"]!["code"]! == 0);
        Assert.Contains("promoted: cinder-x", tab["tail"]!.AsArray().Select(x => (string)x!));
        Assert.True(G(t).Ensured.SequenceEqual(["llm"]) && t.D.Blocked == null);
        Assert.Contains(("/training/finished", 1L), memory.AuditRows().Select(r => ((string?)r.Get("action"), r.Long("ok"))));
    }

    [Fact]
    public void Rollback()
    {
        var t = Setup(ready: false);
        t.D.TrainArgv = (cmd, force) => ["python3", "-I", "-c", "import sys; print(sys.argv[1]); print('qwen3:8b')", cmd];
        var adapters = Path.Join(t.Data, "adapters");
        var o = Run(t.D, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json)>();
            var w = await Post(c, t.D, "/api/training/rollback", new Row { ["confirm"] = "yes" });
            o["word"] = (w.Status, w.Json);
            var n = await Post(c, t.D, "/api/training/rollback", new Row { ["confirm"] = "rollback" });
            o["none"] = (n.Status, n.Json);
            Directory.CreateDirectory(adapters);
            File.WriteAllText(Path.Join(adapters, "state.json"), Py.JsonDumps(new Row
            {
                ["active"] = new List<object?> { "cinder-2026-12-01-010101" }, ["last_ts"] = 5L,
                ["last_eval"] = new Row { ["model"] = "cinder-2026-12-01-010101", ["passed"] = true, ["ts"] = 5L },
            }));
            File.WriteAllText(Path.Join(adapters, "active_model.txt"), "cinder-2026-12-01-010101");
            Directory.CreateDirectory(Path.Join(adapters, "2026-12-01-010101"));
            File.WriteAllText(Path.Join(adapters, "2026-12-01-010101", "examples.json"), "{\"count\": 40}");
            o["tab"] = await Get(c, "/api/training");
            var ok = await Post(c, t.D, "/api/training/rollback", new Row { ["confirm"] = "rollback" });
            o["ok"] = (ok.Status, ok.Json);
            return o;
        });
        Assert.True(o["word"].Status == 400 && o["none"].Status == 409);
        var tab = o["tab"].Json!;
        Assert.True((string?)tab["active_model"] == "cinder-2026-12-01-010101" && (bool)tab["can_rollback"]! && (bool)tab["eval"]!["passed"]!);
        var first = tab["adapters"]![0]!;
        Assert.True((string?)first["name"] == "cinder-2026-12-01-010101" && (long)first["examples"]! == 40 && (bool)first["active"]!);
        Assert.Equal((200, "{\"ok\":true,\"now\":\"qwen3:8b\"}"), (o["ok"].Status, o["ok"].Json!.ToJsonString()));
    }

    [Fact]
    public void Job_splits_and_caps_lines()
    {
        var tmp = Directory.CreateTempSubdirectory("cinder-job-").FullName;
        try
        {
            var job = new TrainJob(["python3", "-I", "-c", "import sys; sys.stdout.write('a\\rb\\n' + 'x' * 900 + '\\nlast')"], tmp, DashKit.Platform(),
                redact: s => s.Replace("b", "[b]"), keep: 3);
            job.Start().GetAwaiter().GetResult();
            var code = job.Wait().GetAwaiter().GetResult();
            Assert.True(code == 0 && (string?)job.Info()["state"] == "finished");
            Assert.Equal(["[b]", new string('x', 500), "last"], job.Lines.ToList());
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [Fact]
    public void Real_launch_command_and_import_check()
    {
        var t = Build(memory);
        made.Add(t);
        var output = new CaptureOutput();
        var platform = new Platform { Clock = SystemClock.Instance, Random = new PyRandom(), Secrets = SystemSecrets.Instance, Files = RealFileSystem.Instance, Processes = ProcessRunner.Instance, Out = output, Env = new Env(new Dictionary<string, string>()) };
        Assert.Equal(0, TrainGate.Main(["--help"], platform).GetAwaiter().GetResult());
        Assert.Contains(output.Lines, l => l.Contains("rollback"));
        var argv = t.D.DefaultArgv("run", true);
        Assert.Equal(["run", "--force"], argv[^2..]);
        var broken = t.D.CheckImports("python3").GetAwaiter().GetResult();
        Assert.Subset(new HashSet<string> { "torch", "transformers", "peft", "trl", "datasets", "bitsandbytes", "accelerate" }, broken.Keys.ToHashSet());
        Assert.True(!broken.ContainsKey("python") && broken.Values.All(Py.Truthy));
    }
}
