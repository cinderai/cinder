using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class TrainGate
{
    static readonly JsonStyle Pretty = JsonStyle.Default with { EnsureAscii = false };

    static async Task<int> ToolCommands(IReadOnlyList<string> argv, Platform platform)
    {
        var cmd = argv[0];
        var rest = argv.Skip(1).ToList();
        var config = Config.Load();
        var persona = Agent.ReadPersona(config.PersonaPath);
        if (cmd == "toolschemas")
        {
            var text = rest.Count > 0 ? string.Join(" ", rest) : null;
            platform.Out.Print(PyJson.Dumps(new JsonObject { ["rules"] = Agent.Rules, ["tools"] = Tools.Offered(text) }, Pretty));
            return 0;
        }
        var suite = ToolCheck.LoadSuite(rest.FirstOrDefault(a => a.EndsWith(".json", StringComparison.Ordinal)));
        if (cmd == "toolsuite")
        {
            platform.Out.Print(PyJson.Dumps(ToolCheck.Dump(suite, persona), Pretty));
            return 0;
        }
        var models = rest.Where(a => !a.StartsWith("--", StringComparison.Ordinal) && !a.EndsWith(".json", StringComparison.Ordinal)).ToList();
        if (models.Count == 0)
        {
            Console.Error.WriteLine("usage: toolcheck MODEL [MODEL2] [--quick] [--only CAT] [--detail] [--limit N]");
            return 2;
        }
        var quick = rest.Contains("--quick");
        var detail = rest.Contains("--detail");
        string? only = null;
        int? limit = null;
        var oi = rest.IndexOf("--only");
        if (oi >= 0 && oi + 1 < rest.Count) { only = rest[oi + 1]; models.Remove(only); }
        var li = rest.IndexOf("--limit");
        if (li >= 0 && li + 1 < rest.Count) { limit = (int)Py.ParseInt(rest[li + 1]); models.Remove(rest[li + 1]); }
        var chat = ToolCheck.OllamaChat(config.OllamaUrl);
        ToolScore? first = null;
        foreach (var model in models)
        {
            var score = await ToolCheck.Run(model, chat, persona, quick, limit, only, say: platform.Out.Print, suite: suite);
            platform.Out.Print(PyJson.Dumps(score.ToJson(), Pretty));
            if (detail)
                foreach (var r in score.Detail.Where(r => !r.Pass))
                    platform.Out.Print(Py.F("FAIL %s [%s] %s | calls=%s", r.CaseId, r.Cat, r.Why, string.Join(",", r.Calls)));
            if (first != null)
            {
                var (ok, why) = ToolCheck.Compare(first, score);
                platform.Out.Print(Py.F("%s vs %s: %s %s", model, first.Model, ok ? "would pass" : "would be rejected", why));
            }
            first ??= score;
        }
        return 0;
    }
}
