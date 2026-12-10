using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class NameUseTests
{
    public static readonly (string Text, bool Owner, bool Called)[] Lines =
    [
        ("cinder", false, true),
        ("cinder", true, true),
        ("Cinder?", false, true),
        ("cinder what's your name", false, true),
        ("Cinder bro, what's your name?", false, true),
        ("cinder, what do you think", false, true),
        ("hey cinder", false, true),
        ("yo cinder you up", false, true),
        ("ok cinder sing something", false, true),
        ("thanks cinder", false, true),
        ("thank you cinder", false, true),
        ("good night cinder", false, true),
        ("what do you think cinder", false, true),
        ("is that true cinder?", false, true),
        ("cinder can you join vc", false, true),
        ("cinder do you like pizza", false, true),
        ("cinder are you there", false, true),
        ("cinder tell me a joke", false, true),
        ("cinder play a song", false, true),
        ("cinder you're so dumb lol", false, true),
        ("cinder i love you", false, true),
        ("cinder just say it", false, true),
        ("lol cinder you're funny", false, true),
        ("love you cinder", false, true),
        ("cinder: rate my setup", false, true),
        ("CINDER STOP", false, true),
        ("cinder why", false, true),
        ("cinder how are you", false, true),
        ("cinder wanna play", false, true),
        ("bye cinder", false, true),
        ("sinder what time is it", false, true),
        ("synder are you awake", false, true),
        ("cinders, you there?", false, true),
        ("sender what's your name", false, true),
        ("hey sender", false, true),
        ("cindr help", false, true),
        ("snyder say hi", false, true),
        ("cinder my bot friend what's up", true, true),
        ("cinder thoughts on this?", false, true),
        ("so cinder what now", false, true),
        ("cinder said she loves me", false, false),
        ("tell cinder to stop", false, false),
        ("cinder is funny", false, false),
        ("did you see cinder", false, false),
        ("did you see cinder?", false, false),
        ("ask cinder about it", false, false),
        ("i told cinder already", false, false),
        ("cinder's voice is so cute", false, false),
        ("cinder was wrong again", false, false),
        ("cinder keeps talking lol", false, false),
        ("cinder has a cat face", false, false),
        ("cinder just ignored me", false, false),
        ("i love cinder", false, false),
        ("me and cinder are friends", false, false),
        ("cinder she's so dumb", false, false),
        ("lol cinder is so dumb", false, false),
        ("talk to cinder", false, false),
        ("is cinder ok", false, false),
        ("the cinder bot is down", false, false),
        ("why does cinder do that", false, false),
        ("cinder probably hates me", false, false),
        ("joe, cinder is broken again", false, false),
        ("i think cinder likes you", false, false),
        ("what did cinder say", false, false),
        ("who's the sender of that", false, false),
        ("the sender was some guy", false, false),
        ("cinder cinder cinder", false, true),
        ("mia what did you eat", false, false),
        ("guys cinder is back", false, false),
        ("cinder did that on purpose", false, false),
        ("blame cinder", false, false),
        ("cinder would never", false, false),
        ("guys, cinder what's 2+2", false, true),
        ("wait wait cinder you saw that?", false, true),
        ("anyway cinder how was your day", false, true),
        ("so then cinder just left", false, false),
        ("honestly cinder carried us", false, false),
    ];

    [Fact]
    public void Table_is_big_enough() => Assert.True(Lines.Length >= 60);

    [Fact]
    public void Accuracy_floor()
    {
        var wrong = Lines.Where(l => (NameUse.Read(l.Text, l.Owner, ["joe", "mia"]).Aim == Aim.Called) != l.Called).Select(l => l.Text).ToList();
        var score = 1.0 - (double)wrong.Count / Lines.Length;
        Assert.True(score >= 0.95, Py.F("%.3f, wrong: %s", score, string.Join(" | ", wrong)));
    }

    [Fact]
    public void No_name_is_none() => Assert.Equal(Aim.None, NameUse.Read("what time is it").Aim);

    [Fact]
    public void Owner_gets_a_softer_read()
    {
        Assert.Equal(Aim.About, NameUse.Read("cinder my favorite cat").Aim);
        Assert.Equal(Aim.Called, NameUse.Read("cinder my favorite cat", owner: true).Aim);
    }

    [Fact]
    public void Line_aimed_at_someone_else_by_name()
    {
        Assert.Equal(Aim.About, NameUse.Read("joe, thanks cinder", others: ["joe"]).Aim);
        Assert.Equal(Aim.Called, NameUse.Read("thanks cinder", others: ["joe"]).Aim);
    }
}

