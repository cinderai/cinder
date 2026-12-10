using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class QuickClock : IClock
{
    public double Mono = 1000.0;

    public double Time() => 1767225600.0;

    public double Monotonic() => Mono;

    public Task Sleep(double seconds, CancellationToken ct = default) => Task.CompletedTask;

    public Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default) => work(ct);

    public Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) => work(ct);

    public Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default) => Task.FromResult(task.IsCompleted);
}

public sealed class ToolRig
{
    public readonly CaptureOutput Out = new();
    public readonly Platform Platform;
    public readonly ManualClock Clock = new();
    public readonly Memory Memory;
    public readonly FakeSurface Surface = new();
    public readonly Tools Tools;
    public readonly RunContext Ctx = ToolKit.Ctx();

    public ToolRig(bool bare = false)
    {
        Platform = ToolKit.Platform(Out);
        Memory = new Memory(":memory:", Platform.Clock, Platform.Random);
        Tools = bare
            ? new Tools(Surface, Memory, Platform)
            : new Tools(Surface, Memory, Platform, image: new FakeImage(), deepseek: new FakeDeepSeek(), voice: new FakeVoice(), selfId: 99, screen: new FakeScreen(), clock: Clock);
    }

    public ToolRig(Memory memory, Platform platform, IToolGroup? profile)
    {
        Platform = platform;
        Memory = memory;
        Tools = new Tools(Surface, Memory, Platform, selfId: 99, clock: Clock, profile: profile);
    }

    public FakeImage Image => (FakeImage)Tools.Image!;

    public string Call(string name, string args, RunContext? ctx = null) => Tools.Dispatch(name, JsonNode.Parse(args), ctx ?? Ctx).GetAwaiter().GetResult();

    public string CallRaw(string name, JsonNode? args, RunContext? ctx = null) => Tools.Dispatch(name, args, ctx ?? Ctx).GetAwaiter().GetResult();

    public void Add(IToolGroup group)
    {
        group.Tools = Tools;
        foreach (var spec in group.Handlers()) Tools.Handlers[spec.Name] = spec;
    }

    public HashSet<string> Names(string text, bool voice = false) =>
        Tools.SchemasFor(text, voice).Select(s => (string)s!["function"]!["name"]!).ToHashSet();
}

public static class ToolKit
{
    public static Platform Platform(IOutput? output = null) => new()
    {
        Clock = new QuickClock(),
        Random = new PyRandom(),
        Secrets = SystemSecrets.Instance,
        Files = RealFileSystem.Instance,
        Processes = ProcessRunner.Instance,
        Out = output ?? new CaptureOutput(),
        Env = new Env(new Dictionary<string, string>()),
    };

    public static RunContext Ctx() => new() { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };

    public static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    public static void Run(Task task) => task.GetAwaiter().GetResult();
}

public class BrokenImage : FakeImage
{
    public readonly List<string> Calls = new();

    public override Task<byte[]> Generate(string prompt, int width = 832, int height = 1216, bool selfPortrait = false, IReadOnlyList<string>? refs = null, double? refScale = null, string tier = "sfw", CancellationToken ct = default)
    {
        Calls.Add(prompt);
        throw new RuntimeError("gpu out of memory");
    }
}
