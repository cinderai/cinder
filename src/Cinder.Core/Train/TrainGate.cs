using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class KeyboardInterrupt() : PyError("KeyboardInterrupt", "") { }

public sealed class CalledProcessError(int code, IReadOnlyList<string> argv) : PyError("CalledProcessError", Py.F("Command %s returned non-zero exit status %d.", Py.Repr(argv.Cast<object?>().ToList()), code))
{
    public int Code { get; } = code;
}

public sealed class TrainState
{
    public TrainState(string folder)
    {
        Path = System.IO.Path.Combine(folder, "state.json");
        Data = new JsonObject { ["last_ts"] = 0, ["active"] = new JsonArray(), ["base"] = "" };
        if (File.Exists(Path))
            foreach (var (k, v) in (JsonObject)PyJson.Loads(File.ReadAllText(Path))!) Data[k] = v?.DeepClone();
    }

    public string Path { get; }
    public JsonObject Data { get; }

    public List<string> ActiveList => ((JsonArray)Data["active"]!).Select(x => (string)x!).ToList();

    public void Save()
    {
        var dir = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path, PyJson.Dumps(Data, JsonStyle.Default with { Indent = 2 }));
        var marker = System.IO.Path.Combine(dir, "active_model.txt");
        var active = ActiveList;
        if (active.Count > 0) File.WriteAllText(marker, active[^1]);
        else if (File.Exists(marker)) File.Delete(marker);
    }

    public string Active(string baseModel)
    {
        var active = ActiveList;
        return active.Count > 0 ? active[^1] : baseModel;
    }

    public void Promote(string name)
    {
        ((JsonArray)Data["active"]!).Add(name);
        Save();
    }

    public string? Rollback()
    {
        var arr = (JsonArray)Data["active"]!;
        if (arr.Count == 0) return null;
        arr.RemoveAt(arr.Count - 1);
        Data.Remove("watch");
        Save();
        return arr.Count > 0 ? (string)arr[^1]! : null;
    }
}

public static partial class TrainGate
{
    public static readonly IReadOnlyList<string> Prompts =
    [
        "user1: hey what are you up to",
        "user1: can you help me pick a movie tonight",
        "user1: roast my taste in music",
        "user1: tell me something funny",
        "user1: should i text her back",
        "user1: what's a good name for a cat",
        "user1: explain how a fridge works in two lines",
        "user1: i'm bored",
    ];
    public static readonly IReadOnlyList<string> Refusals = ["i can't", "i cannot", "i'm sorry", "i am sorry", "as an ai", "i'm unable", "i won't"];
    public const double MaxRefusal = 0.25;
    public const double MaxRepeat = 0.35;
    public const double MaxWorse = 0.1;
    public const int Promoted = 0, Skipped = 0, Nothing = 2, Rejected = 3, Locked = 4, PreflightFailed = 5, Cancelled = 130;

    public static double FloatSum(IEnumerable<double> items)
    {
        double total = 0.0, c = 0.0;
        foreach (var x in items)
        {
            var t = total + x;
            if (Math.Abs(total) >= Math.Abs(x)) c += (total - t) + x;
            else c += (x - t) + total;
            total = t;
        }
        if (c != 0 && double.IsFinite(c)) total += c;
        return total;
    }

    public static double RefusalRate(IReadOnlyList<string> replies)
    {
        var hits = replies.Count(r => Refusals.Any(p => Py.Lower(r).Contains(p, StringComparison.Ordinal)));
        return replies.Count > 0 ? (double)hits / replies.Count : 0.0;
    }

    public static double RepeatRate(IReadOnlyList<string> replies)
    {
        var rates = new List<double>();
        foreach (var r in replies)
        {
            var words = Py.Split(Py.Lower(r));
            var grams = new List<string>();
            for (var i = 0; i < words.Count - 2; i++) grams.Add(string.Join("\u0000", words.Skip(i).Take(3)));
            rates.Add(grams.Count > 0 ? 1 - (double)grams.Distinct(StringComparer.Ordinal).Count() / grams.Count : 0.0);
        }
        return rates.Count > 0 ? FloatSum(rates) / rates.Count : 0.0;
    }

    public static JsonObject Score(IReadOnlyList<string> replies) => new()
    {
        ["refusal"] = RefusalRate(replies),
        ["repeat"] = RepeatRate(replies),
        ["empty"] = replies.Count(r => Py.Strip(r).Length == 0),
    };