public class VoiceJunkTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("you")]
    [InlineData("Thank you.")]
    [InlineData("Thanks for watching!")]
    [InlineData("[Music]")]
    [InlineData("(upbeat music)")]
    [InlineData("♪ ♪")]
    [InlineData("Mm-hmm")]
    [InlineData("Mmm")]
    [InlineData("Oh. Oh. Oh.")]
    [InlineData("Ah!")]
    [InlineData("Ha ha ha")]
    [InlineData("wu wu we")]
    [InlineData("...")]
    public void Junk_is_dropped(string text) => Assert.NotNull(Voice.Junk(text));

    [Theory]
    [InlineData("Cinder")]
    [InlineData("sinder?")]
    [InlineData("Let me cook")]
    [InlineData("yeah")]
    [InlineData("no")]
    [InlineData("what's your name")]
    [InlineData("Put a little bit of this")]
    public void Real_lines_stay(string text) => Assert.Null(Voice.Junk(text));
}

public class VoiceQueueTests
{
    static VoiceTurn T(long seq, string name, long user, double heard, string text = "hi") => new() { Seq = seq, Name = name, User = user, Heard = heard, Text = text, Directed = true };

    [Fact]
    public void Same_speaker_lines_merge()
    {
        var q = new VoiceQueue();
        var dropped = new List<(VoiceTurn, string)>();
        Assert.True(q.Add(T(1, "mia", 3, 0, "cinder bro"), dropped));
        Assert.False(q.Add(T(2, "mia", 3, 1, "what's your name"), dropped));
        var turn = q.Take(1, dropped)!;
        Assert.Equal("cinder bro what's your name", turn.Text);
        Assert.Equal(2, turn.Seq);
        Assert.Empty(dropped);
    }

    [Fact]
    public void Cap_drops_the_oldest()
    {
        var q = new VoiceQueue();
        var dropped = new List<(VoiceTurn Turn, string Why)>();
        q.Add(T(1, "a", 1, 0), dropped);
        q.Add(T(2, "b", 2, 0), dropped);
        q.Add(T(3, "c", 3, 0), dropped);
        Assert.Equal("a", dropped.Single().Turn.Name);
        Assert.Equal(2, q.Count);
    }

    [Fact]
    public void Old_lines_are_dropped_on_take()
    {
        var q = new VoiceQueue();
        var dropped = new List<(VoiceTurn Turn, string Why)>();
        q.Add(T(1, "a", 1, 0), dropped);
        q.Add(T(2, "b", 2, 20), dropped);
        var turn = q.Take(30, dropped)!;
        Assert.Equal("b", turn.Name);
        Assert.Equal("older than 14s", dropped.Single().Why);
    }

    [Fact]
    public void Two_people_close_together_get_brief_answers()
    {
        var q = new VoiceQueue();
        var dropped = new List<(VoiceTurn, string)>();
        q.Add(T(1, "a", 1, 0), dropped);
        q.Add(T(2, "b", 2, 3), dropped);
        var first = q.Take(3, dropped)!;
        Assert.True(first.Brief && q.Items[0].Brief);
    }
}

[Collection("voice")]
public class VoiceTurnTests
{
    sealed class Script(params string[] texts) : IWhisperClient
    {
        readonly Queue<string> left = new(texts);
        public string Name => "whisper";

        public Task<string> Transcribe(byte[] wav, CancellationToken ct = default) => Task.FromResult(left.Count > 0 ? left.Dequeue() : "");

