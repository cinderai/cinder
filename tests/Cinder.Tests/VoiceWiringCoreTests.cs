using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public partial class VoiceWiringTests
{
    static (CinderCore Core, FakeLLM Llm, FakeLLM Deciding, CoreRig Rig) Build(IEnumerable<object> brain, IEnumerable<object>? decide = null)
    {
        var r = new CoreRig();
        var llm = new FakeLLM(brain);
        var deciding = new FakeLLM(decide ?? []);
        var core = new CinderCore(CoreRig.Config(), r.Memory, new Agent(llm, new Tools(r.Surface, r.Memory, r.Platform, selfId: 99), "persona", r.Platform), new Decider(deciding, r.Platform, cooldown: 30), r.Surface, r.Platform);
        return (core, llm, deciding, r);
    }

    static Incoming Heard(string text, long id = 1L << 60, bool mentioned = false, bool viaVoice = true, bool smallCall = false, bool listenOnly = false) =>
        new(id, 10, 1, 7, "mia", text, mentioned, false, false, viaVoice, smallCall, listenOnly);

    [Fact]
    public void Voice_turn_only_speaks()
    {
        var (core, llm, deciding, r) = Build([Llm.Call("reply_to", CoreRig.Args(("message_id", 1L << 60), ("text", "ha [laugh] yeah"))), Llm.Say("")]);
        Assert.Equal("answered", r.Run(core, Heard("what you up to", mentioned: true)));
        var kinds = r.Surface.Events.Select(e => (string?)e[0]).ToList();
        Assert.DoesNotContain("send", kinds);
        Assert.DoesNotContain("typing", kinds);
        Assert.True(r.Surface.Has("say", 10L, "ha [laugh] yeah"));
        Assert.Contains(CinderCore.VoiceNote, CoreRig.System(llm));
        Assert.Empty(deciding.Calls);
        Assert.Equal("ha yeah", (string?)r.Memory.Recent(10, 5)[^1]["text"]);
    }

    [Fact]
    public void Voice_fallback_text_is_spoken()
    {
        var (core, _, _, r) = Build([Llm.Say("sure thing")]);
        r.Run(core, Heard("can you hear me", mentioned: true));
        Assert.True(r.Surface.Has("say", 10L, "sure thing"));
    }

    [Fact]
    public void Undirected_voice_still_asks_decider()
    {
        var (core, _, deciding, r) = Build([], [Llm.Say("NO")]);
        Assert.Equal("skipped", r.Run(core, Heard("nice weather")));
        Assert.Single(deciding.Calls);
    }

    [Fact]
    public void Voice_never_forces_a_reply()
    {
        var (core, llm, _, r) = Build([Llm.Say(""), Llm.Say("forced")]);
        Assert.Equal("quiet", r.Run(core, Heard("cinder hmm", mentioned: true)));
        Assert.Single(llm.Calls);
        Assert.DoesNotContain("really should answer", CoreRig.System(llm));
        Assert.Empty(r.Surface.Events.Where(e => (string?)e[0] is "say" or "send"));
    }

    [Fact]
    public void Text_ping_still_forced()
    {
        var (core, llm, _, r) = Build([Llm.Say(""), Llm.Say("ok ok")]);
        Assert.Equal("answered", r.Run(core, Heard("cinder hmm", mentioned: true, viaVoice: false)));
        Assert.Equal(2, llm.Calls.Count);
    }

    [Fact]
    public void Listen_only_is_logged_but_never_answered()
    {
        var (core, llm, deciding, r) = Build([]);
        Assert.Equal("skipped", r.Run(core, Heard("yeah", listenOnly: true)));
        Assert.True(r.Memory.Count("messages") == 1 && deciding.Calls.Count == 0 && llm.Calls.Count == 0);
    }

    [Fact]
    public void Voice_decider_prompt_and_small_call_hint()
    {
        var (core, _, deciding, r) = Build([Llm.Say("sure")], [Llm.Say("NO"), Llm.Say("YES")]);
        r.Run(core, Heard("anyone know the time"));
        r.Run(core, Heard("anyone know the time now", id: (1L << 60) + 1, smallCall: true));
        var first = (string)deciding.Calls[0].Messages[0]["content"]!;
        var second = (string)deciding.Calls[1].Messages[0]["content"]!;
        Assert.True(first.Contains("voice call") && !first.Contains("one or two people"));
        Assert.Contains("one or two people", second);
    }
}
