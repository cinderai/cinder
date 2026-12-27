using Discord;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;
using Cinder.Web;

namespace Cinder.Tests;

public sealed class Rolls(double[] values, double rest = 0.99) : IRandom
{
    readonly Queue<double> queue = new(values);

    public Rolls(double first) : this([first]) { }

    public Rolls(double first, double second) : this([first, second]) { }

    public static Rolls Rest(double rest) => new([], rest);

    public double Random() => queue.Count > 0 ? queue.Dequeue() : rest;
    public T Choice<T>(IReadOnlyList<T> seq) => seq[0];
    public long RandBelow(long n) => throw new NotSupportedException();
    public long RandRange(long start, long stop) => throw new NotSupportedException();
    public long RandInt(long a, long b) => throw new NotSupportedException();
    public double Uniform(double a, double b) => throw new NotSupportedException();
    public void Shuffle<T>(IList<T> x) => throw new NotSupportedException();
    public List<T> Sample<T>(IReadOnlyList<T> population, int k) => throw new NotSupportedException();
    public ulong GetRandBits(int k) => throw new NotSupportedException();
}

public sealed class TalkVoice : IVoiceControl
{
    public long? ChannelId { get; set; }
    public List<long> Joined { get; } = new();
    public List<string> Left { get; } = new();
    public bool Connected => ChannelId != null;

    public Task JoinVc(long channelId)
    {
        ChannelId = channelId;
        Joined.Add(channelId);
        return Task.CompletedTask;
    }

    public Task LeaveVc(string reason = "asked")
    {
        Left.Add(reason);
        ChannelId = null;
        return Task.CompletedTask;
    }
}

public sealed class TalkSide(CinderCore core, TalkVoice voice, Memory memory, Platform platform, IServer guild, Dictionary<long, FakeChan> channels) : IDriveSide
{
    public CinderCore Core => core;
    public IVoiceControl Voice => voice;
    public Memory Memory => memory;
    public Config Config => core.Config;
    public Platform Platform => platform;
    public long? SelfId => 99;
    public IServer? GetGuild(long id) => guild;
    public IChan? GetChannel(long id) => channels.TryGetValue(id, out var c) ? c : null;
    public int VoiceHumans() => voice.ChannelId is { } id && channels.TryGetValue(id, out var room) ? room.Members.Count(m => !m.Bot) : 0;
}

public sealed class TalkRig
{
    public const double T0 = 1_800_000_000.0;
    public readonly Vloop V = new();
    public readonly FakeSurface Surface = new();
    public readonly Memory Memory;

    public TalkRig()
    {
        Memory = Fresh();
        Avatar.Bus = new AvatarBus(clock: V.Clock.Time);
        Avatar.Out = V.Out;
    }

    public Memory Fresh() => new(":memory:", V.Clock, V.Platform.Random);

    public Platform Platform => V.Platform;

    public (CinderCore Core, ManualClock Clock, ManualClock Wall) Build(IEnumerable<object>? brain = null, IEnumerable<object>? decide = null, IVoiceControl? voice = null, Memory? memory = null, Config? config = null)
    {
        memory ??= Memory;
        config ??= new Config { AllowedGuildId = 1, ContextMessages = 15 };
        var tools = new Tools(Surface, memory, Platform, selfId: 99, voice: voice);
        var agent = new Agent(new FakeLLM(brain ?? []), tools, "persona", Platform);
        var decider = new Decider(new FakeLLM(decide ?? []), Platform, cooldown: 30);
        var core = new CinderCore(config, memory, agent, decider, Surface, Platform);
        var clock = new ManualClock();
        core.Convo.Clock = clock;
        core.Convo.Ask.Clock = clock;
        var wall = new ManualClock { Now = T0 };
        core.Initiative.Clock = wall;
        core.Initiative.Maint = "/nonexistent/maint";
        return (core, clock, wall);
    }

    public static Incoming Msg(string text, long id = 1, long channelId = 10, long authorId = 7, string authorName = "mia", bool mentioned = false, bool repliedToMe = false,
        bool viaVoice = false, bool listenOnly = false, bool repliedOther = false) =>
        new(id, channelId, 1, authorId, authorName, text, mentioned, repliedToMe, false, viaVoice, false, listenOnly, repliedOther);

    public string Run(CinderCore core, Incoming msg) => V.Run(() => core.OnMessage(msg));

    public static FakeLLM Brain(CinderCore core) => (FakeLLM)core.Agent.Llm;