        public Task Load(CancellationToken ct = default) => Task.CompletedTask;
        public Task Unload(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    static readonly byte[] Long = VoiceTests.Times(VoiceTests.Loud, 80);

    [Theory]
    [InlineData("sinder what's your name", true)]
    [InlineData("cinders, you there", true)]
    [InlineData("sender, say hi", true)]
    [InlineData("synder are you awake", true)]
    [InlineData("cinder said she loves me", false)]
    [InlineData("tell cinder to shut up", false)]
    [InlineData("we should play the boat game", false)]
    public void Directed_in_a_full_call(string text, bool directed)
    {
        var r = new VoiceRig(whisper: new Script(text));
        var heard = new List<(bool D, bool Q)>();
        r.Vm.Crowd = () => 4;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard.Add((d, q));
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Handle(3, "mia", Long);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([(directed, !directed)], heard);
    }

    [Theory]
    [InlineData("wait what's up with the screen share", false)]
    [InlineData("wait what", false)]
    [InlineData("did you see the build battle thing", false)]
    [InlineData("cinder what's up with the screen share", true)]
    public void Chatter_between_others_stays_silent(string text, bool directed)
    {
        var r = new VoiceRig(whisper: new Script(text));
        var heard = new List<bool>();
        r.Vm.Crowd = () => 3;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard.Add(d);
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Handle(3, "mia", Long);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([directed], heard);
    }

    [Theory]
    [InlineData("Oh Christmas tree")]
    [InlineData("Cough!")]
    [InlineData("Huh")]
    [InlineData("Cuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuckuck")]
    public void Whisper_hallucinations_are_dropped(string text)
    {
        var r = new VoiceRig(whisper: new Script(text));
        var heard = 0;
        r.Vm.Crowd = () => 1;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard++;
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Handle(3, "mia", Long);
            await r.Vm.LeaveVc();
        });
        Assert.Equal(0, heard);
    }

    [Fact]
    public void Follow_up_only_from_the_person_she_answered()
    {
        var r = new VoiceRig(whisper: new Script("cinder tell me a joke", "that was a good one honestly", "that was a good one honestly"));
        var heard = new List<(string N, bool D)>();
        r.Vm.Crowd = () => 3;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard.Add((n, d));
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Handle(3, "mia", Long);
            r.Vm.Answered = 3;
            r.Vm.LastSpoke = r.Clock.T;
            r.Clock.T += 40;
            r.Vm.LastSpoke = r.Clock.T;
            r.Clock.T += 3;
            await r.Vm.Handle(4, "bob", Long);
            await r.Vm.Handle(3, "mia", Long);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([("mia", true), ("bob", false), ("mia", false)], heard);
    }

    [Fact]
    public void Split_name_then_question_stays_directed()
    {
        var r = new VoiceRig(whisper: new Script("Cinder bro", "what's the capital of france", "what's the capital of spain"));
        var heard = new List<bool>();
        r.Vm.Crowd = () => 4;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard.Add(d);
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Handle(3, "mia", Long);
            r.Clock.T += 3;
            await r.Vm.Handle(3, "mia", Long);
            r.Clock.T += 20;
            await r.Vm.Handle(3, "mia", Long);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([true, true, false], heard);
    }