    static double D(JsonObject o, string k) => Py.Float(PyJson.ToPlain(o[k]));

    public const double EmptySlack = 2;

    public static bool Passes(JsonObject baseScore, JsonObject newScore)
    {
        if (D(newScore, "empty") > D(baseScore, "empty") + EmptySlack) return false;
        if (D(newScore, "refusal") > MaxRefusal || D(newScore, "repeat") > MaxRepeat) return false;
        return D(newScore, "refusal") <= D(baseScore, "refusal") + MaxWorse && D(newScore, "repeat") <= D(baseScore, "repeat") + MaxWorse;
    }

    public static async Task<(bool Ok, JsonObject Base, JsonObject New)> Evaluate(Func<string, string, Task<string>> generate, string baseModel, string newModel, IReadOnlyList<string>? prompts = null)
    {
        prompts ??= Prompts;
        var b = new List<string>();
        foreach (var p in prompts) b.Add(await generate(baseModel, p));
        var n = new List<string>();
        foreach (var p in prompts) n.Add(await generate(newModel, p));
        var baseScore = Score(b);
        var newScore = Score(n);
        return (Passes(baseScore, newScore), baseScore, newScore);
    }

    public static Func<string, string, Task<string>> OllamaGenerate(string url) => async (model, prompt) =>
    {
        var body = PyJson.Dumps(new JsonObject { ["model"] = model, ["prompt"] = prompt, ["stream"] = false, ["options"] = new JsonObject { ["temperature"] = 0.7, ["num_predict"] = 120 } }, JsonStyle.Default);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        using var content = new ByteArrayContent(Py.Utf8(body));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var resp = await http.PostAsync(url + "/api/generate", content);
        resp.EnsureSuccessStatusCode();
        var data = PyJson.Loads(await resp.Content.ReadAsStringAsync()) as JsonObject;
        return data?["response"] is { } r ? (string)r! : "";
    };

    public static async Task<bool> GpuIdle(Func<IReadOnlyList<string>, Task<ProcessResult>> run, int maxUtil = 10, int maxMemMb = 6000)
    {
        try
        {
            var output = await run(["nvidia-smi", "--query-gpu=utilization.gpu,memory.used", "--format=csv,noheader,nounits"]);
            if (output.Code != 0) return false;
            foreach (var line in Py.SplitLines(Py.Strip(Py.DecodeUtf8Replace(output.Stdout))))
            {
                var parts = Py.Split(line, ",");
                if (parts.Count != 2) throw new ValueError(Py.F("too many values to unpack (expected 2, got %d)", parts.Count));
                var util = Py.ParseInt(parts[0]);
                var mem = Py.ParseInt(parts[1]);
                if (util > maxUtil || mem > maxMemMb) return false;
            }
            return true;
        }
        catch (Exception e) when (e is IOException or ValueError or PyTimeoutError or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return false;
        }
    }

    public static Func<IReadOnlyList<string>, Task<ProcessResult>> Runner(Platform platform) => argv => platform.Processes.Run(argv, 20);

    public static (bool Ok, int Count) EnoughNew(Memory memory, double since, int threshold)
    {
        var opted = memory.OptedInIds();
        var count = memory.AllMessages().Count(r => !Py.Truthy(r.Get("is_bot")) && opted.Contains(r.Long("author_id")) && Py.Float(r.Get("ts")) > since);
        return (count >= threshold, count);
    }

    public static string WriteModelfile(string folder, string baseModel)
    {
        var path = Path.Combine(folder, "Modelfile");
        File.WriteAllText(path, Py.F("FROM %s\nADAPTER %s\n", baseModel, Path.GetFullPath(folder).TrimEnd('/')));
        return path;
    }

    public sealed class ToolGate(Func<string, Task<ToolScore>> score)
    {
        public Func<string, Task<ToolScore>> Score { get; } = score;
        public ToolScore? Base { get; set; }
        public ToolScore? New { get; set; }
        public bool Ok { get; set; } = true;
        public string Why { get; set; } = "";

        public JsonObject ToJson() => new()
        {
            ["passed"] = Ok,
            ["why"] = Why,
            ["base"] = Base?.ToJson(),
            ["new"] = New?.ToJson(),
            ["tool_score"] = new JsonObject { ["base"] = Base == null ? null : Math.Round(Base.Score, 4), ["new"] = New == null ? null : Math.Round(New.Score, 4) },
        };
    }

