using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class ContextTests
{
    static Row R(long id, string text, string who = "mia", long author = 7, bool bot = false) => new()
    {
        ["id"] = id,
        ["message_id"] = id,
        ["author_id"] = bot ? 99L : author,
        ["author_name"] = who,
        ["text"] = text,
        ["is_bot"] = bot ? 1L : 0L,
        ["ts"] = 1000.0 + id,
    };

    static void Seed(Memory m, long channel, params long[] ids)
    {
        foreach (var id in ids) m.LogMessage(channel, 7, "mia", "line " + id, messageId: id);
    }

    static string Wire(FakeLLM llm, int call = 0) => string.Join("\n", llm.Calls[call].Messages.Select(x => (string)x["content"]!));

    static string Say(CoreRig r, FakeLLM llm, CinderCore core, string text, long id)
    {
        r.Run(core, CoreRig.Msg(text, id: id, mentioned: true));
        return Wire(llm, llm.Calls.Count - 1);
    }

    [Fact]
    public void Marks_persist_and_stay_in_their_channel()
    {
        var path = Path.Combine(Path.GetTempPath(), "ctx-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var m = new Memory(path))
            {
                Seed(m, 10, 1, 2);
                Seed(m, 11, 3);
                var done = m.Marks.Mark(10, [1, 3], "drop");
                Assert.Equal((1, 1, 0, 0), done);
            }
            using var again = new Memory(path);
            Assert.Single(again.Marks.Dropped(10));
            Assert.Empty(again.Marks.Dropped(11));
            Assert.Equal((0L, 1L), again.Marks.Counts());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Table_is_not_created_until_something_is_marked()
    {
        using var m = new Memory(":memory:");
        Assert.Empty(m.Marks.Dropped(10));
        Assert.Equal("", m.Marks.PinBlock(10));
        Assert.Null(m.Sql.Scalar("SELECT 1 FROM sqlite_master WHERE name='context_marks'"));
    }

    [Fact]
    public void Dropped_messages_leave_the_prompt_but_not_storage()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("hm"), Llm.Say("hm")]);
        r.Memory.LogMessage(10, 8, "joe", "buy cheap watches now", messageId: 50);
        r.Memory.LogMessage(10, 8, "joe", "the map is hard", messageId: 51);
        Assert.Contains("buy cheap watches now", Say(r, llm, core, "hey cinder", 60));
        r.Memory.Marks.Mark(10, [50], "drop");
        var text = Say(r, llm, core, "hey cinder again", 61);
        Assert.DoesNotContain("buy cheap watches now", text);
        Assert.Contains("the map is hard", text);
        Assert.Contains(r.Memory.Recent(10, 50), x => x.Str("text") == "buy cheap watches now");
    }

    [Fact]
    public void Trigger_and_reply_target_are_never_dropped()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([]);
        r.Memory.LogMessage(10, 8, "joe", "old thing", messageId: 50);
        r.Memory.LogMessage(10, 7, "mia", "hey", messageId: 60);
        r.Memory.Marks.Mark(10, [50, 60], "drop");
        var rows = core.Unmarked(r.Memory.Recent(10, 20), CoreRig.Msg("hey", id: 60) with { ReplyToId = 50 });
        Assert.Equal(2, rows.Count);
        Assert.Empty(core.Unmarked(r.Memory.Recent(10, 20), CoreRig.Msg("x", id: 99)));
    }

    [Fact]
    public void Keep_pins_with_a_cap_and_expires()
    {
        var r = new CoreRig();
        Seed(r.Memory, 10, Enumerable.Range(1, 10).Select(i => (long)i).ToArray());
        var clock = r.V.Clock;
        for (var i = 1L; i <= 9; i++)
        {
            clock.Advance(10);
            r.Memory.Marks.Mark(10, [i], "keep");
        }
        var pins = r.Memory.Marks.PinIds(10);
        Assert.Equal(8, pins.Count);
        Assert.DoesNotContain(1L, pins);
        Assert.Contains("[9] mia: line 9", r.Memory.Marks.PinBlock(10));
        r.Memory.Marks.Mark(10, [5], "drop");
        Assert.DoesNotContain(5L, r.Memory.Marks.PinIds(10));
        clock.Advance(ContextMarks.PinSeconds + 1);
        Assert.Empty(r.Memory.Marks.Pins(10));
    }

    [Fact]
    public void Pin_lines_are_flattened_and_capped()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 7, "mia", "a\nb\n" + new string('x', 600), messageId: 5);
        r.Memory.Marks.Mark(10, [5], "keep");
        var line = r.Memory.Marks.PinBlock(10).Split('\n')[1];
        Assert.DoesNotContain('\n', line);
        Assert.True(line.Length < ContextMarks.PinLine + 30);
    }

    [Fact]
    public void Pins_show_up_in_notes_before_the_chat()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("ok")]);
        r.Memory.LogMessage(10, 8, "joe", "locker code is 4411", messageId: 50);
        r.Memory.Marks.Mark(10, [50], "keep");
        r.Run(core, CoreRig.Msg("hey cinder", id: 60, mentioned: true));
        var sys = CoreRig.System(llm);
        Assert.Contains(ContextMarks.PinHead + "\n[50] joe: locker code is 4411", sys);
    }

    [Fact]
    public void Tool_results_are_honest_and_scoped_to_the_channel()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        Seed(r.Memory, 10, 1, 2);
        Seed(r.Memory, 11, 3);
        var ctx = new RunContext { ChannelId = 10, TriggerMessageId = 2 };
        Assert.Equal("kept 1, 1 id wasn't in this channel", tools.Curate(ctx, new List<object?> { 1L, 3L }, "keep"));
        Assert.Equal("dropped 0, 1 id wasn't in this channel", tools.Curate(ctx, "3", "drop"));
        Assert.Equal("dropped 0, left the message you're answering alone", tools.Curate(ctx, 2L, "drop"));
        Assert.Equal("dropped 1", tools.Curate(ctx, "[1]", "drop"));
        Assert.Contains("no message ids", tools.Curate(ctx, null, "drop"));
        Assert.Empty(r.Memory.Marks.Dropped(11));
    }

    [Fact]
    public async Task Tools_run_through_dispatch()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        Seed(r.Memory, 10, 1, 2, 3);
        var ctx = new RunContext { ChannelId = 10, TriggerMessageId = 3, ContextPressure = true };
        var args = new JsonObject { ["ids"] = new JsonArray(1, 2) };
        Assert.Equal("dropped 2", await tools.Dispatch("drop_messages", args, ctx));
        Assert.Equal(2, r.Memory.Marks.Dropped(10).Count);
    }

    [Fact]
    public void Tools_are_offered_only_when_relevant()
    {
        string[] names(JsonArray a) => a.Select(s => (string)s!["function"]!["name"]!).ToArray();
        Assert.DoesNotContain("keep_messages", names(Tools.Offered("hey cinder how are you")));
        Assert.DoesNotContain("drop_messages", names(Tools.Offered("cinder keep in mind i work nights now")));
        Assert.DoesNotContain("keep_messages", names(Tools.Offered("remember my birthday")));
        Assert.Contains("keep_messages", names(Tools.Offered("cinder pin that message")));
        Assert.Contains("drop_messages", names(Tools.Offered("forget this message please")));
        Assert.Contains("drop_messages", names(Tools.Offered("you're using a lot of context")));
        Assert.Contains("drop_messages", names(Tools.WithCurate(Tools.Offered("hey cinder"))));
        Assert.Contains("keep_messages", names(Tools.Offered("")));
    }

    static ContextBudget Small(int tokens) => new(tokens, s => s.Length);

    [Fact]
    public void Trim_goes_dupes_then_tiny_then_digest_and_protects_the_important()
    {
        var rows = new List<Row>
        {
            R(1, "the ice map was great fun", "mia"),
            R(2, "spam spam spam", "bob", 8),
            R(3, "spam spam spam", "bob", 8),
            R(4, "k", "joe", 9),
            R(5, "we should plan the map night", "mia"),
            R(6, "pinned old fact about the party", "joe", 9),
            R(7, "reply target text here", "bob", 8),
            R(8, "later one", "mia"),
            R(9, "later two", "mia"),
            R(10, "later three", "mia"),
            R(11, "later four", "mia"),
            R(12, "later five", "mia"),
            R(13, "trigger message", "mia"),
        };
        var protect = new HashSet<long> { 6, 7, 13 };
        var b = Small(1000);
        var all = rows.Sum(x => x.Str("text").Length + 6);

        var first = b.Trim(rows, protect, (int)(700 - all + 12));
        Assert.DoesNotContain(first.Rows, x => x.Long("id") == 2);
        Assert.Contains(first.Rows, x => x.Long("id") == 3);
        Assert.Equal("", first.Digest);

        var second = b.Trim(rows, protect, (int)(700 - all + 25));
        Assert.DoesNotContain(second.Rows, x => x.Long("id") == 4);
        Assert.Equal("", second.Digest);

        var third = b.Trim(rows, protect, 650);
        Assert.NotEqual("", third.Digest);
        Assert.Contains("earlier messages", third.Digest);
        Assert.Contains("not shown", third.Digest);
        var left = third.Rows.Select(x => x.Long("id")).ToHashSet();
        Assert.Contains(6L, left);
        Assert.Contains(7L, left);
        Assert.Contains(13L, left);
        Assert.True(Enumerable.Range(8, 6).All(i => left.Contains(i)));
    }

    [Fact]
    public void Trim_does_nothing_when_nothing_can_go()
    {
        var rows = Enumerable.Range(1, 5).Select(i => R(i, "some text " + i)).ToList();
        var cut = Small(10).Trim(rows, new HashSet<long>(), 500);
        Assert.Equal(5, cut.Rows.Count);
        Assert.Equal("", cut.Digest);
    }

    [Fact]
    public void Every_turn_carries_the_context_line_and_no_hint_when_roomy()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("hi")]);
        core.Budget = new ContextBudget(8192, s => s.Length / 4);
        r.Memory.LogMessage(10, 8, "joe", "some chat", messageId: 50);
        r.Run(core, CoreRig.Msg("hey cinder", id: 60, mentioned: true));
        var sys = CoreRig.System(llm);
        Assert.Matches(@"context: ~\d+ of 8192 tokens used \(\d+%\), limit 8192", sys);
        Assert.DoesNotContain("drop_messages", sys);
        Assert.DoesNotContain(llm.Calls[0].Tools!, t => (string)t!["function"]!["name"]! == "drop_messages");
        Assert.DoesNotContain("[50]", string.Join("\n", llm.Calls[0].Messages.Skip(1).Select(m => (string)m["content"]!)));
    }

    [Fact]
    public void Roomy_prompt_is_unchanged_apart_from_the_line()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([]);
        var msg = CoreRig.Msg("hey cinder", id: 60, mentioned: true);
        for (var i = 1; i <= 6; i++) r.Memory.LogMessage(10, 8, "joe", "chat line number " + i, messageId: i);
        var recent = r.Memory.Recent(10, 20);
        var turns = core.BuildTurns(recent, msg);
        var (fitted, notes) = core.FitContext(msg, recent, turns, "base notes", false, new RunContext());
        Assert.Same(turns, fitted);
        Assert.StartsWith("base notes\n\ncontext: ~", notes);
    }

    [Fact]
    public void Pressure_trims_adds_the_hint_tags_ids_and_offers_the_tools()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("ok")]);
        core.Budget = new ContextBudget(1500, s => s.Length / 3);
        for (var i = 1; i <= 12; i++) r.Memory.LogMessage(10, 8, i % 2 == 0 ? "joe" : "bob", "message number " + i + " about the map " + new string('z', 120), messageId: i);
        r.Memory.LogMessage(10, 8, "joe", "message number 13 about the map", messageId: 13);
        r.Run(core, CoreRig.Msg("hey cinder", id: 60, mentioned: true));
        var call = llm.Calls[0];
        var sys = CoreRig.System(llm);
        Assert.Contains("your context is about", sys);
        Assert.Contains("drop_messages the junk or keep_messages what matters", sys);
        var chat = string.Join("\n", call.Messages.Skip(1).Select(m => (string)m["content"]!));
        Assert.Contains("earlier messages", chat);
        Assert.Contains("not shown", chat);
        Assert.Contains("[13]", chat);
        Assert.Contains("hey cinder", chat);
        Assert.Contains(call.Tools!, t => (string)t!["function"]!["name"]! == "keep_messages");
        Assert.True(r.Memory.Recent(10, 50).Count >= 13);
    }

    [Fact]
    public void Pins_survive_trimming()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("ok")]);
        core.Budget = new ContextBudget(1500, s => s.Length / 3);
        for (var i = 1; i <= 12; i++) r.Memory.LogMessage(10, 8, "joe", "message number " + i + " " + new string('z', 120), messageId: i);
        r.Memory.Marks.Mark(10, [2], "keep");
        r.Run(core, CoreRig.Msg("hey cinder", id: 60, mentioned: true));
        var all = string.Join("\n", llm.Calls[0].Messages.Select(m => (string)m["content"]!));
        Assert.Contains("[2] joe: message number 2", all);
    }

    [Fact]
    public void Config_reads_the_budget_from_the_environment()
    {
        var env = new Dictionary<string, string> { ["CONTEXT_TOKENS"] = "4096" };
        Assert.Equal(4096, Config.Load("/nonexistent/x.env", env).ContextTokens);
        Assert.Equal(8192, Config.Load("/nonexistent/x.env", new Dictionary<string, string>()).ContextTokens);
        Assert.Equal(8192, Config.Load("/nonexistent/x.env", new Dictionary<string, string> { ["CONTEXT_TOKENS"] = "12" }).ContextTokens);
    }
}
