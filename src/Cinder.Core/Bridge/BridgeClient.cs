using System.Text.Json.Nodes;

namespace Cinder.Core.Bridge;

public interface IBridgeLink
{
    string Id { get; }

    Task Send(string text);

    Task Close(int code, string why);
}

public sealed record BridgeAdmit(bool Ok, int Status, string Why);

public sealed record BridgeAction(string Name, string Tool, string Description, JsonObject Schema, bool HasFields);

public sealed record ForceJob(string State, string Query, bool Ephemeral, string Priority, bool Silent, List<string> Names);

public sealed class ForceRun(ForceJob job)
{
    public ForceJob Job { get; } = job;
    public bool Acted { get; set; }
    public bool Succeeded { get; set; }
    public bool Failed { get; set; }
    public bool TimedOut { get; set; }
    public string Error { get; set; } = "";
}

public sealed class BridgeTurn
{
    public required BridgeClient Client { get; init; }
    public required string Game { get; init; }
    public required string Prompt { get; init; }
    public required List<ExtraTool> Tools { get; init; }
    public string Note { get; init; } = "";
    public bool Quiet { get; init; }
    public ForceRun? Force { get; init; }
}

public sealed class BridgeClient(IBridgeLink link, double now)
{
    public IBridgeLink Link { get; } = link;
    public string? Game { get; internal set; }
    public string Slug { get; internal set; } = "";
    public double Since { get; } = now;
    public bool Live { get; internal set; } = true;
    public double EngagedUntil { get; internal set; }
    public bool Forcing { get; internal set; }
    public IReadOnlyList<BridgeAction> Actions => actions;

    internal readonly List<BridgeAction> actions = [];
    internal readonly Dictionary<string, TaskCompletionSource<(bool Ok, string Message)>> Pending = new(StringComparer.Ordinal);
    internal readonly List<string> Fresh = [];
    internal readonly Dictionary<string, (double Until, string Reply)> Lines = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Ended = new(StringComparer.Ordinal);
    internal readonly Queue<string> EndedOrder = new();
    internal double Tokens = -1;
    internal double Refilled = now;
    internal int Drops;
    internal double LastTurn = double.NegativeInfinity;
    internal double LastSay = double.NegativeInfinity;
    internal bool Waking;
    internal bool WantTurn;
    internal bool Always;
    internal string LastReply = "maybe";
    internal ForceJob? NextForce;

    public BridgeAction? Find(string name) => actions.FirstOrDefault(a => a.Name == name);
}
