using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record DryStats(int? Examples, int? ToolsCovered, int? ToolsTotal, double? Minutes, double TooLongShare, bool Error, List<string> Errors);

public static class TrainWork
{
    public static Func<Func<List<JsonObject>>, Task<List<JsonObject>>> Offload { get; set; } = work => Task.Run(work);

    public static Task<List<JsonObject>> Examples(Memory memory, string persona) => Offload(() => TrainClean.CleanExamples(TrainExport.BuildExamples(memory, persona)));

    public static Task<List<JsonObject>> RealTools(Memory memory, string persona) => Offload(() => TrainTools.Real(memory, persona));

    public static async Task<T> Ticking<T>(Task<T> work, Action<string> say, string what, double every = 15)
    {
        var started = DateTime.UtcNow;
        while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(every))) != work)
            say(Py.F("still %s, %d s so far", what, (long)(DateTime.UtcNow - started).TotalSeconds));
        return await work;
    }
}

public static class TrainPreflight
{
    public const int MinExamples = 300;
    public const int MinTools = 60;
    public const double MaxMinutes = 90;
    public static readonly string[] Helpers = ["train_lora", "train_scales", "train_merge", "train_recipe"];

    static readonly Regex ExamplesRe = new(@"^examples (\d+)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    static readonly Regex CoveredRe = new(@"tools covered (\d+) of (\d+)", RegexOptions.CultureInvariant);
    static readonly Regex MinutesRe = new(@"estimated ([\d.]+) min", RegexOptions.CultureInvariant);
    static readonly Regex TooLongRe = new(@"tool rows ([\d.]+)%", RegexOptions.CultureInvariant);

    public static string ImportCode(string codeRoot) =>
        Py.F("import sys;sys.path.insert(0,%r);import %s", codeRoot, string.Join(",", Helpers));

    public static string? ImportProblem(int code, string stderr)
    {
        if (code == 0) return null;
        var lines = Py.SplitLines(Py.Strip(stderr));
        var tail = lines.Count > 0 ? lines[^1] : Py.F("exit %d", code);
        return Py.F("the training helper scripts don't import (%s)", Py.Head(tail, 200));
    }

    public static DryStats ParseDry(IEnumerable<string> lines)
    {
        var text = string.Join("\n", lines);
        int? examples = ExamplesRe.Match(text) is { Success: true } e ? int.Parse(e.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        int? covered = null, total = null;
        if (CoveredRe.Match(text) is { Success: true } c)
        {
            covered = int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture);
            total = int.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        double? minutes = MinutesRe.Match(text) is { Success: true } m && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var mv) ? mv : null;
        var share = 0.0;
        foreach (var line in lines)
            if (line.Contains("dropped too long", StringComparison.Ordinal) && TooLongRe.Match(line) is { Success: true } t && double.TryParse(t.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var tv)) share = Math.Max(share, tv);
        var errors = lines.Where(l => l.StartsWith("ERROR:", StringComparison.Ordinal)).ToList();
        return new DryStats(examples, covered, total, minutes, share, errors.Count > 0, errors);
    }

    public static List<string> DryProblems(DryStats s)
    {
        var problems = new List<string>();
        if (s.Examples == null || s.ToolsCovered == null || s.Minutes == null)
        {
            problems.Add("the dry run printed no recipe report I can read");
            return problems;
        }
        if (s.Examples < MinExamples) problems.Add(Py.F("only %d examples in the stratified set, need %d", s.Examples, MinExamples));
        if (s.ToolsCovered < MinTools) problems.Add(Py.F("only %d of %d tools covered, need %d", s.ToolsCovered, s.ToolsTotal ?? 0, MinTools));
        if (s.Minutes > MaxMinutes) problems.Add(Py.F("estimated %.0f minutes, over %.0f", s.Minutes, MaxMinutes));
        if (s.TooLongShare > 2.0) problems.Add(Py.F("%.1f%% of the tool rows are too long", s.TooLongShare));
        foreach (var err in s.Errors) problems.Add(Py.Head(err, 200));
        return problems;
    }

    public static Func<List<JsonObject>, Task<List<string>>> DryCheck(Platform platform, string python, string codeRoot, string persona, string basePath, Action<string>? say = null, CancellationToken ct = default) => async examples =>
    {
        say ??= _ => { };
        var data = Path.Combine(Path.GetTempPath(), "cinder-dry-" + platform.Secrets.TokenHex(8) + ".json");
        var folder = Path.Combine(Path.GetTempPath(), "cinder-dry-" + platform.Secrets.TokenHex(8));
        File.WriteAllText(data, PyJson.Dumps(TrainGate.Payload(examples, persona), JsonStyle.Default with { EnsureAscii = false }));
        try
        {
            var boot = Py.F("import sys,json;from pathlib import Path;sys.path.insert(0,%r);import train_lora;d=json.load(open(sys.argv[1]));train_lora.train(d,Path(sys.argv[2]),sys.argv[3])", codeRoot);
            var env = new Dictionary<string, string>();
            foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables()) env[(string)kv.Key] = (string?)kv.Value ?? "";
            env["TRAIN_DRY"] = "1";
            var proc = platform.Processes.Spawn([python, "-I", "-u", "-c", boot, data, folder, basePath], env, newSession: true);
            using var stop = ct.Register(() => proc.Signal(15));
            var lines = new List<string>();
            await foreach (var line in proc.Lines())
            {
                lines.Add(line);
                if (line.StartsWith("recipe v2", StringComparison.Ordinal) || line.StartsWith("examples ", StringComparison.Ordinal) || line.StartsWith("tools covered", StringComparison.Ordinal) || line.StartsWith("training tokens", StringComparison.Ordinal) || line.StartsWith("dropped too long", StringComparison.Ordinal) || line.StartsWith("ERROR", StringComparison.Ordinal))
                    say("dry run: " + line);
            }
            var code = await proc.Wait();
            if (ct.IsCancellationRequested) throw new KeyboardInterrupt();
            var problems = DryProblems(ParseDry(lines));
            if (code != 0) problems.Insert(0, Py.F("the dry run exited with %d", code));
            return problems;
        }
        finally
        {
            File.Delete(data);
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    };
}