    public static FakeLLM Decide(CinderCore core) => (FakeLLM)core.Decider.Llm!;

    public static string PromptOf(CinderCore core, int n = 0) => (string)Brain(core).Calls[n].Messages[0]["content"]!;

    public static FakeChan Chan(long id, string name = "general", bool ageRestricted = false, ChannelType kind = ChannelType.Text, bool send = true, int humans = 0, IServer? guild = null)
    {
        var c = new FakeChan(id, name) { Type = kind, AgeRestricted = ageRestricted, Guild = guild, Perms = new Perms(true, send, send, send, true, true) };
        for (var i = 0; i < humans; i++) c.People.Add(new FakeMember(1000 + i));
        return c;
    }

    public (Drive Drive, CinderCore Core, ManualClock Wall, TalkVoice Voice, Dictionary<long, FakeChan> Channels) World(IEnumerable<object>? brain = null, IRandom? rolls = null, (long Id, int Humans)[]? voiceRooms = null, Memory? memory = null, Config? config = null)
    {
        memory ??= Memory;
        var voice = new TalkVoice();
        var (core, _, wall) = Build(brain, voice: voice, memory: memory, config: config);
        var guild = new FakeGuild([], []);
        var channels = new Dictionary<long, FakeChan>();
        foreach (var c in new[] { Chan(10), Chan(20, "start-here"), Chan(30, "late-night", ageRestricted: true), Chan(40, "bot-logs"), Chan(50, "quiet", send: false) })
        {
            c.Guild = guild;
            channels[c.Id] = c;
        }
        foreach (var (cid, humans) in voiceRooms ?? [])
        {
            var v = Chan(cid, "hangout", kind: ChannelType.Voice, humans: humans, guild: guild);
            guild.Voice.Add(v);
            channels[cid] = v;
        }
        var side = new TalkSide(core, voice, memory, Platform, guild, channels);
        var drive = new Drive(side, clock: wall, rng: rolls ?? Rolls.Rest(0.99));
        memory.SetState("verify_channel", 20L);
        return (drive, core, wall, voice, channels);
    }

    public static void Chat(CinderCore core, ManualClock wall, long channel, (long Who, string Text)[] rows, double ago = 20)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            var (who, text) = rows[i];
            var t = wall.Now - ago + i;
            core.Memory.LogMessage(channel, who, Py.F("p%d", who), text, messageId: 500 + i, ts: t);
            core.Initiative.Saw(Msg(text, channelId: channel, authorId: who, authorName: Py.F("p%d", who), id: 500 + i), t);
        }
    }
}

[Collection("core")]
public class InitiativeTests
{
    readonly TalkRig r = new();

    static Incoming Msg(string text, long id = 1, long channelId = 10, long authorId = 7, string authorName = "mia", bool mentioned = false, bool repliedToMe = false,
        bool viaVoice = false, bool listenOnly = false, bool repliedOther = false) =>
        TalkRig.Msg(text, id, channelId, authorId, authorName, mentioned, repliedToMe, viaVoice, listenOnly, repliedOther);

    static void Approx(double expected, double actual) => Assert.True(Math.Abs(expected - actual) <= Math.Max(1e-12, Math.Abs(expected) * 1e-6), Py.F("%r != %r", expected, actual));

    static Row R(params (string Key, object? Value)[] pairs)
    {
        var row = new Row();
        foreach (var (k, v) in pairs) row[k] = v;
        return row;
    }

    [Fact]
    public void Same_author_follow_is_answered_without_her_name()
    {
        var (core, clock, _) = r.Build([Llm.Say("sup"), Llm.Say("mostly hades again, i keep dying to the same boss")]);
        Assert.Equal("answered", r.Run(core, Msg("cinder you there", mentioned: true)));
        clock.Now += 60;
        Assert.Equal("answered", r.Run(core, Msg("what game are you playing", id: 2)));
        var text = TalkRig.PromptOf(core, 1);
        Assert.True(text.Contains(Convo.FollowNote) && !text.Contains("really should answer"));
    }

    [Fact]
    public void Follow_that_gets_silence_is_not_forced()
    {
        var (core, clock, _) = r.Build([Llm.Say("sup"), Llm.Say("")]);
        r.Run(core, Msg("cinder hi", mentioned: true));
        clock.Now += 30;
        Assert.Equal("quiet", r.Run(core, Msg("anyway how was school", id: 2)));
        Assert.Equal(2, TalkRig.Brain(core).Calls.Count);
    }