    [Fact]
    public void Junk_never_reaches_the_brain()
    {
        var r = new VoiceRig(whisper: new Script("", "Thank you.", "Mm-hmm", "[Music]"));
        var heard = 0;
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard++;
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            for (var i = 0; i < 4; i++) await r.Vm.Handle(3, "mia", Long);
            Assert.True(r.Vm.Noisy(3));
            await r.Vm.LeaveVc();
        });
        Assert.Equal(0, heard);
        Assert.Contains("dropped: whisper ghost from mia 'Thank you.'", r.Out);
    }

    [Fact]
    public void Busy_brain_queues_directed_lines_and_listens_to_the_rest()
    {
        var r = new VoiceRig(whisper: new Script("cinder what's up", "cinder are you there", "cinder hello", "lol nice", "cinder you there"));
        var gate = new TaskCompletionSource();
        var order = new List<(string Name, string Text, bool D)>();
        r.Vm.Crowd = () => 4;
        r.Vm.SetListener(async (u, n, t, d, s, q) =>
        {
            order.Add((n, t, d));
            if (d && order.Count(o => o.D) == 1) await gate.Task;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var first = Aio.Spawn(() => r.Vm.Handle(3, "mia", Long));
            await r.Sleep(0.01);
            await r.Vm.Handle(4, "joe", Long);
            await r.Vm.Handle(4, "joe", Long);
            await r.Vm.Handle(5, "bo", Long);
            Assert.Equal(1, r.Vm.Queue.Count);
            gate.SetResult();
            await first;
            await r.Vm.LeaveVc();
        });
        Assert.Equal(("mia", "cinder what's up", true), order[0]);
        Assert.Contains(("bo", "lol nice", false), order);
        Assert.Contains(("joe", "cinder are you there cinder hello", true), order);
        Assert.Equal(2, order.Count(o => o.D));
    }

    [Fact]
    public void Different_speaker_does_not_drop_an_answer()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.Release.Set();
            r.Vm.LatestBy = new() { ["joe"] = 5 };
            Voice.Turn.Value = new VoiceTurn { Seq = 1, Name = "mia", User = 3, Heard = r.Clock.T };
            var one = Aio.Spawn(() => r.Vm.Speak("for mia"));
            Voice.Turn.Value = new VoiceTurn { Seq = 5, Name = "joe", User = 4, Heard = r.Clock.T };
            var two = Aio.Spawn(() => r.Vm.Speak("for joe"));
            await r.WaitFor(Task.WhenAll(one, two), 1);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([Py.Utf8("wav:for mia"), Py.Utf8("wav:for joe")], r.Link.Played);
    }

    [Fact]
    public void Age_counts_from_when_the_brain_picked_it_up()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.Release.Set();
            r.Clock.T = 28;
            Voice.Turn.Value = new VoiceTurn { Seq = 1, Name = "mia", User = 3, Heard = 0, Picked = 20 };
            await r.Vm.Speak("slow brain answer");
            await r.Vm.LeaveVc();
        });
        Assert.Single(r.Link.Played);
    }

    [Fact]
    public void Timing_line_has_queue_and_hold()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.Release.Set();
            Voice.Turn.Value = new VoiceTurn { Seq = 1, Name = "mia", User = 3, End = 0, Cut = 0.5, Heard = 1, Picked = 2 };
            await r.Vm.Speak("hi there");
            await r.Vm.LeaveVc();
        });
        Assert.Contains("turn mia: speech end->cut 0.50s, whisper 0.50s, queue 1.00s", r.Out);
        Assert.Contains("hold ", r.Out);
    }
}

public class DaveLineTests
{
    sealed class Conn(DaveStats? stats) : IDaveConn
    {
        public IDaveSession? DaveSession => null;
        public long DaveProtocolVersion => stats?.Version ?? 0;
        public DaveStats? Stats => stats;
    }

    static Dave Make(DaveStats? stats) => new(new Conn(stats), new Dictionary<long, long>(), "audio");

    [Fact]
    public void Off_is_plain_audio()
    {
        var d = Make(new DaveStats(false, 0, false, 0, 0, 0, 0, 0));
        Assert.Equal("dave off, plain audio", d.Line());
        Assert.False((bool)d.Info()["on"]!);
    }

    [Fact]
    public void On_shows_real_counts()
    {
        var d = Make(new DaveStats(true, 1, true, 120, 3, 2, 0, 4));
        Assert.Equal("dave v1 ready=True users=4 ok=120 plain=3 failed=2 missing_key=0", d.Line());
        var info = d.Info();
        Assert.True((bool)info["ready"]!);
        Assert.Equal(120L, (long)info["ok"]!);
    }

    [Fact]
    public void No_stats_falls_back_to_the_old_summary() => Assert.StartsWith("dave v0 ready=False", Make(null).Line());
}

[Collection("core")]
public class VoiceCalledCoreTests
{
    static (CinderCore Core, FakeLLM Llm, CoreRig Rig) Build(IEnumerable<object> brain, IEnumerable<object>? decide = null)
    {
        var r = new CoreRig();
        var llm = new FakeLLM(brain);
        var core = new CinderCore(CoreRig.Config(), r.Memory, new Agent(llm, new Tools(r.Surface, r.Memory, r.Platform, selfId: 99), "persona", r.Platform), new Decider(new FakeLLM(decide ?? []), r.Platform, cooldown: 30), r.Surface, r.Platform);
        return (core, llm, r);
    }

