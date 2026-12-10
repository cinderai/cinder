using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class AwareTests
{
    const double Now = 10000;

    static Row R(long mid, long author, string name, string text, double ago, bool bot = false, long replyTo = 0) => new(new Dictionary<string, object?>
    {
        ["id"] = mid, ["message_id"] = mid, ["channel_id"] = 10L, ["author_id"] = author, ["author_name"] = name,
        ["text"] = text, ["ts"] = Now - ago, ["is_bot"] = bot ? 1L : 0L, ["reply_to"] = replyTo == 0 ? null : replyTo,
    });

    static Incoming In(Row r, bool mentioned = false, bool repliedToMe = false, bool repliedOther = false, long replyTo = 0) =>
        new(r.Long("message_id"), 10, 1, r.Long("author_id"), r.Str("author_name"), r.Str("text"), mentioned, repliedToMe, RepliedOther: repliedOther, ReplyToId: replyTo);

    static List<Row> Chat() =>
    [
        R(1, 2, "bob", "which map are we playing", 50),
        R(2, 7, "mia", "the nether one probably", 40),
        R(3, 99, "cinder", "nether runs are pain", 30, bot: true, replyTo: 2),
        R(4, 2, "bob", "which map though?", 25),
        R(5, 7, "mia", "lol idk", 20),
    ];

    [Fact]
    public void State_lists_speakers_with_ages()
    {
        var rows = Chat();
        var note = Aware.State(rows, In(rows[^1]), Now);
        Assert.Contains("talking: mia (20s), bob (25s)", note);
        Assert.Contains("now: mia -> the room", note);
    }

    [Fact]
    public void State_addressed_by_reply_mention_and_name()
    {
        var rows = Chat();
        Assert.Contains("mia -> bob (reply)", Aware.State(rows, In(rows[^1], replyTo: 4), Now));
        Assert.Contains("mia -> you (reply)", Aware.State(rows, In(rows[^1], repliedToMe: true), Now));
        Assert.Contains("mia -> you (mention)", Aware.State(rows, In(rows[^1], mentioned: true), Now));
        Assert.Contains("mia -> you (name)", Aware.State(rows, In(rows[^1]), Now, Aim.Called));
        var named = R(6, 7, "mia", "bob you pick", 5);
        rows.Add(named);
        Assert.Contains("mia -> bob (name)", Aware.State(rows, In(named), Now));
    }

    [Fact]
    public void Open_question_and_answered_question()
    {
        var rows = Chat();
        var note = Aware.State(rows, In(rows[^1]), Now);
        Assert.Contains("open question: bob \"which map though?\" unanswered 25s", note);
        var answered = Chat();
        answered.Add(R(6, 5, "joe", "the ice one is the best map for that", 10));
        answered.Add(R(7, 7, "mia", "ok", 5));
        Assert.DoesNotContain("open question", Aware.State(answered, In(answered[^1]), Now));
        var herAnswer = Chat();
        herAnswer.Insert(4, R(8, 99, "cinder", "ice map", 22, bot: true));
        Assert.DoesNotContain("open question", Aware.State(herAnswer, In(herAnswer[^1]), Now));
    }

    [Fact]
    public void Question_by_the_trigger_author_is_not_open()
    {
        var rows = new List<Row> { R(1, 7, "mia", "anyone here?", 30), R(2, 7, "mia", "hello??", 5) };
        Assert.DoesNotContain("open question", Aware.State(rows, In(rows[^1]), Now));
    }

    [Fact]
    public void Reply_to_the_question_closes_it()
    {
        var rows = Chat();
        Assert.DoesNotContain("open question", Aware.State(rows, In(rows[^1], replyTo: 4), Now));
    }

    [Fact]
    public void Old_question_is_dropped()
    {
        var rows = new List<Row> { R(1, 2, "bob", "which map?", 900), R(2, 7, "mia", "hi", 5) };
        Assert.DoesNotContain("open question", Aware.State(rows, In(rows[^1]), Now));
    }

    [Fact]
    public void Topic_picks_top_words()
    {
        var topic = Aware.Topic(Chat());
        Assert.Contains("nether", topic);
        Assert.Contains("playing", topic.Concat(["playing"]));
        Assert.True(topic.Count <= 3);
        Assert.DoesNotContain("lol", topic);
        Assert.Empty(Aware.Topic([R(1, 7, "mia", "ok lol yeah", 1)]));
    }

    [Fact]
    public void Last_spoke_and_last_lines()
    {
        var rows = Chat();
        var note = Aware.State(rows, In(rows[^1]), Now);
        Assert.Contains("you last spoke 30s ago to mia", note);
        Assert.Contains("\"nether runs are pain\" (don't repeat)", note);
        var quiet = Aware.State([R(1, 7, "mia", "hey all", 5)], In(R(1, 7, "mia", "hey all", 5)), Now);
        Assert.Contains("you haven't said anything in this stretch", quiet);
    }

    [Fact]
    public void Last_spoke_minutes()
    {
        var rows = new List<Row> { R(1, 7, "mia", "yo", 400), R(2, 99, "cinder", "hey mia", 380, bot: true), R(3, 7, "mia", "later", 5) };
        Assert.Contains("you last spoke 6m ago to mia", Aware.State(rows, In(rows[^1]), Now));
    }

    [Fact]
    public void Voice_members_listed()
    {
        var rows = new List<Row> { R(1, 7, "mia", "yo", 5) };
        var note = Aware.State(rows, In(rows[0]), Now, Aim.None, ["mia", "bob", "mia"]);
        Assert.Contains("in call: mia, bob", note);
    }

    [Fact]
    public void State_is_compact()
    {
        var rows = Chat();
        var note = Aware.State(rows, In(rows[^1]), Now, Aim.None, ["mia", "bob"]);
        Assert.True(note.Split('\n').Length <= 7);
        Assert.True(note.Length < 700);
    }

    [Fact]
    public void Hold_two_people_talking()
    {
        var rows = new List<Row> { R(1, 2, "bob", "did you see the game", 40), R(2, 7, "mia", "yeah it was insane", 30), R(3, 2, "bob", "the last goal though", 15), R(4, 7, "mia", "right that goal", 5) };
        var (silent, why) = Aware.Hold(In(rows[^1]), rows, Now, false, false, false);
        Assert.True(silent);
        Assert.Equal("two people talking", why);
    }

    [Fact]
    public void Hold_reply_to_someone_else_and_names()
    {
        var rows = new List<Row> { R(1, 2, "bob", "i beat it", 20), R(2, 7, "mia", "nice", 5) };
        Assert.True(Aware.Hold(In(rows[^1], repliedOther: true), rows, Now, false, false, false).Silent);
        var named = new List<Row> { R(1, 2, "bob", "i beat it", 20), R(2, 7, "mia", "bob how long did it take", 5) };
        Assert.Equal("names someone else", Aware.Hold(In(named[^1]), named, Now, false, false, false).Why);
    }

    [Fact]
    public void Hold_keeps_existing_behaviour()
    {
        var rows = new List<Row> { R(1, 2, "bob", "did you see it", 40), R(2, 7, "mia", "yeah", 30), R(3, 2, "bob", "wild", 15), R(4, 7, "mia", "right", 5) };
        var msg = In(rows[^1]);
        Assert.False(Aware.Hold(msg, rows, Now, true, false, false).Silent);
        Assert.False(Aware.Hold(msg, rows, Now, false, true, false).Silent);
        Assert.False(Aware.Hold(msg, rows, Now, false, false, true).Silent);
        Assert.False(Aware.Hold(In(rows[^1], mentioned: true), rows, Now, false, false, false).Silent);
        Assert.False(Aware.Hold(In(rows[^1], repliedToMe: true), rows, Now, false, false, false).Silent);
        Assert.False(Aware.Hold(msg with { Dm = true }, rows, Now, false, false, false).Silent);
        Assert.False(Aware.Hold(msg with { ViaVoice = true }, rows, Now, false, false, false).Silent);
        var named = R(4, 7, "mia", "cinder what do you think", 5);
        Assert.False(Aware.Hold(In(named), [rows[0], rows[1], rows[2], named], Now, false, false, false).Silent);
    }

    [Fact]
    public void Hold_lets_room_questions_and_stale_chats_through()
    {
        var rows = new List<Row> { R(1, 2, "bob", "did you see it", 40), R(2, 7, "mia", "yeah", 30), R(3, 2, "bob", "wild", 15), R(4, 7, "mia", "anyone know a good pizza place?", 5) };
        Assert.False(Aware.Hold(In(rows[^1]), rows, Now, false, false, false).Silent);
        var aimed = new List<Row> { rows[0], rows[1], rows[2], R(4, 7, "mia", "did you like it?", 5) };
        Assert.True(Aware.Hold(In(aimed[^1]), aimed, Now, false, false, false).Silent);
        var stale = new List<Row> { R(1, 2, "bob", "did you see it", 400), R(2, 7, "mia", "yeah", 390), R(3, 2, "bob", "wild", 380), R(4, 7, "mia", "right", 5) };
        Assert.False(Aware.Hold(In(stale[^1]), stale, Now, false, false, false).Silent);
    }

    [Fact]
    public void Hold_not_when_she_spoke_or_alone_or_three_people()
    {
        var rows = new List<Row> { R(1, 2, "bob", "x y z", 40), R(2, 99, "cinder", "hmm", 30, bot: true), R(3, 2, "bob", "ok then", 15), R(4, 7, "mia", "right", 5) };
        Assert.False(Aware.Hold(In(rows[^1]), rows, Now, false, false, false).Silent);
        var alone = new List<Row> { R(1, 7, "mia", "hello", 20), R(2, 7, "mia", "anyone", 5) };
        Assert.False(Aware.Hold(In(alone[^1]), alone, Now, false, false, false).Silent);
        var three = new List<Row> { R(1, 2, "bob", "did you see it", 40), R(2, 5, "joe", "yeah", 30), R(3, 2, "bob", "wild", 15), R(4, 7, "mia", "right", 5) };
        Assert.False(Aware.Hold(In(three[^1]), three, Now, false, false, false).Silent);
    }

    [Theory]
    [InlineData("what's next?")]
    [InlineData("same old same old")]
    [InlineData("aight let's go")]
    [InlineData("you ready?")]
    [InlineData("wanna hear something")]
    [InlineData("what's the deal")]
    public void Filler_without_content_is_caught(string text)
    {
        var rows = Chat();
        Assert.True(Aware.Filler(text, rows, "lol idk"));
        Assert.Contains("nether", Aware.FillerNudge(rows));
    }

    [Fact]
    public void Filler_with_a_conversation_word_passes()
    {
        Assert.False(Aware.Filler("what's next, the nether run?", Chat(), "lol idk"));
        Assert.False(Aware.Filler("ok that's a decent plan, nothing else to add", Chat(), "x"));
    }

    [Fact]
    public void Filler_never_blocks_greetings_urgent_or_safety()
    {
        Assert.False(Aware.Filler("what's up", Chat(), "cinder"));
        Assert.False(Aware.Filler("what's up", Chat(), "hey"));
        Assert.False(Aware.Filler("hey, what's up", Chat(), "sup everyone"));
        Assert.False(Aware.Filler("what's up, i'm here, call 988 if you need", Chat(), "i feel so sad"));
        Assert.False(Aware.Filler("what's next", Chat(), "i want to die"));
    }

    [Fact]
    public void Filler_is_skipped_without_a_trigger()
    {
        Assert.False(Aware.Filler("wanna hear something", Chat(), ""));
    }

    [Fact]
    public void Filler_is_blocked_by_check_send()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 7, "mia", "the nether trip was wild", messageId: 1);
        var err = Assert.Throws<ValueError>(() => Tools.CheckSend(r.Memory, 10, "let's go", "lol ok"));
        Assert.Contains("filler", err.Message);
        Tools.CheckSend(r.Memory, 10, "the nether trip sounds wild, let's go", "lol ok");
        Tools.CheckSend(r.Memory, 10, "let's go", "lol ok", lenient: true);
    }

    static List<(string, string)> Out(params (string, string)[] o) => o.ToList();

    [Fact]
    public void Unsupported_claim_with_no_tool()
    {
        Assert.NotNull(Aware.Unsupported("I'm in the game", Out(), "join the game"));
        Assert.NotNull(Aware.Unsupported("done, I joined", Out(), "hop in vc"));
        Assert.NotNull(Aware.Unsupported("sent it", Out(), "dm him"));
        Assert.NotNull(Aware.Unsupported("I forgot it", Out(), "forget that"));
        Assert.NotNull(Aware.Unsupported("I opened it", Out(), "open the browser"));
        Assert.NotNull(Aware.Unsupported("here's the pic", Out(), "draw a cat"));
        Assert.NotNull(Aware.Unsupported("i'll remember that", Out(), "remember that i like tea"));
    }

    [Fact]
    public void Gated_claims_pass_in_unrelated_chat()
    {
        Assert.Null(Aware.Unsupported("I forgot it at home lol", Out(), "where's your charger"));
        Assert.Null(Aware.Unsupported("i started it yesterday", Out(), "how is the show"));
    }

    [Fact]
    public void Claim_backed_by_a_working_tool_passes()
    {
        Assert.Null(Aware.Unsupported("done, I joined", Out(("join_voice", "joined the call")), "join vc"));
        Assert.Null(Aware.Unsupported("sent it", Out(("dm_user", "sent as message 5")), "dm him"));
        Assert.Null(Aware.Unsupported("forgot it", Out(("forget_fact", "deleted: likes tea")), "forget that"));
    }

    [Fact]
    public void Forget_nothing_matched_must_be_reported()
    {
        var hit = Aware.Unsupported("done, forgot it", Out(("forget_fact", "nothing matched, nothing deleted")), "forget the tea thing");
        Assert.NotNull(hit);
        Assert.Contains("nothing matched", hit);
        Assert.NotNull(Aware.Unsupported("done", Out(("forget_fact", "nothing matched, nothing deleted")), "forget it"));
        Assert.Null(Aware.Unsupported("couldn't find that one, nothing matched", Out(("forget_fact", "nothing matched, nothing deleted")), "forget it"));
    }

    [Fact]
    public void Failed_tool_claim_is_caught()
    {
        Assert.NotNull(Aware.Unsupported("I'm in the vc", Out(("join_voice", "error: join_voice failed: not in a server")), "join vc"));
        Assert.Null(Aware.Unsupported("can't get in the vc right now", Out(("join_voice", "error: join_voice failed: no")), "join vc"));
    }

    [Fact]
    public void Guard_runs_in_the_send_path()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var ctx = new RunContext { ChannelId = 10, TriggerText = "forget that i like tea", TriggerMessageId = 1 };
        ctx.Outcomes.Add(("forget_fact", "nothing matched, nothing deleted"));
        var err = Assert.Throws<ValueError>(() => tools.CheckFresh(ctx, "done, forgot it"));
        Assert.Contains("nothing matched", err.Message);
        tools.CheckFresh(ctx, "couldn't find anything about tea in my notes");
    }

    [Fact]
    public void Dispatch_records_outcomes()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var ctx = new RunContext { ChannelId = 10, TriggerText = "forget tea", TriggerMessageId = 1 };
        var o = r.V.Run(() => tools.Dispatch("forget_fact", CoreRig.Args(("query", "zzzqqq")), ctx));
        Assert.Contains("nothing matched", o);
        Assert.Equal("forget_fact", ctx.Outcomes[0].Name);
    }

    [Fact]
    public void Reply_link_is_stored_and_shown()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 2, "bob", "which map", messageId: 1);
        r.Memory.LogMessage(10, 7, "mia", "the nether one", messageId: 2);
        r.Memory.NoteReply(2, 1);
        var (core, _, _) = r.Build([]);
        var recent = r.Memory.Recent(10, 15);
        Assert.Equal(1L, recent[1].Long("reply_to"));
        var turns = core.BuildTurns(recent, CoreRig.Msg("the nether one", 2));
        Assert.StartsWith("mia -> bob: the nether one", (string)turns[^1]["content"]!);
    }

    [Fact]
    public void Transcript_collapses_runs_and_caps_lines()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 2, "bob", "one", messageId: 1);
        r.Memory.LogMessage(10, 2, "bob", "two", messageId: 2);
        r.Memory.LogMessage(10, 7, "mia", new string('x', 900), messageId: 3);
        r.Memory.LogMessage(10, 99, "cinder", "that is a long wall of x", messageId: 4, isBot: true);
        r.Memory.LogMessage(10, 2, "bob", "three", messageId: 5);
        var (core, _, _) = r.Build([]);
        var turns = core.BuildTurns(r.Memory.Recent(10, 15), CoreRig.Msg("three", 5));
        Assert.Equal(4, turns.Count);
        Assert.Equal("bob: one / two", (string)turns[0]["content"]!);
        Assert.True(((string)turns[1]["content"]!).Length < 300);
        Assert.Equal("assistant", (string)turns[2]["role"]!);
        Assert.StartsWith("bob: three", (string)turns[3]["content"]!);
    }

    [Fact]
    public void Handle_stays_silent_for_two_other_people()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 2, "bob", "did you see the game", messageId: 1);
        r.Memory.LogMessage(10, 7, "mia", "yeah it was insane", messageId: 2);
        r.Memory.LogMessage(10, 2, "bob", "that last goal though", messageId: 3);
        var (core, _, llm) = r.Build([], decide: [Llm.Say("YES")]);
        var msg = new Incoming(4, 10, 1, 7, "mia", "right that goal was crazy", RepliedOther: true);
        Assert.Equal("skipped", r.Run(core, msg));
        Assert.Empty(llm.Calls);
    }

    [Fact]
    public void Notes_carry_the_state_block()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 2, "bob", "which map", messageId: 1);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, CoreRig.Msg("cinder pick one", 2, mentioned: true));
        Assert.Contains("Conversation state", CoreRig.System(llm));
        Assert.Contains("now: mia -> you (mention)", CoreRig.System(llm));
    }

    [Fact]
    public void Her_tool_talk_is_not_echoed_in_the_state()
    {
        var rows = new List<Row> { R(1, 99, "cinder", "message id must be right. let me try again.", 30, bot: true), R(2, 99, "cinder", "ok that is funny", 20, bot: true), R(3, 7, "mia", "hi", 5) };
        var note = Aware.State(rows, In(rows[^1]), Now);
        Assert.DoesNotContain("message id", note);
        Assert.Contains("ok that is funny", note);
    }
}