    [Fact]
    public void Window_expires()
    {
        var (core, clock, _) = r.Build([Llm.Say("sup")], [Llm.Say("NO")]);
        r.Run(core, Msg("cinder hi", mentioned: true));
        clock.Now += Convo.SecsSet + 1;
        Assert.Equal("skipped", r.Run(core, Msg("what game are you playing", id: 2)));
    }

    [Fact]
    public void Chain_cap_closes_the_window()
    {
        var clock = new ManualClock();
        var c2 = new Convo(null, r.Platform, clock: clock);
        c2.Spoke(10, 7);
        clock.Now += 100;
        c2.Spoke(10, 7);
        clock.Now += 100;
        c2.Spoke(10, 7);
        clock.Now += 100;
        c2.Spoke(10, 7);
        clock.Now += 70;
        Assert.Null(c2.Live(10));
    }

    [Fact]
    public void Reply_to_her_stays_a_real_ping()
    {
        var (core, _, _) = r.Build([Llm.Say("haha")]);
        r.Run(core, Msg("lol", repliedToMe: true));
        Assert.Contains("really should answer", TalkRig.PromptOf(core));
    }

    [Fact]
    public void Third_person_quick_reply_counts()
    {
        var clock = new ManualClock();
        var c = new Convo(null, r.Platform, clock: clock);
        c.Spoke(10, 7);
        clock.Now += 5;
        var rows = new List<Row> { R(("is_bot", 1L), ("message_id", 50L)) };
        Assert.Equal("yes", c.Rule(Msg("lmao true", authorId: 8, authorName: "joe", id: 2), rows));
    }

    [Fact]
    public void Third_person_later_asks_the_classifier()
    {
        foreach (var (answer, output) in new[] { ("YES", "answered"), ("NO", "skipped") })
        {
            var mem = r.Fresh();
            var (core, clock, _) = r.Build([Llm.Say("sup"), Llm.Say("pizza wins but only with pineapple on it")], [Llm.Say(answer), Llm.Say("NO")], memory: mem);
            r.Run(core, Msg("cinder hi", mentioned: true));
            clock.Now += 60;
            mem.LogMessage(10, 9, "bo", "brb", messageId: 3);
            var got = r.Run(core, Msg("i think pizza is better tbh", id: 4, authorId: 8, authorName: "joe"));
            Assert.Equal(output, got);
            var asked = (string)TalkRig.Decide(core).Calls[0].Messages[0]["content"]!;
            Assert.Contains("reply to Cinder", asked);
        }
    }

    [Fact]
    public void Mention_of_someone_else_is_not_for_her()
    {
        var c = new Convo(null, r.Platform, clock: new ManualClock());
        c.Spoke(10, 7);
        Assert.Null(c.Rule(Msg("@joe you coming?"), []));
        Assert.Null(c.Rule(Msg("you coming?", repliedOther: true), []));
    }

    [Fact]
    public void Naming_another_person_needs_the_classifier()
    {
        var c = new Convo(null, r.Platform, clock: new ManualClock());
        c.Spoke(10, 7);
        var rows = new List<Row> { R(("is_bot", 0L), ("author_id", 8L), ("author_name", "joe"), ("message_id", 5L)), R(("is_bot", 1L), ("message_id", 6L)) };
        Assert.Equal("maybe", c.Rule(Msg("joe did you finish it"), rows));
    }

    [Fact]
    public void Voice_window_same_speaker()
    {
        var (core, clock, _) = r.Build([Llm.Say("hey"), Llm.Say("nice")], []);
        r.Run(core, Msg("cinder hi", mentioned: true, viaVoice: true, id: 1_000_000_000_000_000_000));
        clock.Now += 90;
        var output = r.Run(core, Msg("so what do you think about it", viaVoice: true, id: 1_000_000_000_000_000_001));
        Assert.Equal("answered", output);
        clock.Now += 1;
        Assert.False(core.Convo.VoiceFollows(10, 8));
    }

    [Fact]
    public void Voice_window_keeps_anti_chatter()
    {
        var (core, clock, _) = r.Build([Llm.Say("hey")], []);
        r.Run(core, Msg("cinder hi", mentioned: true, viaVoice: true, id: 1_000_000_000_000_000_000));
        clock.Now += 30;
        Assert.Equal("skipped", r.Run(core, Msg("ok", viaVoice: true, listenOnly: true, id: 1_000_000_000_000_000_001)));
    }

