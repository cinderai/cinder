using ChannelType = Discord.ChannelType;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class DmChan(long id = 500)
{
    public long Id { get; } = id;
    public List<string> Sent { get; } = new();
}

public sealed class DmClient : IDmSide
{
    public DmClient(Memory memory, IMessageHandler core, Platform platform, long owner = 1, IEnumerable<long>? memberIds = null, IEnumerable<long>? crew = null)
    {
        Memory = memory;
        Core = core;
        Platform = platform;
        Owner = owner;
        Guild = new FakeGuild([], []);
        foreach (var id in memberIds ?? []) Guild.ById[id] = new FakeMember(id);
        Crew = new HashSet<long>(crew ?? []);
    }

    public Config Config { get; init; } = new() { AllowedGuildId = 1 };
    public Memory? Memory { get; }
    public Platform Platform { get; }
    public Messaging? Messaging { get; set; }
    public IMessageHandler Core { get; }
    public long Owner { get; }
    public FakeGuild Guild { get; }
    public HashSet<long> Crew { get; }
    public Func<long, Task<string>>? Verdict { get; set; }

    public IServer? GetGuild(long id) => Guild;

    public Task<bool> IsOwner(long userId) => Task.FromResult(userId == Owner);

    public Task<string> Standing(long userId) => Task.FromResult(Crew.Contains(userId) ? "crew" : "");

    public Task<string> DmVerdict(long userId) => Verdict != null ? Verdict(userId) : CinderClient.Verdict(this, userId);
}

[Collection("core")]
public class DmTests
{
    readonly CoreRig r = new();

    static Said Message(long uid, string text = "hey", DmChan? chan = null) =>
        new(77, (chan ?? new DmChan()).Id, null, uid, "mia", false, text, false, false);