    public sealed record MergeStep(Func<string, string, Task> Merge, Func<string, Task<string>> ModelfileOf, string Quant, string KeepRoot = "", string FromFile = "", Func<string, Task>? PickScale = null);

    static readonly string[] KeptFiles = ["adapter_model.safetensors", "adapter_config.json", "examples.json", "train_examples.json", "README.md"];

    public static string? KeepAdapter(string folder, string keepRoot, string stamp)
    {
        if (keepRoot.Length == 0 || !Directory.Exists(folder)) return null;
        var dest = Path.Combine(keepRoot, stamp);
        Directory.CreateDirectory(dest);
        foreach (var name in KeptFiles)
        {
            var from = Path.Combine(folder, name);
            if (File.Exists(from)) File.Copy(from, Path.Combine(dest, name), true);
        }
        return dest;
    }

    static void KeepFile(string from, string toDir)
    {
        try
        {
            if (File.Exists(from) && Directory.Exists(toDir)) File.Copy(from, Path.Combine(toDir, Path.GetFileName(from)), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void KeepMerged(string merged, string keepRoot)
    {
        if (keepRoot.Length == 0 || !Directory.Exists(merged)) return;
        var dest = Path.Combine(keepRoot, "last-failed-merge");
        try
        {
            RmTree(dest);
            Directory.CreateDirectory(keepRoot);
            Directory.Move(merged, dest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static string MergedModelfile(string live, string mergedDir)
    {
        var lines = new List<string> { Py.F("FROM %s", mergedDir) };
        foreach (var line in live.Split('\n'))
        {
            var t = line.TrimEnd('\r');
            if (t.StartsWith('#') || t.StartsWith("FROM ", StringComparison.Ordinal) || t.StartsWith("ADAPTER ", StringComparison.Ordinal)) continue;
            lines.Add(t);
        }
        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    public static Func<string, Task<string>> OllamaModelfile(string url) => async model =>
    {
        var body = PyJson.Dumps(new JsonObject { ["model"] = model }, JsonStyle.Default);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var content = new ByteArrayContent(Py.Utf8(body));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var resp = await http.PostAsync(url + "/api/show", content);
        resp.EnsureSuccessStatusCode();
        var data = PyJson.Loads(await resp.Content.ReadAsStringAsync()) as JsonObject;
        return data?["modelfile"] is { } m ? (string)m! : "";
    };

    public sealed class ScaleBox
    {
        public double Value { get; set; } = 1.0;
    }

    public static Func<string, Task> PythonScales(Platform platform, string python, string codeRoot, string basePath, ScaleBox box, string persona, CancellationToken ct = default) => async adapter =>
    {
        var suitePath = Path.Combine(adapter, "suite.json");
        File.WriteAllText(suitePath, PyJson.Dumps(ToolCheck.Dump(ToolCheck.LoadSuite(), persona), Pretty));
        var env = new Dictionary<string, string>();
        foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables()) env[(string)kv.Key] = (string?)kv.Value ?? "";
        env["TRAIN_BASE_PATH"] = basePath;
        var proc = platform.Processes.Spawn([python, "-I", "-u", Path.Combine(codeRoot, "train_scales.py"), adapter, suitePath], env, newSession: true);
        using var stop = ct.Register(() => proc.Signal(15));
        await foreach (var line in proc.Lines())
        {
            platform.Out.Print(line);
            if (line.StartsWith("CHOSEN_SCALE=", StringComparison.Ordinal) && double.TryParse(line["CHOSEN_SCALE=".Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v is > 0 and <= 1.0) box.Value = v;
        }
        var code = await proc.Wait();
        if (ct.IsCancellationRequested) throw new KeyboardInterrupt();
        if (code != 0)
        {
            throw new RuntimeError(Py.F("train_scales exited with %d, not merging at full strength", code));
        }
        else platform.Out.Print(Py.F("merging the adapter at scale %.2f", box.Value));
    };

    public static Func<string, string, Task> PythonMerge(Platform platform, string python, string codeRoot, string basePath, string llamaDir = "", string quant = "", CancellationToken ct = default, ScaleBox? box = null) => async (adapter, outDir) =>
    {
        var argv = new List<string> { python, "-I", "-u", Path.Combine(codeRoot, "train_merge.py"), basePath, adapter, outDir };
        if (box != null && Math.Abs(box.Value - 1.0) > 1e-9) argv.AddRange(["--scale", box.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        if (llamaDir.Length > 0) argv.AddRange(["--gguf", llamaDir, quant]);
        var proc = platform.Processes.Spawn(argv, newSession: true);
        using var stop = ct.Register(() => proc.Signal(15));
        await foreach (var line in proc.Lines()) platform.Out.Print(line);
        var code = await proc.Wait();
        if (ct.IsCancellationRequested) throw new KeyboardInterrupt();
        if (code != 0) throw new RuntimeError(Py.F("train_merge exited with %d", code));
    };

    public static Func<string[], Task> Ollama(Platform platform) => async args =>
    {
        var argv = new List<string> { "ollama" };
        argv.AddRange(args);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var res = await platform.Processes.Run(argv, 3600);
        platform.Out.Print(Py.F("stage ollama %s took %d s", args.Length > 0 ? args[0] : "", (int)clock.Elapsed.TotalSeconds));
        foreach (var line in Py.SplitLines(Py.DecodeUtf8Replace(res.Stdout))) platform.Out.Print(line);
        if (res.Code != 0)
        {
            foreach (var line in Py.SplitLines(Py.DecodeUtf8Replace(res.Stderr))) platform.Out.Print("ollama: " + line);
            throw new CalledProcessError(res.Code, argv);
        }
    };

    public static async Task<(bool Ok, JsonObject Base, JsonObject New)> PromoteAdapter(string folder, string name, string baseModel, Func<string, string, Task<string>> generate, TrainState state, Func<string[], Task> runOllama, MergeStep? merge = null, ToolGate? tool = null)
    {
        if (merge == null) await runOllama(["create", name, "-f", WriteModelfile(folder, baseModel)]);
        else
        {
            var merged = Path.Combine(folder, "merged");
            var failed = true;
            try
            {
                if (merge.PickScale != null)
                {
                    await merge.PickScale(folder);
                    if (merge.KeepRoot.Length > 0) KeepFile(Path.Combine(folder, "scales.json"), Path.Combine(merge.KeepRoot, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))));
                }
                await merge.Merge(folder, merged);
                var path = Path.Combine(folder, "Modelfile");
                File.WriteAllText(path, MergedModelfile(await merge.ModelfileOf(baseModel), merge.FromFile.Length > 0 ? Path.Combine(merged, merge.FromFile) : merged));
                var args = new List<string> { "create", name, "-f", path };
                if (merge.Quant.Length > 0 && merge.FromFile.Length == 0) args.AddRange(["-q", merge.Quant]);
                await runOllama([.. args]);
                failed = false;
            }
            finally
            {
                if (failed) KeepMerged(merged, merge.KeepRoot);
                RmTree(merged);
            }
        }
        var (ok, b, n) = await Evaluate(generate, state.Active(baseModel), name);
        if (ok && tool != null)
        {
            tool.Base = await tool.Score(state.Active(baseModel));
            tool.New = await tool.Score(name);
            (tool.Ok, tool.Why) = ToolCheck.Compare(tool.Base, tool.New);
            ok = tool.Ok;
        }
        if (ok)
        {
            var previous = state.Active(baseModel);
            state.Promote(name);
            state.Data["watch"] = ToolHealth.Watch(name, previous, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            state.Save();
        }
        else
        {
            await runOllama(["rm", name]);
            RmTree(folder);
        }
        return (ok, b, n);
    }

    static void RmTree(string folder)
    {
        try
        {
            Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static async Task<string> DoRollback(TrainState state, string baseModel, Func<string[], Task> runOllama)
    {
        var active = state.ActiveList;
        var gone = active.Count > 0 ? active[^1] : null;
        var back = state.Rollback();
        if (gone != null) await runOllama(["rm", gone]);
        return back ?? baseModel;
    }

    public static FileStream? HoldLock(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new FileStream(Path.Combine(folder, "train.lock"), FileMode.Create, FileAccess.Write, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    public static string Stamp(double t)
    {
        var at = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(t)), TimeZoneInfo.Local);
        return at.ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<int> Run(Memory memory, TrainState state, string root, string baseModel, string persona,
        Func<List<JsonObject>, string, string, Task> train, Func<string, string, Task<string>> generate, bool force = false, int threshold = 10000, string basePath = "",
        Func<Task<bool>>? idle = null, Func<string[], Task>? runOllama = null, Func<double>? clock = null, Action<string>? say = null, MergeStep? merge = null, string keepRoot = "", ToolGate? tool = null, bool realTools = false, bool dry = false, Func<List<JsonObject>, Task<List<string>>>? dryCheck = null)
    {
        idle ??= () => Task.FromResult(false);
        runOllama ??= _ => Task.CompletedTask;
        clock ??= SystemClock.Instance.Time;
        say ??= _ => { };
        var (ok, count) = EnoughNew(memory, Py.Float(PyJson.ToPlain(state.Data["last_ts"])), threshold);
        say(Py.F("%d new opted-in messages since the last run, threshold %d", count, threshold));
        if (force) say("forced: skipping the message threshold and the gpu idle check");
        else if (!ok)
        {
            say("not enough new messages, skipping");
            return Skipped;
        }
        else if (!await idle())
        {
            say("gpu busy, skipping");
            return Skipped;
        }
        say("building the training examples in the background");
        var examples = await TrainWork.Ticking(TrainWork.Examples(memory, persona), say, "building examples");
        say(Py.F("%d examples left after the opt-in filter and cleaning", examples.Count));
        if (realTools && examples.Count > 0)
        {
            var real = await TrainWork.Ticking(TrainWork.RealTools(memory, persona), say, "building real tool examples");
            say(Py.F("%d of them also as real reply_to tool calls", real.Count));
            examples = TrainTools.Tagged(examples, real);
        }
        if (examples.Count == 0)
        {
            say("nothing to train on");
            return Nothing;
        }
        if (dryCheck != null && !dry)
        {
            say("preflight: dry run of the recipe before any gpu time");
            var problems = await dryCheck(examples);
            if (problems.Count > 0)
            {
                foreach (var p in problems) say("preflight failed: " + p);
                return PreflightFailed;
            }
            say("preflight: the dry run is fine");
        }
        var stamp = Stamp(clock());
        var folder = Path.Combine(root, stamp);
        var name = "cinder-" + stamp;
        while (Directory.Exists(folder) || File.Exists(folder) || state.ActiveList.Contains(name))
        {
            stamp += "b";
            folder = Path.Combine(root, stamp);
            name = "cinder-" + stamp;
        }
        var started = clock();
        if (dry)
        {
            say(Py.F("dry run on %d examples, nothing is trained, kept or promoted", examples.Count));
            try
            {
                await train(examples, folder, basePath);
            }
            finally
            {
                RmTree(folder);
            }
            return Nothing;
        }
        JsonObject baseScore, newScore;
        string? kept = null;
        try
        {
            say(Py.F("training %s on %d examples", name, examples.Count));
            var reuseFile = Path.Combine(root, "REUSE");
            var reuse = File.Exists(reuseFile) ? File.ReadAllText(reuseFile).Trim() : "";
            if (reuse.Length > 0 && Directory.Exists(reuse))
            {
                File.Delete(reuseFile);
                say(Py.F("reusing the adapter in %s instead of training again", reuse));
                CopyTree(reuse, folder);
            }
            else await train(examples, folder, basePath);
            kept = KeepAdapter(folder, keepRoot, stamp);
            if (kept != null) say(Py.F("adapter kept in %s", kept));
            say(Py.F("training done, checking the new model against %s", state.Active(baseModel)));
            (ok, baseScore, newScore) = await PromoteAdapter(folder, name, baseModel, generate, state, runOllama, merge, tool);
        }
        catch
        {
            if (!state.ActiveList.Contains(name))
            {
                RmTree(folder);
                try
                {
                    await runOllama(["rm", name]);
                }
                catch (Exception)
                {
                }
            }
            throw;
        }
        if (ok) state.Data["last_ts"] = started;
        state.Data["last_eval"] = new JsonObject
        {
            ["ts"] = clock(),
            ["model"] = name,
            ["passed"] = ok,
            ["forced"] = force,
            ["examples"] = examples.Count,
            ["base"] = baseScore,
            ["new"] = newScore,
            ["tool"] = tool?.ToJson(),
        };
        state.Save();
        say(Py.F("%s: %s", ok ? "promoted" : "rejected by the eval gate", name));
        say(Py.F("base %s", Py.JsonDumps(baseScore)));
        say(Py.F("new  %s", Py.JsonDumps(newScore)));
        if (tool?.Base != null && tool.New != null) say(Py.F("tool calls: base %.1f%%, new %.1f%% (%d invalid vs %d), leaks %.1f%% vs %.1f%%%s", tool.Base.Score * 100, tool.New.Score * 100, tool.Base.Invalid, tool.New.Invalid, tool.Base.LeakRate * 100, tool.New.LeakRate * 100, tool.Ok ? "" : ", rejected: " + tool.Why));
        if (tool?.Base != null && tool.New != null) foreach (var line in ToolCheck.Table(tool.Base, tool.New)) say(line);
        if (kept != null) KeepFile(Path.Combine(root, "last-run.log"), kept);
        return ok ? Promoted : Rejected;
    }

    public static JsonObject Payload(IEnumerable<JsonObject> examples, string persona = "") => new()
    {
        ["examples"] = new JsonArray(examples.Select(e => (JsonNode?)e.DeepClone()).ToArray()),
        ["tools"] = Tools.Schemas(),
        ["rules"] = Agent.Rules,
        ["persona"] = persona,
        ["offer"] = Tools.OfferRules(),
    };

    public static Func<List<JsonObject>, string, string, Task> PythonTrain(Platform platform, string python, string codeRoot, CancellationToken ct = default, bool withTools = false, string persona = "") => async (examples, folder, basePath) =>
    {
        var data = Path.Combine(Path.GetTempPath(), "cinder-train-" + platform.Secrets.TokenHex(8) + ".json");
        JsonNode payload = withTools ? Payload(examples, persona) : new JsonArray(examples.Select(e => (JsonNode?)e.DeepClone()).ToArray());
        File.WriteAllText(data, PyJson.Dumps(payload, JsonStyle.Default with { EnsureAscii = false }));
        try
        {
            var boot = withTools
                ? Py.F("import sys,json;from pathlib import Path;sys.path.insert(0,%r);import train_lora;d=json.load(open(sys.argv[1]));train_lora.train(d,Path(sys.argv[2]),sys.argv[3])", codeRoot)
                : Py.F("import sys,json;from pathlib import Path;sys.path.insert(0,%r);import train_lora;train_lora.train(json.load(open(sys.argv[1])),Path(sys.argv[2]),sys.argv[3])", codeRoot);
            var plain = Environment.GetEnvironmentVariable("TRAIN_FAST") == "0" || Environment.GetEnvironmentVariable("TRAIN_DRY") == "1";
            for (var attempt = 0; ; attempt++)
            {
                var script = attempt == 0 ? boot : "import os;os.environ['TRAIN_FAST']='0';" + boot;
                var proc = platform.Processes.Spawn([python, "-I", "-u", "-c", script, data, folder, basePath], newSession: true);
                using var stop = ct.Register(() => proc.Signal(15));
                await foreach (var line in proc.Lines()) platform.Out.Print(line);
                var code = await proc.Wait();
                if (ct.IsCancellationRequested) throw new KeyboardInterrupt();
                if (code == 0) break;
                if (attempt > 0 || plain) throw new RuntimeError(Py.F("train_lora exited with %d", code));
                platform.Out.Print(Py.F("train: the fast path failed (%d), trying again with the old settings", code));
            }
        }
        finally
        {
            File.Delete(data);
        }
    };

    static List<string> Extra(IReadOnlyList<string> argv, string cmd)
    {
        var rest = argv.Where(a => a != "--force").ToList();
        rest.Remove(cmd);
        return rest;
    }

    public static async Task<int> Main(IReadOnlyList<string> argv, Platform platform)
    {
        if (argv.Count > 0 && argv[0] is "toolcheck" or "toolsuite" or "toolschemas") return await ToolCommands(argv, platform);
        const string usage = "usage: -c [-h] [--force] {run,rollback,status}";
        if (argv.Any(a => a is "-h" or "--help"))
        {
            platform.Out.Print(usage + "\n\npositional arguments:\n  {run,rollback,status}\n\noptions:\n  -h, --help            show this help message and exit\n  --force");
            return 0;
        }
        var words = argv.Where(a => !a.StartsWith("-", StringComparison.Ordinal) || a == "-").ToList();
        var cmd = words.FirstOrDefault();
        var force = argv.Contains("--force");
        var why = cmd == null ? "the following arguments are required: cmd"
            : cmd is not ("run" or "rollback" or "status") ? Py.F("argument cmd: invalid choice: %r (choose from run, rollback, status)", cmd)
            : Extra(argv, cmd) is { Count: > 0 } extra ? "unrecognized arguments: " + string.Join(" ", extra)
            : null;
        if (why != null)
        {
            Console.Error.WriteLine(usage);
            Console.Error.WriteLine("-c: error: " + why);
            return 2;
        }
        var config = Config.Load();
        var adapters = Path.Combine(Config.Root, "data", "adapters");
        var state = new TrainState(adapters);
        if (cmd == "status")
        {
            platform.Out.Print(Py.F("%s %s", state.Active(config.LocalModel), Py.Repr(state.ActiveList.Cast<object?>().ToList())));
            var since = state.Data["last_ts"] is { } ts ? Py.Float(PyJson.ToPlain(ts)) : 0;
            platform.Out.Print(Feedback.StatusLine(config.DbPath, since));
            return 0;
        }
        using var lockFile = HoldLock(adapters);
        if (lockFile == null)
        {
            Console.Error.WriteLine("another training run or rollback is going on");
            return Locked;
        }
        if (cmd == "rollback")
        {
            platform.Out.Print(await DoRollback(state, config.LocalModel, Ollama(platform)));
            return 0;
        }
        if (config.Llm.Remote)
        {
            platform.Out.Print(Py.F("her chat runs on %s, training only works with the local Ollama model (LLM_PROVIDER=ollama)", config.Llm.Name));
            return 1;
        }
        var env = platform.Env;
        var python = env.Get("TRAIN_PYTHON") is { } p && Py.Strip(p).Length > 0 ? Py.Strip(p) : "python3";
        var threshold = (int)Py.ParseInt(env.Get("TRAIN_MIN_MESSAGES", "10000"));
        var keep = env.Get("TRAIN_KEEP_DIR", "/srv/cinder/train/adapters-kept");
        var llama = env.Get("TRAIN_LLAMA_DIR", "/srv/cinder/train/llama.cpp");
        var quant = env.Get("TRAIN_QUANT", "Q4_K_M");
        var scaleBox = new ScaleBox();
        using var memory = new Memory(config.DbPath, platform.Clock, platform.Random);
        using var cancel = new CancellationTokenSource();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            cancel.Cancel();
        });
        try
        {
            var dry = env.Get("TRAIN_DRY", "") == "1";
            return await Run(memory, state, adapters, config.LocalModel, File.ReadAllText(config.PersonaPath), PythonTrain(platform, python, Config.Root, cancel.Token, withTools: true, persona: Agent.ReadPersona(config.PersonaPath)),
                OllamaGenerate(config.OllamaUrl), force: force, threshold: threshold, basePath: env.Get("TRAIN_BASE_PATH", ""),
                idle: () => GpuIdle(Runner(platform)), runOllama: Ollama(platform), clock: platform.Clock.Time, say: s => platform.Out.Print(s),
                merge: env.Get("TRAIN_PROMOTE", "merge") == "adapter" ? null : new MergeStep(PythonMerge(platform, python, Config.Root, env.Get("TRAIN_BASE_PATH", ""), llama, quant, cancel.Token, scaleBox), OllamaModelfile(config.OllamaUrl), llama.Length > 0 ? "" : quant, keep, llama.Length > 0 ? "cinder.gguf" : "",
                    env.Get("TRAIN_SCALES", "1") == "0" ? null : PythonScales(platform, python, Config.Root, env.Get("TRAIN_BASE_PATH", ""), scaleBox, Agent.ReadPersona(config.PersonaPath), cancel.Token)),
                keepRoot: keep,
                realTools: true,
                dry: dry,
                dryCheck: env.Get("TRAIN_PREFLIGHT", "1") == "0" ? null : TrainPreflight.DryCheck(platform, python, Config.Root, Agent.ReadPersona(config.PersonaPath), env.Get("TRAIN_BASE_PATH", ""), s => platform.Out.Print(s), cancel.Token),
                tool: env.Get("TRAIN_TOOLGATE", "1") == "0" ? null : new ToolGate(model => ToolCheck.Run(model, ToolCheck.OllamaChat(config.OllamaUrl), Agent.ReadPersona(config.PersonaPath), say: s => platform.Out.Print(s))));
        }
        catch (KeyboardInterrupt)
        {
            platform.Out.Print("cancelled, the half-made adapter was removed");
            return Cancelled;
        }
    }
}
