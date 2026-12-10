using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Parity;

public static class Diff
{
    public static int Print(string goldenPath, string oursPath, int limit)
    {
        var a = PyJson.Loads(File.ReadAllText(goldenPath));
        var b = PyJson.Loads(File.ReadAllText(oursPath));
        var found = new List<(string Path, string Py, string Cs)>();
        Walk("", a, b, found, limit);
        string? lastStep = null;
        foreach (var (path, py, cs) in found)
        {
            var step = StepOf(path);
            if (step != null && step != lastStep && a is JsonObject root && root["steps"] is JsonArray steps && int.TryParse(step, out var i) && i < steps.Count)
                Console.WriteLine("  step " + step + ": " + Short(Py.JsonDumps(steps[i]?["event"], JsonStyle.Utf8), 160));
            lastStep = step;
            Console.WriteLine("    " + path + ": python=" + Short(py, 200) + " csharp=" + Short(cs, 200));
        }
        if (found.Count == 0) Console.WriteLine("  no differences");
        return found.Count == 0 ? 0 : 1;
    }

    static string? StepOf(string path)
    {
        if (!path.StartsWith(".steps[", StringComparison.Ordinal)) return null;
        var end = path.IndexOf(']');
        return path[7..end];
    }

    static string Short(string s, int n) => Py.Len(s) <= n ? s : Py.Slice(s, 0, n) + "...";

    static string Show(JsonNode? n) => n == null ? "null" : Py.JsonDumps(n, JsonStyle.Utf8);

    static void Walk(string path, JsonNode? a, JsonNode? b, List<(string, string, string)> found, int limit)
    {
        if (found.Count >= limit) return;
        if (a is JsonObject oa && b is JsonObject ob)
        {
            foreach (var key in oa.Select(kv => kv.Key).Union(ob.Select(kv => kv.Key)).Order(Py.Ordinal))
            {
                var has1 = oa.TryGetPropertyValue(key, out var va);
                var has2 = ob.TryGetPropertyValue(key, out var vb);
                if (!has1 || !has2) found.Add((path + "." + key, has1 ? Show(va) : "<missing>", has2 ? Show(vb) : "<missing>"));
                else Walk(path + "." + key, va, vb, found, limit);
                if (found.Count >= limit) return;
            }
            return;
        }
        if (a is JsonArray aa && b is JsonArray ab)
        {
            for (var i = 0; i < Math.Max(aa.Count, ab.Count); i++)
            {
                if (i >= aa.Count || i >= ab.Count)
                {
                    found.Add((path + "[" + i + "]", i < aa.Count ? Show(aa[i]) : "<missing>", i < ab.Count ? Show(ab[i]) : "<missing>"));
                    if (found.Count >= limit) return;
                    continue;
                }
                Walk(path + "[" + i + "]", aa[i], ab[i], found, limit);
                if (found.Count >= limit) return;
            }
            return;
        }
        var sa = Show(a);
        var sb = Show(b);
        if (sa != sb) found.Add((path, sa, sb));
    }
}