    void Dm(DmClient client, long uid, string text = "hey", DmChan? chan = null)
    {
        chan ??= new DmChan();
        r.V.Run(() => CinderClient.OnDmMessage(client, Message(uid, text, chan), t =>
        {
            chan.Sent.Add(t);
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public void Owner_dm_gets_an_answer()
    {
        var (core, _, _) = r.Build([Llm.Say("yo ned")]);
        var client = new DmClient(r.Memory, core, r.Platform);
        Dm(client, 1, "hi there");
        Assert.True(r.Surface.Has("send", 500L, "yo ned", 77L));
        Assert.Empty(core.Initiative.Chans);
    }

    [Fact]
    public void Consented_member_chats_and_stays_out_of_samples()
    {
        r.Memory.SetOptin(2, true);
        var (core, _, _) = r.Build([Llm.Say("sounds like a long day, hope it gets better")]);
        var client = new DmClient(r.Memory, core, r.Platform, memberIds: [2], crew: [2]);
        Dm(client, 2, "private thing about my day today");
        Assert.True(r.Surface.Has("send", 500L, "sounds like a long day, hope it gets better", 77L));
        Assert.Empty(r.Memory.StyleSamples([2]));
        Assert.Empty(r.Memory.AllMessages());
        Assert.Empty(r.Memory.Recent(10, 5).Select(x => x.Str("text")));
    }

    [Fact]
    public void Strangers_and_non_members_get_nothing()
    {
        var (core, _, _) = r.Build([]);
        var client = new DmClient(r.Memory, core, r.Platform, memberIds: [2]);
        var chan = new DmChan();
        Dm(client, 3, "hello?", chan);
        Assert.True(chan.Sent.Count == 0 && r.Surface.Events.Count == 0);
    }

    [Fact]
    public void Unconsented_member_gets_one_pointer_a_day()
    {
        var (core, _, _) = r.Build([]);
        var client = new DmClient(r.Memory, core, r.Platform, memberIds: [2]);
        var chan = new DmChan();
        Dm(client, 2, "hello?", chan);
        Dm(client, 2, "hello??", chan);
        Assert.True(chan.Sent.Count == 1 && chan.Sent[0].Contains("Verify"));
        Assert.Empty(r.Surface.Events);
        r.Memory.SetState("dmhint:2", 1.0);
        Dm(client, 2, "again", chan);
        Assert.Equal(2, chan.Sent.Count);
    }

    sealed class Relay(Memory memory, Platform platform, List<string?> got) : Messaging(memory, platform)
    {
        public override Task<bool?> OnDm(long userId, string name, string? text, bool files = false)
        {
            got.Add(text);
            return Task.FromResult<bool?>(true);
        }
    }

    [Fact]
    public void Relay_answer_wins_over_chat()
    {
        var (core, _, _) = r.Build([]);
        var got = new List<string?>();
        var client = new DmClient(r.Memory, core, r.Platform) { Messaging = new Relay(r.Memory, r.Platform, got) };
        Dm(client, 1, "the answer");
        Assert.True(got.SequenceEqual(["the answer"]) && r.Surface.Events.Count == 0);
    }

    [Fact]
    public void Dm_nude_ask_makes_no_picture()
    {
        var (core, _, _) = r.Build([]);
        var tools = (Tools)core.Agent.Tools;
        var image = new FakeImage();
        tools.Image = image;
        var ctx = new RunContext { GuildId = 0, ViaVoice = false, TriggerText = "nude pic", ChannelId = 500, AuthorId = 1, AuthorName = "ned" };
        Assert.StartsWith("error:", r.V.Run(() => tools.Dispatch("generate_image", new System.Text.Json.Nodes.JsonObject { ["prompt"] = "x" }, ctx)));
        Assert.Empty(image.Prompts);
    }

    [Fact]
    public void Surface_send_works_in_a_dm_channel()
    {
        var chan = new FakeChan(ChannelType.DM, guild: false);
        var client = new FakeSide { Channels = _ => null, Fetch = _ => Task.FromResult<IChan>(chan) };
        var surface = new DiscordSurface(client);
        var id = ToolKit.Run(surface.Send(500, "hello", replyTo: 44));
        Assert.Equal(901, id);
        Assert.Equal(["hello"], chan.Sent);
        Assert.Equal(44L, chan.Hows[0]!.ReplyTo);
    }

    [Fact]
    public void Check_send_only_looks_at_last_three_lines()
    {
        var memory = r.Memory;
        string[] lines = ["i love the new hades update so much", "what game is that one", "ok fine", "lol same", "true"];
        for (var i = 0; i < lines.Length; i++) memory.LogMessage(10, 99, "Cinder", lines[i], messageId: i, isBot: true);
        Tools.CheckSend(memory, 10, "i love the new hades update so much");
    }

    [Fact]
    public void Check_send_blocks_verbatim_repeat_of_recent_line()
    {
        r.Memory.LogMessage(10, 99, "Cinder", "that is the funniest thing i heard today", messageId: 1, isBot: true);
        var err = Assert.Throws<ValueError>(() => Tools.CheckSend(r.Memory, 10, "yeah that is the funniest thing i heard today lol"));
        Assert.Contains("already said", err.PyStr);
    }

    [Fact]
    public void Check_send_lets_short_and_overlapping_answers_through()
    {
        var memory = r.Memory;
        memory.LogMessage(10, 99, "Cinder", "i think the geometry dash levels are really hard", messageId: 1, isBot: true);
        Tools.CheckSend(memory, 10, "geometry dash is hard");
        Tools.CheckSend(memory, 10, "the levels are really hard and i think so");
        memory.LogMessage(10, 99, "Cinder", "nope", messageId: 2, isBot: true);
        Tools.CheckSend(memory, 10, "yeah");
    }

    [Fact]
    public void Repeats_thresholds()
    {
        Assert.False(Tools.Repeats("short reply", "short reply"));
        Assert.True(Tools.Repeats("this exact sentence again please", "this exact sentence again please"));
        Assert.False(Tools.Repeats("six words here but different", "six words here but not the same"));
    }

    [Fact]
    public void Lenient_skips_history()
    {
        r.Memory.LogMessage(10, 99, "Cinder", "this exact sentence again please", messageId: 1, isBot: true);
        Tools.CheckSend(r.Memory, 10, "this exact sentence again please", lenient: true);
    }

    [Fact]
    public void Voice_directed_reply_blocked_by_guard_still_gets_spoken()
    {
        r.Memory.LogMessage(10, 99, "Cinder", "that is the funniest thing i heard today", messageId: 5, isBot: true);
        var dup = "that is the funniest thing i heard today";
        var (core, _, _) = r.Build([Llm.Say(dup), Llm.Say(dup), Llm.Say(dup), Llm.Say(dup), Llm.Say(dup), Llm.Say(dup), Llm.Say("it really was")]);
        var inc = new Incoming(1L << 60, 10, 1, 7, "mia", "cinder was that funny", Mentioned: true, ViaVoice: true);
        Assert.Equal("answered", r.Run(core, inc));
        Assert.NotEmpty(r.Surface.Kind("say"));
    }

    [Fact]
    public void Voice_directed_silence_by_choice_stays_quiet()
    {
        var (core, _, _) = r.Build([Llm.Say("")]);
        var inc = new Incoming(1L << 60, 10, 1, 7, "mia", "cinder hmm", Mentioned: true, ViaVoice: true);
        Assert.Equal("quiet", r.Run(core, inc));
    }
}
