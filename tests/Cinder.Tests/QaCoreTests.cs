using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public class QaCoreTests
{
    static Incoming Msg(string text) => CoreRig.Msg(text, mentioned: true);

    static List<string?> Facts(CoreRig r) => r.Memory.ListFacts().Select(f => (string?)f["text"]).ToList();

    [Fact]
    public void Remember_my_birthday_really_saves()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("got it")]);
        r.Run(core, Msg("cinder remember my birthday is june 3"));
        Assert.Equal(["mia's birthday is june 3"], Facts(r));
        Assert.Contains("saved: mia's birthday is june 3", CoreRig.System(llm));
    }

    [Fact]
    public void Remember_with_nothing_saves_nothing()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("when is it")]);
        r.Run(core, Msg("cinder remember my birthday"));
        Assert.Empty(r.Memory.ListFacts());
        Assert.Contains("nothing was saved", CoreRig.System(llm));
    }

    [Fact]
    public void Forget_request_runs_forget()
    {
        var r = new CoreRig();
        r.Memory.AddFact("mia likes cats");
        r.Memory.AddFact("mia likes dogs");
        var (core, _, llm) = r.Build([Llm.Say("done")]);
        r.Run(core, Msg("@Cinder forget that i like cats"));
        Assert.Equal(["mia likes dogs"], Facts(r));
        Assert.Contains("deleted: mia likes cats", CoreRig.System(llm));
    }

    [Theory]
    [InlineData("cinder do you remember that time we got lost")]
    [InlineData("cinder i cant remember my password")]
    [InlineData("cinder forget that lol")]
    [InlineData("remember when we played cinder")]
    public void Remember_chatter_is_left_alone(string text)
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("ha"), Llm.Say("")]);
        r.Run(core, Msg(text));
        Assert.Empty(r.Memory.ListFacts());
        Assert.DoesNotContain("You already ran", CoreRig.System(llm));
    }

    [Fact]
    public void Every_llm_round_and_the_decider_ask_the_gpu()
    {
        var r = new CoreRig();
        var gpu = new EnsureGpu();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var llm = new FakeLLM([Llm.Call("start_typing"), Llm.Say("")]);
        r.V.Run(() => new Agent(llm, tools, "persona", r.Platform, gpu: gpu).Run(ToolKit.Ctx(), "x"));
        Assert.Equal(["llm", "llm"], gpu.Ensured);
        var agent = new Agent(new FakeLLM([]), tools, "persona", r.Platform, gpu: gpu);
        var decider = new Decider(new FakeLLM([Llm.Say("NO")]), r.Platform);
        _ = new CinderCore(CoreRig.Config(), r.Memory, agent, decider, r.Surface, r.Platform);
        r.V.Run(() => decider.ShouldSpeak(1, "mia: hi"));
        Assert.Same(gpu, decider.Gpu);
        Assert.Equal("llm", gpu.Ensured[^1]);
    }

    [Fact]
    public void Video_chat_does_not_record()
    {
        var r = new CoreRig();
        var screen = new FakeScreen();
        r.Memory.SetState("screen_on", "1");
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99, screen: screen);
        var (core, _, _) = r.Build([Llm.Say("lol yeah"), Llm.Say("")], tools: tools);
        r.Run(core, Msg("cinder did you see that video"));
        Assert.True(screen.Clips.Count == 0 && screen.Shots == 0);
    }
}

public class EnsureGpu : IGpu
{
    public readonly List<string> Ensured = new();
    public string? Held { get; set; }
    public IReadOnlyDictionary<string, IModelService> Clients { get; } = new Dictionary<string, IModelService>();
    public bool Locked => false;
    public bool AnyLoading => false;

    public Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default)
    {
        Ensured.Add(name);
        return Task.FromResult(new List<string>());
    }

    public Task Release(string name, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReleaseAll(CancellationToken ct = default) => Task.CompletedTask;
    public JsonObject Status() => new();
}