    [Fact]
    public void Unprompted_reply_cap()
    {
        var (core, _, wall) = r.Build();
        var init = core.Initiative;
        for (var i = 0; i < 4; i++)
        {
            Assert.True(init.Allowed("reply", 10).Ok);
            init.Mark("reply", 10, wall.Now + i);
        }
        Assert.Equal((false, "reply cap"), init.Allowed("reply", 10));
        Assert.True(init.Allowed("reply", 11).Ok);
        wall.Now += 601;
        Assert.True(init.Allowed("reply", 10).Ok);
    }

    [Fact]
    public void Chime_lean_and_guards()
    {
        var (core, _, _) = r.Build([Llm.Say("only if someone brings snacks, i am not watching hungry")], [Llm.Say("YES")]);
        Assert.Equal("answered", r.Run(core, Msg("anyone watching the game tonight?")));
        Assert.Contains(Convo.Lean, (string)TalkRig.Decide(core).Calls[0].Messages[0]["content"]!);
        var rows = core.Initiative.Rows();
        Assert.Contains(rows, x => x.Str("kind") == "reply" && x.Long("ok") == 1);
        r.Memory.SetState("verify_channel", 20L);
        Assert.Equal("skipped", r.Run(core, Msg("anyone?", channelId: 20, id: 5)));
        r.Surface.Restricted.Add(21);
        Assert.Equal("skipped", r.Run(core, Msg("anyone?", channelId: 21, id: 6)));
        Assert.Equal("skipped", r.Run(core, Msg("i'm so sad today", channelId: 22, id: 7)));
        Assert.Single(TalkRig.Decide(core).Calls);
    }

