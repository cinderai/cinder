using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class Vloop
{
    public readonly VirtualClock Clock;
    public readonly CaptureOutput Out = new();
    public readonly VirtualLoop Loop;
    public readonly Platform Platform;

    public Vloop(double mono = 1000.0)
    {
        Clock = new VirtualClock(mono: mono);
        Loop = new VirtualLoop(Clock);
        Platform = new Platform
        {
            Clock = Clock,
            Random = new PyRandom(),
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = Out,
            Env = new Env(new Dictionary<string, string>()),
        };
    }

    public T Run<T>(Func<Task<T>> work) => Loop.Run(work);

    public void Run(Func<Task> work) => Loop.Run(work);
}

public sealed class Bench
{
    public readonly Vloop V = new();
    public readonly ManualClock Clock = new();
    public readonly Memory Memory;
    public readonly FakeSurface Surface = new();
    public readonly FakeScreen Screen = new();
    public readonly Tools Tools;
    public readonly RunContext Ctx = new() { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };

    public Bench(IImageClient? image = null)
    {
        Memory = new Memory(":memory:", V.Clock, V.Platform.Random);
        Tools = new Tools(Surface, Memory, V.Platform, image: image ?? new FakeImage(), deepseek: new FakeDeepSeek(), voice: new FakeVoice(), selfId: 99, screen: Screen, clock: Clock);
    }

    public Platform Platform => V.Platform;

    public string Call(string name, JsonObject args, RunContext? ctx = null) => V.Run(() => Tools.Dispatch(name, args, ctx ?? Ctx));

    public RunResult Ask(Agent agent, string transcript, string notes = "", RunContext? ctx = null) => V.Run(() => agent.Run(ctx ?? Ctx, transcript, notes));
}
