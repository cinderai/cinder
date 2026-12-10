using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record HealthStats(int Turns, int Calls, int Errors, int FailedTurns, int LoopTurns)
{
    public double ErrorRate => Errors / (double)Math.Max(1, Calls);
    public double FailRate => FailedTurns / (double)Math.Max(1, Turns);
    public double LoopRate => LoopTurns / (double)Math.Max(1, Turns);

    public JsonObject ToJson() => new()
    {
        ["turns"] = Turns,
        ["calls"] = Calls,
        ["errors"] = Errors,
        ["failed_turns"] = FailedTurns,
        ["loop_turns"] = LoopTurns,
        ["error_rate"] = Math.Round(ErrorRate, 3),
        ["fail_rate"] = Math.Round(FailRate, 3),
        ["loop_rate"] = Math.Round(LoopRate, 3),
    };
}

public static class ToolHealth
{
    public const string Prefix = "th:";
    public const int MinTurns = 25;
    public const double WatchHours = 24;
    static readonly object Gate = new();

    static string Bucket(double ts) => DateTimeOffset.FromUnixTimeSeconds((long)ts).UtcDateTime.ToString("yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture);

    static double BucketStart(string hour) => new DateTimeOffset(DateTime.ParseExact(hour, "yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal)).ToUnixTimeSeconds();

    public static void Record(Memory memory, string model, RunResult result, double now)
    {
        if (string.IsNullOrEmpty(model)) return;
        var key = Prefix + model + "|" + Bucket(now);
        lock (Gate)
        {
            var cur = memory.GetState(key) is { } raw ? JsonNode.Parse(raw) as JsonObject ?? new JsonObject() : new JsonObject();
            void Bump(string name, int by) => cur[name] = (cur[name]?.GetValue<int>() ?? 0) + by;
            Bump("turns", 1);
            Bump("calls", result.ToolCalls);
            Bump("errors", result.Errors);
            if (result.Failed.Length > 0) Bump("failed", 1);
            if (result.Errors >= 3) Bump("loops", 1);
            memory.SetState(key, cur.ToJsonString());
        }
    }

    public static HealthStats Stats(Memory memory, string model, double from, double to)
    {
        int turns = 0, calls = 0, errors = 0, failed = 0, loops = 0;
        foreach (var key in memory.StateKeys(Prefix + model + "|"))
        {
            var hour = key[(Prefix.Length + model.Length + 1)..];
            double start;
            try { start = BucketStart(hour); }
            catch (FormatException) { continue; }
            if (start + 3600 <= from || start >= to) continue;
            if (memory.GetState(key) is not { } raw || JsonNode.Parse(raw) is not JsonObject o) continue;
            turns += o["turns"]?.GetValue<int>() ?? 0;
            calls += o["calls"]?.GetValue<int>() ?? 0;
            errors += o["errors"]?.GetValue<int>() ?? 0;
            failed += o["failed"]?.GetValue<int>() ?? 0;
            loops += o["loops"]?.GetValue<int>() ?? 0;
        }
        return new HealthStats(turns, calls, errors, failed, loops);
    }

    public static (bool Degraded, string Why) Verdict(HealthStats now, HealthStats? before)
    {
        if (now.Turns < MinTurns) return (false, Py.F("only %d turns so far, need %d to judge", now.Turns, MinTurns));
        var b = before is { Turns: >= MinTurns } ? before : null;
        var why = new List<string>();
        if (now.ErrorRate > 0.30 && now.ErrorRate > (b?.ErrorRate ?? 0.15) + 0.15) why.Add(Py.F("tool errors %.0f%% of calls (before %s)", now.ErrorRate * 100, b == null ? "no data" : Py.F("%.0f%%", b.ErrorRate * 100)));
        if (now.FailRate > 0.15 && now.FailRate > (b?.FailRate ?? 0.05) + 0.10) why.Add(Py.F("%.0f%% of turns failed outright (before %s)", now.FailRate * 100, b == null ? "no data" : Py.F("%.0f%%", b.FailRate * 100)));
        if (now.LoopTurns >= 4 && now.LoopRate > (b?.LoopRate ?? 0.0) * 2 + 0.03) why.Add(Py.F("%d turns looped on failing tools (%.0f%%)", now.LoopTurns, now.LoopRate * 100));
        return (why.Count > 0, string.Join("; ", why));
    }

    public static JsonObject Watch(string model, string previous, double now) => new()
    {
        ["model"] = model,
        ["prev"] = previous,
        ["since"] = now,
        ["until"] = now + WatchHours * 3600,
        ["state"] = "watching",
    };
}
