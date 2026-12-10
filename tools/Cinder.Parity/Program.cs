using System.Diagnostics;
using Cinder.Core;

namespace Cinder.Parity;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "run") return Run(args[1], args[2]);
        if (args.Length >= 3 && args[0] == "diff") return Diff.Print(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 20);
        if (args.Length >= 4 && args[0] == "all") return All(args[1], args[2], args[3], args.Length > 4 ? args[4] : null);
        Console.Error.WriteLine("usage: cinder-parity run <scenario.jsonl> <out.json> | diff <golden.json> <ours.json> [N] | all <scenarios> <goldens> <out> [only]");
        return 2;
    }

    static int Run(string scenarioPath, string outPath)
    {
        var scenario = Scenario.Load(scenarioPath);
        var transcript = new Rig(scenario).Play();
        File.WriteAllText(outPath, Transcript.Canon(transcript));
        return 0;
    }

    static int All(string scenarios, string goldens, string outDir, string? only)
    {
        Directory.CreateDirectory(outDir);
        var failed = 0;
        foreach (var path in Directory.GetFiles(scenarios, "*.jsonl").Order(Py.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (only != null && !name.StartsWith(only, StringComparison.Ordinal)) continue;
            var golden = Path.Join(goldens, name + ".json");
            var ours = Path.Join(outDir, name + ".json");
            var self = Environment.ProcessPath!;
            var info = new ProcessStartInfo(self) { UseShellExecute = false };
            if (self.EndsWith("dotnet", StringComparison.Ordinal)) info.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var a in new[] { "run", path, ours }) info.ArgumentList.Add(a);
            using (var p = Process.Start(info)!) p.WaitForExit();
            if (!File.Exists(golden))
            {
                Console.WriteLine(name + ": no golden");
                failed++;
                continue;
            }
            var same = File.Exists(ours) && File.ReadAllBytes(golden).AsSpan().SequenceEqual(File.ReadAllBytes(ours));
            Console.WriteLine(name + ": " + (same ? "same" : "DIFFERENT"));
            if (!same)
            {
                failed++;
                if (File.Exists(ours)) Diff.Print(golden, ours, 8);
            }
        }
        Console.WriteLine(failed == 0 ? "all scenarios match" : failed + " scenario(s) differ");
        return failed == 0 ? 0 : 1;
    }
}