    [Fact]
    public void Gap_and_hourly_cap_survive_a_restart()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        init.Mark("start", 10, wall.Now);
        Assert.Equal((false, "gap"), init.Allowed("start", 10));
        init.Mark("start", 11, wall.Now);
        init.Mark("start", 12, wall.Now);
        var again = new Initiative(r.Memory, clock: wall);
        Assert.Equal((false, "gap"), again.Allowed("start", 10));
        Assert.Equal((false, "hourly cap"), again.Allowed("start", 13));
        wall.Now += 3601;
        Assert.True(again.Allowed("start", 13).Ok);
    }

    [Fact]
    public void Skip_backs_off_ten_minutes()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        init.Mark("start", 10, wall.Now, "skip");
        Assert.Equal((false, "backoff"), init.Allowed("start", 10));
        Assert.Empty(init.Marks.List("hour"));
        wall.Now += 601;
        Assert.True(init.Allowed("start", 10).Ok);
    }

    static void Seed(Initiative init, long channel, double now, (long Who, string Text)[] rows)
    {
        for (var i = 0; i < rows.Length; i++)
            init.Saw(Msg(rows[i].Text, channelId: channel, authorId: rows[i].Who, authorName: Py.F("p%d", rows[i].Who), id: 100 + i), now + i);
    }

    [Fact]
    public void Probability_baseline_signals_and_max()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        var k = init.Knobs();
        Seed(init, 10, wall.Now - 200, [(7, "just got home")]);
        Approx(Initiative.K(k, "base"), init.Chance(10, wall.Now));
        Seed(init, 11, wall.Now - 20, [(7, "anyone know a good game for 4 people?")]);
        Approx(Initiative.K(k, "base") * 4, init.Chance(11, wall.Now));
        Seed(init, 12, wall.Now - 20, [(7, "lmao i'm dead")]);
        Approx(Initiative.K(k, "base") * 3, init.Chance(12, wall.Now));
        Seed(init, 13, wall.Now - 20, [(7, "did you see the news, they just announced it")]);
        Approx(Initiative.K(k, "base") * 3, init.Chance(13, wall.Now));
        Seed(init, 14, wall.Now - 30, [(7, "one"), (8, "two"), (7, "three")]);
        Approx(Initiative.K(k, "base") * 3, init.Chance(14, wall.Now));
        r.Memory.SetState("talk_caps", "{}");
        r.Memory.SetState("mood", "hyper");
        Seed(init, 15, wall.Now - 20, [(7, "lol did you see the news?")]);
        Approx(Initiative.K(k, "max_p"), init.Chance(15, wall.Now));
    }

    [Fact]
    public void Mood_modulates()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        Seed(init, 10, wall.Now - 200, [(7, "just got home")]);
        var b = Initiative.K(init.Knobs(), "base");
        r.Memory.SetState("mood", "sleepy");
        Approx(b * 0.3, init.Chance(10, wall.Now));
        r.Memory.SetState("mood", "chaotic");
        Approx(b * 1.8, init.Chance(10, wall.Now));
        r.Memory.SetState("mood", "smug");
        Approx(b * 1.3, init.Chance(10, wall.Now));
    }

    [Fact]
    public void Bad_moments_zero()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        Seed(init, 10, wall.Now - 20, [(7, "i'm so depressed lately")]);
        init.SawOwn(11, wall.Now - 30);
        Seed(init, 12, wall.Now - 25, [(7, "@joe you there"), (8, "@mia yeah"), (7, "@joe ok cool")]);
        Assert.Equal(0, init.Chance(10, wall.Now));
        Assert.Equal(0, init.Chance(11, wall.Now));
        Assert.Equal(0, init.Chance(12, wall.Now));
        Assert.Equal(0, init.Chance(99, wall.Now));
        Seed(init, 13, wall.Now - 20, [(7, new string('x', 500))]);
        Assert.True(init.Chance(13, wall.Now) < Initiative.K(init.Knobs(), "base") * 0.2);
    }

    [Fact]
    public void Chime_in_on_opinion_topics()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        Seed(init, 10, wall.Now - 20, [(7, "whats everyones favorite food"), (8, "pizza obviously, sushi is overrated")]);
        Assert.True(init.Chiming(10, wall.Now));
        var k = init.Knobs();
        var p = init.Chance(10, wall.Now, chime: true);
        Assert.True(p > init.Chance(10, wall.Now) && p <= Initiative.K(k, "chime_max_p"));
        r.Memory.SetState("mood", "hyper");
        Seed(init, 11, wall.Now - 20, [(7, "best anime of all time?"), (8, "lol mid take, frieren is the goat")]);
        Approx(Initiative.K(k, "chime_max_p"), init.Chance(11, wall.Now, chime: true));
        init.Mark("chime", 10, wall.Now);
        Assert.Equal((false, "chime gap"), init.Allowed("chime", 10));
        wall.Now += Initiative.K(k, "chime_gap") + 1;
        Assert.True(init.Allowed("chime", 10).Ok);
        Seed(init, 12, wall.Now - 20, [(7, "favorite game?")]);
        Assert.False(init.Chiming(12, wall.Now));
    }

    [Fact]
    public void Presets()
    {
        var init = new Initiative(r.Memory, clock: new ManualClock { Now = TalkRig.T0 });
        var normal = init.Knobs();
        init.SetPreset("quiet");
        Assert.True(Math.Abs(Initiative.K(init.Knobs(), "base") - Initiative.K(normal, "base") * 0.3) < 1e-12 && Initiative.K(init.Knobs(), "gap") == 90);
        init.SetPreset("chatty");
        var k = init.Knobs();
        Assert.True(Math.Abs(Initiative.K(k, "base") - Initiative.K(normal, "base") * 2.5) < 1e-12 && Initiative.K(k, "gap") == 15 && Initiative.K(k, "per_hour") == 8);
        Assert.Throws<ValueError>(() => init.SetPreset("loud"));
        Assert.Throws<ValueError>(() => init.SetCaps(R(("gap", 1L))));
        init.SetCaps(R(("per_hour", 5L)));
        Assert.Equal(5, Initiative.K(init.Knobs(), "per_hour"));
    }

    [Fact]
    public void Quiet_words_with_typos()
    {
        foreach (var text in new[] { "shut up", "shuut upp", "stfu", "be quiet", "be quite", "stop talking", "go awayyy", "leave us alone", "mute", "cinder shutup" })
            Assert.True(Convo.WantsQuiet(text), text);
        foreach (var text in new[] { "unmute", "you can talk again", "don't shut up", "i love that song", "my mic is muted lol" })
            Assert.False(Convo.WantsQuiet(text), text);
        Assert.True(Convo.WantsBack("you can talk again") && Convo.WantsBack("unmute"));
        Assert.True(Convo.WantsBack("come back", direct: true) && !Convo.WantsBack("come back to the lobby"));
    }

    [Fact]
    public void Quiet_mode_set_ack_and_end()
    {
        var (core, _, _) = r.Build([Llm.Say("hey")], [Llm.Say("YES")]);
        Assert.Equal("hushed", r.Run(core, Msg("cinder be quiet", mentioned: true)));
        Assert.Contains(r.Surface.Events, e => (string?)e[0] == "send" && Convo.Acks.Contains((string?)e[2]));
        Assert.True(core.Initiative.Quiet());
        Assert.Equal("quiet", r.Run(core, Msg("anyone up?", id: 2)));
        Assert.Equal((false, "quiet"), core.Initiative.Allowed("start", 10));
        r.Run(core, Msg("ok you can talk again", id: 3));
        Assert.False(core.Initiative.Quiet());
    }

    [Fact]
    public void Rude_quiet_gets_no_ack_and_expires()
    {
        var (core, _, wall) = r.Build();
        Assert.Equal("hushed", r.Run(core, Msg("cinder stfu", mentioned: true)));
        Assert.Empty(r.Surface.Kind("send"));
        wall.Now += 7201;
        Assert.False(core.Initiative.Quiet());
    }

    [Fact]
    public void Quiet_from_voice_leaves_voice()
    {
        var voice = new TalkVoice { ChannelId = 55 };
        var (core, _, _) = r.Build(voice: voice);
        Assert.Equal("hushed", r.Run(core, Msg("cinder go away", mentioned: true, viaVoice: true, channelId: 55, id: 1_000_000_000_000_000_000)));
        Assert.True(voice.Left.Count > 0 && voice.ChannelId == null);
        Assert.True(core.Initiative.Marks["left"][55] != 0);
    }

    void Tick(Drive drive) => r.V.Run(drive.Tick);

    [Fact]
    public void Tick_that_fails_the_dice_makes_no_llm_call()
    {
        var (drive, core, wall, _, _) = r.World(rolls: Rolls.Rest(0.999));
        TalkRig.Chat(core, wall, 10, [(7, "anyone know a good game?")]);
        Tick(drive);
        Assert.Empty(TalkRig.Brain(core).Calls);
        Assert.Empty(core.Initiative.Rows());
    }

    [Fact]
    public void Starter_sends_through_the_guards()
    {
        var (drive, core, wall, _, _) = r.World([Llm.Say("ok but has anyone tried the new boss yet")], rolls: new Rolls(0.0));
        TalkRig.Chat(core, wall, 10, [(7, "anyone know a good game?")]);
        Tick(drive);
        Assert.True(r.Surface.Has("send", 10L, "ok but has anyone tried the new boss yet", null));
        Assert.Equal("sent", core.Initiative.Rows()[0].Str("reason"));
        Assert.Equal((false, "gap"), core.Initiative.Allowed("start", 10));
    }

    [Fact]
    public void Skip_draft_backs_off()
    {
        var (drive, core, wall, _, _) = r.World([Llm.Say("SKIP")], rolls: new Rolls(0.0));
        TalkRig.Chat(core, wall, 10, [(7, "anyone know a good game?")]);
        Tick(drive);
        Assert.Empty(r.Surface.Kind("send"));
        Assert.Equal((false, "backoff"), core.Initiative.Allowed("start", 10));
    }

    [Fact]
    public void Blocked_draft_is_not_sent_and_counts()
    {
        var (drive, core, wall, _, _) = r.World([Llm.Say("@everyone wake up")], rolls: new Rolls(0.0));
        TalkRig.Chat(core, wall, 10, [(7, "anyone know a good game?")]);
        Tick(drive);
        Assert.Empty(r.Surface.Kind("send"));
        var row = core.Initiative.Rows()[0];
        Assert.True(row.Str("reason") == "blocked" && row.Long("ok") == 1);
        Assert.Single(core.Initiative.Marks.List("hour"));
    }

    [Fact]
    public void Never_starts_in_start_here_age_restricted_logs_or_muted()
    {
        var (drive, core, wall, _, _) = r.World(rolls: Rolls.Rest(0.0));
        foreach (var cid in new long[] { 20, 30, 40, 50 })
            TalkRig.Chat(core, wall, cid, [(7, "anyone know a good game?")]);
        Tick(drive);
        Assert.Empty(TalkRig.Brain(core).Calls);
        var reasons = core.Initiative.Rows().ToDictionary(x => x.Long("channel_id"), x => x.Str("reason"));
        Assert.Equal(new Dictionary<long, string> { [20] = "start-here", [30] = "age-restricted", [40] = "log channel", [50] = "can't send" }, reasons);
    }

    [Fact]
    public void Kill_switch_stops_everything()
    {
        var (drive, core, wall, voice, _) = r.World(rolls: Rolls.Rest(0.0), voiceRooms: [(70, 3)]);
        core.Initiative.SetOn(false);
        TalkRig.Chat(core, wall, 10, [(7, "anyone know a good game?")]);
        drive.Crowd[70] = wall.Now - 999;
        Tick(drive);
        Assert.True(TalkRig.Brain(core).Calls.Count == 0 && voice.Joined.Count == 0);
        Assert.Contains("off", Initiative.TalkCommand(core.Initiative, false, "status"));
        Assert.Equal("owner only sorry", Initiative.TalkCommand(core.Initiative, false, "on"));
        Initiative.TalkCommand(core.Initiative, true, "on");
        Assert.True(core.Initiative.On());
    }

    [Fact]
    public void Voice_join_needs_crowd_time_and_cooldown()
    {
        var (drive, core, wall, voice, _) = r.World(rolls: Rolls.Rest(0.0), voiceRooms: [(70, 2), (71, 1)]);
        Tick(drive);
        Assert.Empty(voice.Joined);
        wall.Now += 181;
        Tick(drive);
        Assert.Equal([70L], voice.Joined);
        Assert.Contains(core.Initiative.Rows()[^1].Str("kind"), new[] { "join", "hello" });
        wall.Now += 60;
        voice.ChannelId = null;
        Tick(drive);
        Assert.True(core.Initiative.Marks["left"][70] != 0);
        wall.Now += 3 * 3600 + 10;
        Assert.Equal((false, "join cooldown"), core.Initiative.Allowed("join", 70));
        wall.Now += 3 * 3600;
        Assert.True(core.Initiative.Allowed("join", 70).Ok);
    }

    [Fact]
    public void Voice_join_skips_when_quiet_or_single()
    {
        var (drive, core, wall, voice, _) = r.World(rolls: Rolls.Rest(0.0), voiceRooms: [(70, 2)]);
        core.Initiative.Hush();
        wall.Now += 400;
        Tick(drive);
        Tick(drive);
        Assert.Empty(voice.Joined);
        var (drive2, _, wall2, voice2, _) = r.World(rolls: Rolls.Rest(0.0), voiceRooms: [(70, 1)], memory: r.Fresh());
        wall2.Now += 400;
        Tick(drive2);
        Tick(drive2);
        Assert.Empty(voice2.Joined);
    }

    [Fact]
    public void Leaves_when_nobody_is_left()
    {
        var (drive, core, _, voice, channels) = r.World(voiceRooms: [(70, 2)]);
        voice.ChannelId = 70;
        drive.WasIn = 70;
        channels[70].People.Clear();
        Tick(drive);
        Assert.Equal(["nobody left"], voice.Left);
        Assert.False(core.Initiative.Marks["left"].ContainsKey(70));
    }

    [Fact]
    public void Greeting_chance_and_name_filter()
    {
        var (drive, core, wall, voice, _) = r.World(rolls: new Rolls(0.5, 0.0), voiceRooms: [(70, 2)]);
        voice.ChannelId = 70;
        var joe = new FakeMember(8, "joe");
        Assert.False(r.V.Run(() => drive.Greet(joe, 70)));
        Assert.True(r.V.Run(() => drive.Greet(joe, 70)));
        Assert.True(r.Surface.Has("say", 70L, "hey joe"));
        Assert.False(r.V.Run(() => drive.Greet(joe, 70)));
        wall.Now += 200;
        var bad = new FakeMember(9, "horny dude");
        drive.Rng = new Rolls(0.0);
        Assert.False(r.V.Run(() => drive.Greet(bad, 70)));
    }

    [Fact]
    public void Voice_speaks_first_within_limits()
    {
        var (drive, core, wall, voice, _) = r.World([Llm.Say("wait who won that"), Llm.Say("ok")], rolls: Rolls.Rest(0.0), voiceRooms: [(70, 3)]);
        voice.ChannelId = 70;
        drive.WasIn = 70;
        TalkRig.Chat(core, wall, 70, [(7, "and that's how i lost the whole run"), (8, "lmao no way")], ago: 30);
        foreach (var row in core.Initiative.Chans[70]) row.Voice = true;
        Tick(drive);
        Assert.True(r.Surface.Has("say", 70L, "wait who won that"));
        Assert.Equal((false, "voice gap"), core.Initiative.Allowed("voice", 70));
        for (var i = 0; i < 5; i++) core.Initiative.Mark("voice", 70, wall.Now + 301 * (i + 1));
        wall.Now += 301 * 6 + 1;
        Assert.Equal((false, "voice cap"), core.Initiative.Allowed("voice", 70));
    }

    sealed class Bot(IMessageHandler? core, Memory memory) : IBot
    {
        public Config Config => new();
        public Memory Memory => memory;
        public IToolbox? Tools => null;
        public IVoice? Voice => null;
        public ITtsClient? Tts => null;
        public IMessageHandler? Core => core;
        public IGpu? Gpu => null;
        public IReflector? Reflector => null;
        public ILive? Live => null;
        public bool IsReady => true;
        public long? SelfId => null;
        public long OwnerId => 0;
    }

    static JsonObject Json(Reply reply) => (JsonObject)PyJson.Loads(Py.DecodeUtf8Replace(reply.Body))!;

    static Req Post(object body) => new() { Method = "POST", Path = "/api/talk/set", Body = Py.Utf8(Py.JsonDumps(body)) };

    [Fact]
    public void Dashboard_talk_card_needs_key_and_csrf()
    {
        var dash = new Dash(new Bot(null, r.Memory), new Config(), "k", "", r.Platform);
        new Initiative(r.Memory).Hush();
        var tab = Json(dash.TalkTab(new Req()).GetAwaiter().GetResult());
        Assert.True((bool)tab["on"]! && (bool)tab["quiet"]! && tab.ContainsKey("knobs"));
        var off = dash.TalkSet(Post(new Row { ["on"] = false, ["preset"] = "chatty" })).GetAwaiter().GetResult();
        Assert.True(off.Status == 200 && (string?)Json(off)["talk"]!["preset"] == "chatty" && r.Memory.GetState("talk") == "off");
        var bad = Assert.Throws<Fail>(() => dash.TalkSet(Post(new Row { ["caps"] = new Row { ["gap"] = 9999L } })).GetAwaiter().GetResult());
        Assert.Equal(400, bad.Status);
        var caps = Json(dash.TalkSet(Post(new Row { ["caps"] = new Row { ["gap"] = 30L, ["react"] = 0.5 } })).GetAwaiter().GetResult());
        Assert.Equal(30.0, Py.Float(PyJson.ToPlain(caps["talk"]!["knobs"]!["gap"])));
        var unquiet = Json(dash.TalkUnquiet(new Req { Method = "POST", Path = "/api/talk/unquiet" }).GetAwaiter().GetResult());
        Assert.False((bool)unquiet["quiet"]!);
    }

    [Fact]
    public void Zero_cap_status_does_not_crash()
    {
        var wall = new ManualClock { Now = TalkRig.T0 };
        var init = new Initiative(r.Memory, clock: wall);
        init.Mark("start", 10, wall.Now);
        init.SetCaps(R(("per_hour", 0L)));
        Assert.Null(init.NextStart());
        Assert.Contains("not while the cap is 0", Initiative.TalkCommand(init, false, "status"));
        Assert.Null(init.Board()["next_start"]);
    }

    [Fact]
    public void Draft_labels_are_stripped()
    {
        Assert.Equal("wait who won", Initiative.FirstLine("Cinder (you): wait who won"));
        Assert.Equal("lol no", Initiative.FirstLine("you: lol no"));
        Assert.Equal("skip", Initiative.FirstLine("<think>x</think>\n\n\"skip\""));
    }

    [Fact]
    public void Tick_reads_settings_once()
    {
        var (drive, core, wall, _, _) = r.World(rolls: Rolls.Rest(0.999));
        for (long cid = 100; cid < 110; cid++)
            TalkRig.Chat(core, wall, cid, [(7, "anyone know a good game?")]);
        Initiative.Snapshot? seen = null;
        drive.Rng = new Watch(() => seen ??= core.Initiative.Frozen);
        Tick(drive);
        Assert.NotNull(seen);
        Assert.Null(core.Initiative.Frozen);
    }

    sealed class Watch(Action hit) : IRandom
    {
        public double Random()
        {
            hit();
            return 0.999;
        }
        public T Choice<T>(IReadOnlyList<T> seq) => seq[0];
        public long RandBelow(long n) => throw new NotSupportedException();
        public long RandRange(long start, long stop) => throw new NotSupportedException();
        public long RandInt(long a, long b) => throw new NotSupportedException();
        public double Uniform(double a, double b) => throw new NotSupportedException();
        public void Shuffle<T>(IList<T> x) => throw new NotSupportedException();
        public List<T> Sample<T>(IReadOnlyList<T> population, int k) => throw new NotSupportedException();
        public ulong GetRandBits(int k) => throw new NotSupportedException();
    }
}