    static Incoming Called(string text) => new(1L << 60, 10, 1, 7, "mia", text, Mentioned: true, ViaVoice: true, Called: true);

    [Fact]
    public void Empty_answer_gets_one_nudge()
    {
        var (core, llm, r) = Build([Llm.Say(""), Llm.Say("i'm cinder, obviously")]);
        Assert.Equal("answered", r.Run(core, Called("Cinder bro, what's your name?")));
        Assert.Equal(2, llm.Calls.Count);
        Assert.Contains("is talking to you in the voice call", CoreRig.System(llm, 1));
        Assert.True(r.Surface.Has("say", 10L, "i'm cinder, obviously"));
    }

    [Fact]
    public void Still_empty_falls_back_to_a_short_line()
    {
        var (core, llm, r) = Build([Llm.Say(""), Llm.Say("")]);
        Assert.Equal("answered", r.Run(core, Called("cinder what's your name")));
        Assert.Equal(2, llm.Calls.Count);
        var said = r.Surface.Events.Where(e => (string?)e[0] == "say").Select(e => (string?)e[2]).Single();
        Assert.Contains(said, CinderCore.VoiceAcks);
    }

    [Fact]
    public void Called_note_replaces_the_stay_quiet_note()
    {
        var (core, llm, r) = Build([Llm.Say("yeah")]);
        r.Run(core, Called("cinder you there"));
        Assert.Contains(CinderCore.CalledNote, CoreRig.System(llm));
        Assert.DoesNotContain(CinderCore.VoiceNote, CoreRig.System(llm));
    }

    [Fact]
    public void Text_name_about_her_is_not_a_ping()
    {
        var keep = NameUse.AboutChance;
        NameUse.AboutChance = 0;
        try
        {
            var (core, llm, r) = Build([Llm.Say("hm")], [Llm.Say("YES"), Llm.Say("YES"), Llm.Say("YES")]);
            Assert.Equal("skipped", r.Run(core, new Incoming(500, 10, 1, 7, "mia", "cinder is so funny today")));
            core.Convo.Spoke(10, 7);
            Assert.Equal("skipped", r.Run(core, new Incoming(501, 10, 1, 7, "mia", "cinder said she likes pizza")));
            Assert.Empty(llm.Calls);
            Assert.Empty(r.Surface.Kind("send"));
            Assert.Contains(r.V.Out.Lines, l => l.StartsWith("name used about me, not to me", StringComparison.Ordinal));
            Assert.Contains(r.V.Out.Lines, l => l == "msg from mia direct=False");
        }
        finally
        {
            NameUse.AboutChance = keep;
        }
    }

    [Fact]
    public void Text_name_calling_her_is_a_ping()
    {
        var (core, llm, r) = Build([Llm.Say("yeah?")]);
        Assert.Equal("answered", r.Run(core, new Incoming(502, 10, 1, 7, "mia", "cinder what do you think")));
        Assert.Single(llm.Calls);
    }

    [Fact]
    public void Failed_brain_on_a_call_still_says_something()
    {
        var (core, _, r) = Build([]);
        r.Run(core, Called("cinder you there"));
        Assert.True(r.Surface.Has("say", 10L, CinderCore.LagLine));
    }

    [Fact]
    public void She_knows_when_she_is_and_isnt_speaking()
    {
        var r = new VoiceRig();
        string? before = null, after = null;
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            before = r.Vm.StatusNote();
            r.Link.Release.Set();
            await r.Vm.Speak("hey there everyone");
            after = r.Vm.StatusNote();
            await r.Vm.LeaveVc();
        });
        Assert.Contains("haven't said anything", before);
        Assert.Contains("not speaking right now", after);
        Assert.Contains("hey there everyone", after);
        Assert.Same(Voice.Status!.Method, ((Func<string?>)r.Vm.StatusNote).Method);
    }
}
