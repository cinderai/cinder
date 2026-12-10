using System.ComponentModel;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class TrainJob
{
    readonly Platform platform;

    public TrainJob(IReadOnlyList<string> argv, string cwd, Platform platform, string? log = null, Func<string, string>? redact = null, int keep = 300, Func<double>? clock = null, IReadOnlyDictionary<string, string>? env = null)
    {
        this.platform = platform;
        Argv = argv;
        Cwd = cwd;
        Log = string.IsNullOrEmpty(log) ? null : log;
        Redact = redact ?? (s => s);
        Keep = keep;
        Clock = clock ?? platform.Clock.Time;
        Env = env;
    }

    public IReadOnlyList<string> Argv { get; }
    public string Cwd { get; }
    public string? Log { get; }
    public string? Mirror { get; set; }
    public Func<string, string> Redact { get; }
    public int Keep { get; }
    public Func<double> Clock { get; }
    public IReadOnlyDictionary<string, string>? Env { get; }
    public List<string> Lines { get; } = new();
    public IProcessHandle? Proc { get; private set; }
    public Task? Reader { get; private set; }
    public double? Started { get; private set; }
    public double? Ended { get; private set; }
    public int? Code { get; private set; }
    public bool Cancelled { get; private set; }

    public bool Running => Proc != null && Code == null;

    public Task Start()
    {
        if (Log != null)
        {
            platform.Files.MakeDirs(Path.GetDirectoryName(Path.GetFullPath(Log))!);
            platform.Files.WriteText(Log, "");
        }
        if (Mirror != null)
        {
            platform.Files.MakeDirs(Path.GetDirectoryName(Path.GetFullPath(Mirror))!);
            platform.Files.WriteText(Mirror, "");
        }
        Proc = platform.Processes.Spawn(Argv, Env, Cwd, newSession: true, mergeStderr: true);
        Started = Clock();
        Reader = Read();
        return Task.CompletedTask;
    }

    public void Add(string line)
    {
        line = Py.Head(Redact(line), 500);
        if (Py.Strip(line).Length == 0) return;
        Lines.Add(line);
        if (Lines.Count > Keep) Lines.RemoveAt(0);
        foreach (var target in new[] { Log, Mirror })
        {
            if (target == null) continue;
            try
            {
                platform.Files.AppendText(target, line + "\n");
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async Task Read()
    {
        await foreach (var line in Proc!.Lines()) Add(line);
    }

    public async Task<int?> Wait()
    {
        var code = await Proc!.Wait();
        await Reader!;
        if (Code == null)
        {
            Code = code;
            Ended = Clock();
        }
        return Code;
    }

    public void Signal(int sig)
    {
        try
        {
            Proc!.Signal(sig, group: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
        }
    }

    public async Task<int?> Stop(int grace = 20)
    {
        if (!Running) return Code;
        Cancelled = true;
        Signal(15);
        if (!await platform.Clock.WaitDone(Proc!.Wait(), grace))
        {
            Add(Py.F("didn't stop in %ds, killing it", grace));
            Signal(9);
        }
        return await Wait();
    }

    public Row Info()
    {
        string? outcome = null;
        if (Code is { } code) outcome = Cancelled ? "cancelled" : Dash.Outcomes.TryGetValue(code, out var known) ? known : Py.F("failed (exit %s)", code);
        return new Row
        {
            ["state"] = Running ? "running" : outcome ?? "starting",
            ["started"] = Started,
            ["ended"] = Ended,
            ["code"] = Code,
            ["pid"] = Proc?.Pid,
            ["cancelled"] = Cancelled,
        };
    }
}

public partial class Dash
{
    public static readonly string[] Libs = ["torch", "transformers", "peft", "trl", "datasets", "bitsandbytes", "accelerate"];

    public static readonly string Imports =
        "import importlib, json\n" +
        "bad = {}\n" +
        "for n in ('torch', 'transformers', 'peft', 'trl', 'datasets', 'bitsandbytes', 'accelerate'):\n" +
        "    try:\n" +
        "        importlib.import_module(n)\n" +
        "    except BaseException as e:\n" +
        "        bad[n] = (type(e).__name__ + ': ' + str(e))[:200]\n" +
        "print('\\n' + json.dumps(bad))\n";

    public static readonly PyRegex Split = Py.Re(@"[\r\n]");

    public static readonly Dictionary<int, string> Outcomes = new() { [0] = "finished", [2] = "nothing to train on", [3] = "rejected by the eval gate", [4] = "another run holds the lock", [5] = "preflight failed", [130] = "cancelled" };

    public const string Busy = "the gpu is busy with training, she's offline until it ends";

    public static List<string> Self { get; set; } = SelfArgv();

    static List<string> SelfArgv()
    {
        var exe = Environment.ProcessPath ?? "cinder";
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        return Path.GetFileNameWithoutExtension(exe) == "dotnet" && !string.IsNullOrEmpty(entry) ? [exe, entry] : [exe];
    }

    public static string Setting(Env env, string name, string fallback)
    {
        var value = env.Get(name, "");
        return Py.Strip(value).Length > 0 ? Py.Strip(value) : fallback;
    }

    public static double Number(Env env, string name, double fallback)
    {
        var value = Setting(env, name, "");
        if (value.Length == 0) return fallback;
        try
        {
            return Py.ParseFloat(value);
        }
        catch (ValueError)
        {
            return fallback;
        }
    }

    public string CodeRoot { get; set; } = "";
    public TrainJob? Job { get; set; }
    public bool JobForced { get; set; }
    public Task? JobWatch { get; set; }
    public bool Checking { get; set; }
    public Row? Checks { get; set; }
    public List<IHeld>? Blocked { get; set; }
    public int StopGrace { get; set; } = 20;
    public double VramWait { get; set; } = 15;
    public Func<string, Task<Row>> ImportCheck { get; set; } = null!;
    public Func<string, bool, List<string>> TrainArgv { get; set; } = null!;

    partial void TrainingSetup()
    {
        CodeRoot = Config.Root;
        Job = null;
        JobForced = false;
        JobWatch = null;
        Checking = false;
        Checks = null;
        Blocked = null;
        StopGrace = 20;
        VramWait = 15;
        ImportCheck = CheckImports;
        HelperCheck = CheckHelpers;
        TrainArgv = DefaultArgv;
    }

    public string Adapters => System.IO.Path.Join(Data, "adapters");

    public Row TrainSettings()
    {
        var env = Platform.Env;
        return new Row
        {
            ["base_path"] = Setting(env, "TRAIN_BASE_PATH", ""),
            ["python"] = Setting(env, "TRAIN_PYTHON", "python3"),
            ["disk_path"] = Setting(env, "TRAIN_DISK_PATH", "/srv/cinder"),
            ["min_vram_mb"] = Number(env, "TRAIN_MIN_VRAM_MB", 9000),
            ["min_disk_gb"] = Number(env, "TRAIN_MIN_DISK_GB", 10),
        };
    }

    public List<string> DefaultArgv(string cmd, bool force = false)
    {
        List<string> argv = [.. Self, "train_gate", cmd];
        if (force) argv.Add("--force");
        return argv;
    }

    static string OsError(Win32Exception err, string file) => err.NativeErrorCode switch
    {
        2 => Py.F("[Errno 2] No such file or directory: %r", file),
        13 => Py.F("[Errno 13] Permission denied: %r", file),
        var n => Py.F("[Errno %d] %s: %r", n, err.Message, file),
    };

    public async Task<Row> CheckImports(string python)
    {
        ProcessResult result;
        try
        {
            result = await Platform.Processes.Run([python, "-I", "-c", Imports], 180);
        }
        catch (Win32Exception err)
        {
            return new Row { ["python"] = Py.F("can't run %s: %s", python, OsError(err, python)) };
        }
        catch (PyTimeoutError)
        {
            return new Row { ["python"] = "importing the training libraries took over 3 minutes" };
        }
        catch (PyError err) when (err.PyName is "FileNotFoundError" or "PermissionError" or "OSError")
        {
            return new Row { ["python"] = Py.F("can't run %s: %s", python, err.PyStr) };
        }
        try
        {
            var lines = Py.SplitLines(Py.Strip(Py.DecodeUtf8Replace(result.Stdout)));
            if (lines.Count == 0) throw new ValueError("");
            return PyJson.ToPlain(PyJson.Loads(lines[^1])) as Row ?? throw new ValueError("");
        }
        catch (ValueError)
        {
            return new Row { ["python"] = Py.F("the import check printed nothing useful (exit %s)", result.Code) };
        }
    }

    public async Task<string?> CheckHelpers(string python)
    {
        try
        {
            var result = await Platform.Processes.Run([python, "-I", "-c", TrainPreflight.ImportCode(CodeRoot)], 180);
            return TrainPreflight.ImportProblem(result.Code, Py.DecodeUtf8Replace(result.Stderr));
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            return "can't check the training helper scripts: " + Py.Head(Errs.Str(err), 120);
        }
    }

    public async Task<(double? Free, string? Err)> FreeVram()
    {
        List<Row> cards;
        try
        {
            cards = WebMod.ParseSmi(await Smi());
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            return (null, "nvidia-smi failed: " + (Py.Head(Errs.Str(err), 120) is { Length: > 0 } s ? s : err is PyError p ? p.PyName : err.GetType().Name));
        }
        if (cards.Count == 0) return (null, "nvidia-smi shows no gpu");
        var card = cards[0];
        if (card.Get("used_mb") == null || card.Get("total_mb") == null) return (null, "nvidia-smi gave numbers I can't read");
        return (Py.Float(card.Get("total_mb")) - Py.Float(card.Get("used_mb")), null);
    }

    public async Task<int> ExampleCount(bool clean = true)
    {
        var persona = ReadFile("persona");
        var path = Config.DbPath;
        List<System.Text.Json.Nodes.JsonObject> Build(Memory m) => clean ? TrainClean.CleanExamples(TrainExport.BuildExamples(m, persona)) : TrainExport.BuildExamples(m, persona);
        if (path.Length == 0 || path == ":memory:" || !File.Exists(path)) return (await TrainWork.Offload(() => Build(Memory))).Count;
        var clock = Platform.Clock;
        var random = Platform.Random;
        return (await TrainWork.Offload(() =>
        {
            using var reader = new Memory(path, clock, random);
            return Build(reader);
        })).Count;
    }

    public async Task<Row> Preflight()
    {
        var s = TrainSettings();
        var python = (string)s["python"]!;
        var problems = new List<object?>();
        var basePath = (string)s["base_path"]!;
        if (Config.Llm.Remote)
            problems.Add(Py.F("her chat runs on %s, training only works with the local Ollama model (LLM_PROVIDER=ollama)", Config.Llm.Name));
        if (Gpu?.Leased == true || Steam.Playing)
            problems.Add("a game is running on her desktop and holds part of the gpu, close it first (/cinderplay steam kill)");
        var info = new Row { ["python"] = python, ["base_path"] = basePath.Length > 0 ? basePath : null, ["disk_path"] = s["disk_path"] };
        var files = Platform.Files;
        if (basePath.Length == 0)
            problems.Add("TRAIN_BASE_PATH isn't set. Download the base model with scripts/get_base_model.sh and put the folder in cinder.env");
        else if (!files.IsDir(basePath))
            problems.Add(Py.F("TRAIN_BASE_PATH %s doesn't exist", basePath));
        else if (!files.IsFile(System.IO.Path.Join(basePath, "config.json")))
            problems.Add(Py.F("TRAIN_BASE_PATH %s has no config.json, it has to be a Hugging Face model folder", basePath));
        var disk = PyPath((string)s["disk_path"]!);
        var minDisk = (double)s["min_disk_gb"]!;
        if (!files.IsDir(disk))
        {
            problems.Add(Py.F("%s doesn't exist, can't check free disk", disk));
            info["disk_free_gb"] = null;
        }
        else
        {
            var free = new DriveInfo(disk).AvailableFreeSpace / Math.Pow(1024, 3);
            info["disk_free_gb"] = Py.Round(free, 1);
            if (free < minDisk) problems.Add(Py.F("only %.1f GB free under %s, need %g", free, disk, minDisk));
        }
        try
        {
            info["examples"] = (long)await ExampleCount();
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            info["examples"] = null;
            problems.Add(Py.F("couldn't build examples: %s", Py.Head(Errs.Str(err), 120) is { Length: > 0 } s2 ? s2 : err is PyError p ? p.PyName : err.GetType().Name));
        }
        if (info["examples"] is long n && n == 0) problems.Add("no training examples left after the opt-in filter and cleaning");
        if (await HelperCheck(python) is { } helperProblem) problems.Add(helperProblem);
        var broken = await ImportCheck(python);
        var imports = new Row();
        foreach (var name in Libs) imports[name] = Py.Truthy(broken.Get(name)) ? broken.Get(name) : "ok";
        info["imports"] = imports;
        foreach (var (name, why) in broken)
            problems.Add(Libs.Contains(name) ? Py.F("can't import %s under %s: %s (set TRAIN_PYTHON to the venv that has the training libraries, or run ./install_train.sh)", name, python, why) : why);
        var (vram, err2) = await FreeVram();
        info["vram_free_mb"] = vram;
        info["vram_needed_mb"] = s["min_vram_mb"];
        if (err2 != null) problems.Add(err2);
        return new Row { ["ok"] = problems.Count == 0, ["problems"] = problems, ["info"] = info, ["ts"] = Clock() };
    }

    static string PyPath(string p)
    {
        if (p.Length == 0) return ".";
        var lead = p.StartsWith("//", StringComparison.Ordinal) && !p.StartsWith("///", StringComparison.Ordinal) ? "//" : p.StartsWith('/') ? "/" : "";
        var parts = p.Split('/').Where(x => x.Length > 0 && x != ".").ToList();
        var body = string.Join("/", parts);
        return lead + body is { Length: > 0 } r ? r : ".";
    }

    public void BlockGpu()
    {
        var held = new List<IHeld>();
        if (Gpu is { } gpu)
        {
            gpu.Held = Busy;
            held.Add(gpu);
        }
        if (Llm() is IHeld llm)
        {
            llm.Held = Busy;
            held.Add(llm);
        }
        Blocked = held;
    }

    public void UnblockGpu()
    {
        foreach (var obj in Blocked ?? []) obj.Held = null;
        Blocked = null;
        WarmKeeper.Current?.Kick("training ended");
    }

    public async Task UnloadAll()
    {
        var gpu = Gpu;
        if (gpu == null) return;
        try
        {
            await gpu.ReleaseAll();
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Board.Log(Py.F("web: release_all before training failed: %s", Errs.Repr(err)));
        }
        foreach (var (name, client) in gpu.Clients ?? new Dictionary<string, IModelService>())
        {
            try
            {
                await Platform.Clock.WaitFor(ct => client.Unload(ct), 30);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Board.Log(Py.F("web: unloading %s before training failed: %s", name, Errs.Repr(err)));
            }
        }
    }

    public async Task<(double? Free, string? Err)> WaitVram(double need)
    {
        var (free, err) = await FreeVram();
        var end = Platform.Clock.Monotonic() + VramWait;
        while (err == null && free < need && Platform.Clock.Monotonic() < end)
        {
            await Platform.Clock.Sleep(1);
            (free, err) = await FreeVram();
        }
        return (free, err);
    }

    public async Task AfterJob(TrainJob job)
    {
        int? code;
        try
        {
            code = await job.Wait();
        }
        finally
        {
            UnblockGpu();
            await MakeDress().Restore();
        }
        var outcome = (string)job.Info()["state"]!;
        if (!JobForced && code == 0 && EvalStamp() <= EvalBefore) outcome = "skipped";
        Platform.Out.Print(Py.F("web: training %s (exit %s), her models can load again", outcome, code));
        Board.Log(Py.F("training %s%s, her nickname and status are back", outcome, JobForced ? "" : " (auto)"));
        try
        {
            var head = outcome.IndexOf(" (", StringComparison.Ordinal) is var at and >= 0 ? outcome[..at] : outcome;
            Memory.Audit("/training/" + Py.Head(head.Replace(" ", "-"), 60), code == 0 && !job.Cancelled, ts: Clock());
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Board.Log(Py.F("web: audit failed: %s", Errs.Repr(err)));
        }
        TrainingInfo.At = null;
        var gpu = Gpu;
        ApplyActiveModel(gpu);
        if (gpu != null && (gpu.Clients?.ContainsKey("llm") ?? false)) _ = ReloadLlm(gpu);
        WarmKeeper.Current?.Kick("training ended");
        if (!job.Cancelled)
        {
            try
            {
                await PostRun(job, code);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Board.Log("training: post-run steps failed: " + Errs.Repr(err));
            }
        }
    }

    public void ApplyActiveModel(IGpu? gpu)
    {
        if (gpu?.Clients != null && gpu.Clients.TryGetValue("llm", out var svc) && svc is OllamaClient chat)
        {
            var active = TrainState().Get("active") is List<object?> list && list.Count > 0 ? Py.Str(list[^1]) : Config.LocalModel;
            chat.UseModel(active);
        }
    }

    public async Task ReloadLlm(IGpu gpu)
    {
        try
        {
            await gpu.Ensure("llm");
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Board.Log(Py.F("web: reloading the llm after training failed: %s", Errs.Repr(err)));
        }
    }

    static readonly PyRegex Dated = Py.Re(@"^\d{4}-\d{2}-\d{2}");

    public List<Row> AdapterList(string? active)
    {
        var output = new List<Row>();
        if (!Directory.Exists(Adapters)) return output;
        var names = Py.Sorted(new DirectoryInfo(Adapters).EnumerateFileSystemInfos().Select(i => i.Name).ToList(), reverse: true);
        foreach (var name in names)
        {
            var path = System.IO.Path.Join(Adapters, name);
            if (!Directory.Exists(path) || Dated.Match(name) == null) continue;
            long size = 0;
            foreach (var f in new DirectoryInfo(path).EnumerateFileSystemInfos())
                if (File.Exists(f.FullName)) size += new FileInfo(f.FullName).Length;
            object? examples = null;
            try
            {
                if (PyJson.ToPlain(PyJson.Loads(File.ReadAllText(System.IO.Path.Join(path, "examples.json"), new System.Text.UTF8Encoding(false, true)))) is Row r)
                    examples = r.Get("count");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValueError or System.Text.DecoderFallbackException)
            {
            }
            var mtime = (Directory.GetLastWriteTimeUtc(path) - DateTime.UnixEpoch).Ticks / 1e7;
            output.Add(new Row { ["name"] = "cinder-" + name, ["folder"] = name, ["ts"] = mtime, ["bytes"] = size, ["examples"] = examples, ["active"] = "cinder-" + name == active });
        }
        return output.Take(50).ToList();
    }

    public Row TrainState()
    {
        try
        {
            return PyJson.ToPlain(PyJson.Loads(File.ReadAllText(System.IO.Path.Join(Adapters, "state.json"), new System.Text.UTF8Encoding(false, true)))) as Row ?? new Row();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValueError or System.Text.DecoderFallbackException)
        {
            return new Row();
        }
    }

    static bool Says(JsonObject data, string key, string word) => data[key] is JsonValue v && v.TryGetValue<string>(out var s) && s == word;

    public async Task<Reply> TrainingTab(Req req)
    {
        var state = TrainState();
        string? activeFile;
        try
        {
            activeFile = Py.Strip(File.ReadAllText(System.IO.Path.Join(Adapters, "active_model.txt"))) is { Length: > 0 } a ? a : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            activeFile = null;
        }
        var s = TrainSettings();
        var job = Job;
        Row run;
        if (job != null)
        {
            run = job.Info();
            run["forced"] = JobForced;
        }
        else run = new Row { ["state"] = "idle" };
        if (Checking) run["state"] = "checking";
        var since = Py.Truthy(state.Get("last_ts")) ? Py.Float(state.Get("last_ts")) : 0;
        var at = AtInfo();
        return Answer(new Row
        {
            ["train_at"] = at["train_at"],
            ["train_at_daily"] = at["train_at_daily"],
            ["next_start_text"] = at["next_start_text"],
            ["run"] = run,
            ["tail"] = job != null ? job.Lines.ToList() : new List<string>(),
            ["checks"] = Checks,
            ["training"] = await TrainingInfo.Get(),
            ["active_model"] = activeFile ?? Config.LocalModel,
            ["trained"] = activeFile != null,
            ["configured_model"] = Config.LocalModel,
            ["adapters"] = AdapterList(activeFile),
            ["eval"] = state.Get("last_eval"),
            ["smoke"] = state.Get("smoke"),
            ["smoke_running"] = Smoking,
            ["logs"] = RunLogs(),
            ["nightly"] = NightlyOn(),
            ["nightly_at"] = NightlyTime,
            ["nightly_retry_until"] = "06:00",
            ["nightly_summary"] = state.Get("nightly_summary"),
            ["can_rollback"] = Py.Truthy(state.Get("active")),
            ["toolcheck"] = ToolLast(),
            ["health"] = WatchInfo(),
            ["gpu_held"] = Blocked is { Count: > 0 },
            ["feedback"] = Feedback.Stats(Memory, since: since, now: Clock()),
            ["rated"] = Feedback.Recent(Memory, 20),
            ["settings"] = new Row
            {
                ["base_path"] = (string)s["base_path"]! is { Length: > 0 } b ? b : null,
                ["python"] = s["python"],
                ["disk_path"] = s["disk_path"],
                ["min_vram_mb"] = s["min_vram_mb"],
                ["min_disk_gb"] = s["min_disk_gb"],
            },
        });
    }

    public Task<Reply> TrainingUnrate(Req req)
    {
        var data = Body(req);
        long fid;
        try
        {
            fid = Py.Int(PyJson.ToPlain(data["id"]));
        }
        catch (Exception e) when (e is TypeError or ValueError)
        {
            throw new Fail(400, "id must be a number");
        }
        if (Feedback.Remove(Memory, fid) == 0) throw new Fail(404, "no such rating");
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public bool BusyTraining() => Checking || Smoking || (Job != null && Job.Running);

    public async Task<Reply> TrainingCheck(Req req)
    {
        if (BusyTraining()) throw new Fail(409, "training is running, the check would only get in the way");
        RateLimits.Hit("train-check", 5.0);
        Checking = true;
        try
        {
            Checks = await Preflight();
        }
        finally
        {
            Checking = false;
        }
        return Answer(Checks);
    }

    public async Task<Reply> TrainingStart(Req req)
    {
        var data = Body(req);
        if (!Says(data, "confirm", "RETRAIN")) throw new Fail(400, "type RETRAIN to confirm");
        var (job, checks) = await StartRun(true);
        return Answer(new Row { ["ok"] = true, ["pid"] = job.Proc!.Pid, ["checks"] = checks });
    }

    public async Task<(TrainJob Job, Row Checks)> StartRun(bool forced, bool nightly = false)
    {
        if (BusyTraining()) throw new Fail(409, "a training run is already going");
        Checking = true;
        Row checks;
        TrainJob job;
        try
        {
            checks = await Preflight();
            Checks = checks;
            var problems = (List<object?>)checks["problems"]!;
            if (problems.Count > 0) throw new Fail(409, "not starting: " + string.Join("; ", problems.Select(Py.Str)));
            var dress = MakeDress();
            await dress.Put();
            BlockGpu();
            try
            {
                await UnloadAll();
                var need = (double)TrainSettings()["min_vram_mb"]!;
                var (free, err) = await WaitVram(need);
                ((Row)checks["info"]!)["vram_free_mb"] = free;
                if (err != null || free < need)
                {
                    var why = err ?? Py.F("only %d MB VRAM free after unloading her models, need %d. Something else is on the card", free, need);
                    problems.Add(why);
                    checks["ok"] = false;
                    throw new Fail(409, "not starting: " + why);
                }
                if (!forced && (VoiceBusy() || LastTalk() is { } talk && talk < TrainPlan.Idle)) throw new Fail(409, "not starting: someone showed up");
                job = new TrainJob(TrainArgv("run", forced || nightly), CodeRoot, Platform, System.IO.Path.Join(Adapters, "last-run.log"), Board.Redact.Invoke, clock: Clock,
                    env: forced ? null : new Dictionary<string, string>(Platform.Env.Values) { ["TRAIN_MIN_MESSAGES"] = nightly ? "1" : MinMessages().ToString(System.Globalization.CultureInfo.InvariantCulture) })
                {
                    Mirror = System.IO.Path.Join(RunsFolder, TrainGate.Stamp(Clock()) + (nightly ? "-nightly" : "") + ".log"),
                };
                EvalBefore = EvalStamp();
                RunPrev = ActiveModelName();
                JobNightly = nightly;
                await job.Start();
                PruneRunLogs();
            }
            catch
            {
                UnblockGpu();
                await dress.Restore();
                throw;
            }
            Job = job;
            JobForced = forced;
            JobWatch = Aio.Spawn(() => AfterJob(job));
        }
        finally
        {
            Checking = false;
        }
        Platform.Out.Print(Py.F(forced ? "web: forced retrain started (pid %s), her models are unloaded until it ends" : "web: auto retrain started (pid %s), her models are unloaded until it ends", job.Proc!.Pid));
        return (job, checks);
    }

    public double EvalBefore { get; set; }

    public double EvalStamp() => TrainState().Get("last_eval") is Row e && Py.Truthy(e.Get("ts")) ? Py.Float(e.Get("ts")) : 0;

    public async Task<Reply> TrainingCancel(Req req)
    {
        Body(req);
        var job = Job;
        if (job == null || !job.Running) throw new Fail(409, "nothing is training");
        var code = await job.Stop(StopGrace);
        if (JobWatch != null) await JobWatch;
        Platform.Out.Print(Py.F("web: training cancelled (exit %s)", code));
        return Answer(new Row { ["ok"] = true, ["code"] = code });
    }

    public async Task<Reply> TrainingRollback(Req req)
    {
        var data = Body(req);
        if (!Says(data, "confirm", "rollback")) throw new Fail(400, "type rollback to confirm");
        if (BusyTraining()) throw new Fail(409, "can't roll back while training");
        if (!Py.Truthy(TrainState().Get("active"))) throw new Fail(409, "nothing to roll back, she's on the base model");
        RateLimits.Hit("rollback", 10.0);
        return Answer(new Row { ["ok"] = true, ["now"] = await RollbackNow() });
    }

    public async Task<string> RollbackNow()
    {
        var job = new TrainJob(TrainArgv("rollback", false), CodeRoot, Platform, redact: Board.Redact.Invoke, clock: Clock);
        await job.Start();
        int? code;
        try
        {
            code = await Platform.Clock.WaitFor(_ => job.Wait(), 120);
        }
        catch (PyTimeoutError)
        {
            code = await job.Stop(5);
        }
        TrainingInfo.At = null;
        var lines = job.Lines.ToList();
        if (code != 0)
        {
            var tail = string.Join(" ", lines.Skip(Math.Max(0, lines.Count - 3)));
            throw new Fail(500, "rollback failed: " + Py.Head(tail.Length > 0 ? tail : Py.F("exit %s", code), 300));
        }
        var back = lines.Count > 0 ? lines[^1] : "?";
        Platform.Out.Print(Py.F("web: rolled back, now on %s", back));
        ApplyActiveModel(Gpu);
        if (Gpu != null && (Gpu.Clients?.ContainsKey("llm") ?? false)) _ = ReloadLlm(Gpu);
        await Hygiene("rollback");
        WarmKeeper.Current?.Kick("rollback done");
        return back;
    }
}
