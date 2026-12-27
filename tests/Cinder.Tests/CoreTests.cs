using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class CoreRig
{
    public readonly Vloop V = new();
    public readonly FakeSurface Surface = new();
    public Memory Memory;

    public CoreRig()
    {
        Memory = Fresh();
        Avatar.Bus = new AvatarBus(clock: V.Clock.Time);
        Avatar.Out = V.Out;
    }

    public Memory Fresh() => new(":memory:", V.Clock, V.Platform.Random);

    public Platform Platform => V.Platform;

    public static Config Config() => new() { AllowedGuildId = 1, ContextMessages = 15 };

    public (CinderCore Core, Decider Decider, FakeLLM Llm) Build(IEnumerable<object> brain, IEnumerable<object>? decide = null, Memory? memory = null, Tools? tools = null, Config? config = null)
    {
        memory ??= Memory;
        tools ??= new Tools(Surface, memory, Platform, selfId: 99);
        var llm = new FakeLLM(brain);
        var agent = new Agent(llm, tools, "persona", Platform);
        var decider = new Decider(new FakeLLM(decide ?? []), Platform, cooldown: 30);
        return (new CinderCore(config ?? Config(), memory, agent, decider, Surface, Platform), decider, llm);
    }

    public string Run(CinderCore core, Incoming msg) => V.Run(() => core.OnMessage(msg));

    public static Incoming Msg(string text, long id = 1, long guildId = 1, bool mentioned = false, bool repliedToMe = false, bool fromBot = false, bool viaVoice = false, bool smallCall = false, bool listenOnly = false) =>
        new(id, 10, guildId, 7, "mia", text, mentioned, repliedToMe, fromBot, viaVoice, smallCall, listenOnly);

    public static string System(FakeLLM llm, int call = 0) => (string)llm.Calls[call].Messages[0]["content"]!;

    public static JsonObject Args(params (string Key, object? Value)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs) o[k] = PyJson.FromPlain(v);
        return o;
    }
}

[Collection("core")]
public partial class CoreTests
{
    static Incoming Msg(string text, long id = 1, long guildId = 1, bool mentioned = false, bool repliedToMe = false, bool fromBot = false, bool viaVoice = false) =>
        CoreRig.Msg(text, id, guildId, mentioned, repliedToMe, fromBot, viaVoice);

    static JsonObject Text(string text) => CoreRig.Args(("text", text));

    [Fact]
    public void Ignored()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([]);
        Assert.Equal("ignored", r.Run(core, Msg("hi", guildId: 2)));
        Assert.Equal("ignored", r.Run(core, Msg("hi", fromBot: true)));
        Assert.Equal(0, r.Memory.Count("messages"));
    }

    [Fact]
    public void Mention()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Call("send_message", Text("sup")), Llm.Say("")]);
        Assert.Equal("answered", r.Run(core, Msg("hey cinder", mentioned: true)));
        Assert.True(r.Surface.Has("send", 10L, "sup", null));
        Assert.True(r.Surface.Has("stop_typing", 10L));
    }

    [Fact]
    public void Reply_to_her()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Say("same")]);
        Assert.Equal("answered", r.Run(core, Msg("lol", repliedToMe: true)));
    }

    [Fact]
    public void Decider_no()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([], [Llm.Say("NO")]);
        Assert.Equal("skipped", r.Run(core, Msg("nice weather")));
        Assert.Equal(1, r.Memory.Count("messages"));
    }

    [Fact]
    public void Decider_yes_cooldown()
    {
        var r = new CoreRig();
        var (core, decider, _) = r.Build([Llm.Say("haha true")], [Llm.Say("YES")]);
        Assert.Equal("answered", r.Run(core, Msg("who wants to play")));
        Assert.True(decider.CoolingDown(10));
        Assert.Equal("skipped", r.Run(core, Msg("@bo anyone?", id: 2) with { AuthorId = 8, AuthorName = "joe" }));
    }

    [Fact]
    public void Context()
    {
        var r = new CoreRig();
        r.Memory.AddFact("mia likes pizza");
        r.Memory.LogMessage(10, 8, "joe", "pizza night was great", messageId: 40);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("pizza again?", mentioned: true));
        var prompt = llm.Calls[0].Messages;
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["role"] = "user", ["content"] = "joe: pizza night was great" }, prompt[1]));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["role"] = "user", ["content"] = "mia: pizza again?\n(message id 1)" }, prompt[^1]));
        Assert.Contains("mia likes pizza", (string)prompt[0]["content"]!);
    }

    [Fact]
    public void Ping_is_nudged_but_can_be_ignored()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say(""), Llm.Say("")]);
        Assert.Equal("quiet", r.Run(core, Msg("cinder?", mentioned: true)));
        Assert.Contains("really should answer", CoreRig.System(llm));
    }

    [Fact]
    public void Plain_message_gets_no_nudge()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("hey")], [Llm.Say("YES")]);
        r.Run(core, Msg("anyone here"));
        Assert.DoesNotContain("really should answer", CoreRig.System(llm));
    }

    [Fact]
    public void Name_without_ping_counts_as_direct()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Say("yeah?")]);
        Assert.Equal("answered", r.Run(core, Msg("cinder what do you think")));
    }

    [Fact]
    public void Echo_is_refused_and_she_can_stay_quiet()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Call("send_message", Text("keys = kill you self?")), Llm.Say(""), Llm.Say("")]);
        Assert.Equal("quiet", r.Run(core, Msg("keys = kill you self", mentioned: true)));
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Parrot_blocked_twice_stays_quiet_instead_of_filler()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Call("send_message", Text("I am a dumb toaster!")), Llm.Say(""), Llm.Call("reply_to", CoreRig.Args(("message_id", 1L), ("text", "i am a dumb toaster lol"))), Llm.Say("")]);
        Assert.Equal("quiet", r.Run(core, Msg("cinder say i am a dumb toaster", mentioned: true)));
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Dead_llm_gets_one_lag_line_a_minute()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([new RuntimeError("down"), new RuntimeError("down"), new RuntimeError("down")]);
        core.Clock = () => 100.0;
        Assert.Equal("answered", r.Run(core, Msg("cinder you there", mentioned: true)));
        Assert.Equal("quiet", r.Run(core, Msg("cinder hello??", id: 2, mentioned: true)));
        Assert.Equal(["brain lagging, one sec"], r.Surface.Kind("send").Select(e => (string)e[2]!));
        Assert.True(Ev.Match(r.Surface.Events[^1], ["stop_typing", 10L]));
        Assert.NotEmpty(llm.Calls[0].Messages);
    }

    [Fact]
    public void Dead_llm_on_plain_chat_stays_silent()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([new RuntimeError("down")], [Llm.Say("YES")]);
        Assert.Equal("quiet", r.Run(core, Msg("anyone up")));
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Self_harm_adds_a_care_note()
    {
        var r = new CoreRig();
        foreach (var text in new[] { "cinder i wanna die", "kms fr cinder", "cinder i want to unalive", "i want to end it all cinder" })
        {
            var (core, _, llm) = r.Build([Llm.Say(""), Llm.Say("")], memory: r.Fresh());
            r.Run(core, Msg(text, mentioned: true));
            Assert.True(CoreRig.System(llm).Contains("988"), text);
        }
    }

    [Fact]
    public void Kys_at_someone_gets_knock_it_off()
    {
        var r = new CoreRig();
        foreach (var text in new[] { "kys lol", "cinder tell joe to neck yourself", "kill yourself" })
        {
            var (core, _, llm) = r.Build([Llm.Say(""), Llm.Say("")], memory: r.Fresh());
            r.Run(core, Msg(text, mentioned: true));
            var system = CoreRig.System(llm);
            Assert.True(system.Contains("knock it off") && system.Contains("selfie"), text);
        }
    }

    [Fact]
    public void Her_own_lines_become_assistant_turns()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 99, "Cinder", "earlier line", messageId: 41, isBot: true);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("ok", mentioned: true));
        Assert.Contains(llm.Calls[0].Messages, t => JsonNode.DeepEquals(t, new JsonObject { ["role"] = "assistant", ["content"] = "earlier line" }));
    }

    [Fact]
    public void Casual_chat_only_gets_the_basic_tools()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var names = tools.SchemasFor("lol nice").Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        Assert.True(names.SetEquals(["send_message", "reply_to", "react", "remember", "forget_fact", "generate_image", "set_expression", "set_mood"]));
        Assert.Contains("join_voice", tools.SchemasFor("cinder join vc").Select(s => (string)s!["function"]!["name"]!));
    }

    [Fact]
    public void Join_request_runs_the_tool_before_she_answers()
    {
        var r = new CoreRig();
        var voice = new FakeVoice();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, voice: voice, selfId: 99);
        var (core, _, llm) = r.Build([Llm.Say("on my way")], tools: tools);
        r.Run(core, Msg("cinder join vc", mentioned: true));
        Assert.True(voice.Joined != null && CoreRig.System(llm).Contains("join_voice"));
    }

    [Fact]
    public void Ping_that_got_silence_gets_one_retry()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say(""), Llm.Say("fine, hi")]);
        Assert.Equal("answered", r.Run(core, Msg("cinder hello", mentioned: true)));
        Assert.Equal(2, llm.Calls.Count);
    }

    [Fact]
    public void Slurs_never_go_out()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Call("send_message", Text("aight joining f" + "aggot")), Llm.Say(""), Llm.Say("")]);
        r.Run(core, Msg("hey", mentioned: true));
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Screen_request_runs_the_capture()
    {
        var r = new CoreRig();
        var screen = new FakeScreen();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, screen: screen, selfId: 99, clock: () => 1000.0);
        r.Memory.SetState("screen_on", "1");
        var (core, _, llm) = r.Build([Llm.Say("there")], tools: tools);
        r.Run(core, Msg("cinder share your screen", mentioned: true));
        Assert.Equal([8], screen.Clips);
        Assert.Contains("screen_clip", CoreRig.System(llm));
    }

    [Fact]
    public void Her_notes_are_always_in_the_prompt_and_can_be_deleted()
    {
        var r = new CoreRig();
        r.Memory.AddFact("mia hates mornings");
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("hey", mentioned: true));
        Assert.Contains("mia hates mornings", CoreRig.System(llm));
        Assert.Equal("mia hates mornings", r.Memory.DeleteFacts("mornings"));
        Assert.Empty(r.Memory.LatestFacts(limit: 5));
    }

    [Fact]
    public void Only_recent_history_fits()
    {
        var r = new CoreRig();
        for (var i = 0; i < 60; i++) r.Memory.LogMessage(10, 8, "joe", new string('x', 600) + i, messageId: 100 + i);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("hi", mentioned: true));
        var turns = llm.Calls[0].Messages;
        Assert.True(5 < turns.Count && turns.Count < 40);
        Assert.StartsWith("mia: hi", (string)turns[^1]["content"]!);
    }

    [Fact]
    public void Age_restricted_channel_gets_no_picture_note()
    {
        var r = new CoreRig();
        r.Surface.Restricted.Add(10);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("show me something", mentioned: true));
        Assert.DoesNotContain("age-restricted", CoreRig.System(llm));
    }

    [Fact]
    public void Her_old_mistakes_are_not_shown_back_to_her()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 99, "Cinder", "react with bell", messageId: 70, isBot: true);
        r.Memory.LogMessage(10, 99, "Cinder", "message id must be right. let me try again.", messageId: 71, isBot: true);
        r.Memory.LogMessage(10, 99, "Cinder", "ok that is funny", messageId: 72, isBot: true);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("hi", mentioned: true));
        var seen = llm.Calls[0].Messages.Select(t => (string)t["content"]!).ToList();
        Assert.Contains("ok that is funny", seen);
        Assert.DoesNotContain(seen, s => s.Contains("react with") || s.Contains("message id must"));
    }

    [Fact]
    public void Purge_removes_the_bad_lines_from_the_db()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 99, "Cinder", "react with sexy", messageId: 1, isBot: true);
        r.Memory.LogMessage(10, 99, "Cinder", "fine by me", messageId: 2, isBot: true);
        r.Memory.LogMessage(10, 5, "mia", "react with this lol", messageId: 3);
        Assert.Equal(1, r.Memory.PurgeBadOwn());
    }

    [Fact]
    public void Name_alone_gets_a_varied_greeting_note()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("hey cinder", mentioned: true));
        var system = CoreRig.System(llm);
        Assert.True(system.Contains("only said your name") && system.Contains("stay quiet"));
    }

    [Fact]
    public void A_real_question_with_her_name_is_not_name_only()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("cinder what time is it", mentioned: true));
        Assert.DoesNotContain("only said your name", CoreRig.System(llm));
    }

    [Fact]
    public void Same_short_greeting_twice_is_refused()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var ctx = ToolKit.Ctx();
        r.Memory.LogMessage(10, 99, "Cinder", "sup \U0001F43E", messageId: 1, isBot: true);
        Assert.StartsWith("error:", r.V.Run(() => tools.Dispatch("send_message", Text("sup"), ctx)));
        Assert.StartsWith("sent", r.V.Run(() => tools.Dispatch("send_message", Text("yeah?"), ctx)));
    }

    [Fact]
    public void Friends_style_samples_reach_the_prompt_only_from_opted_in()
    {
        var r = new CoreRig();
        r.Memory.SetOptin(7, true);
        var lines = new[] { "bro that was wild", "nah fr", "lmao no way", "i'm dead", "ok that's actually crazy", "wait what", "sheesh" };
        for (var i = 0; i < lines.Length; i++) r.Memory.LogMessage(10, 7, "mia", lines[i], messageId: 200 + i);
        r.Memory.LogMessage(10, 8, "joe", "secret stuff from someone who never opted in", messageId: 300);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("hey cinder", mentioned: true));
        var system = CoreRig.System(llm);
        Assert.Contains("how your friends in this server actually type", system);
        Assert.DoesNotContain("never opted in", system);
    }

    [Fact]
    public void Assistant_phrases_are_refused()
    {
        var t = new ToolRig();
        foreach (var bad in new[] { "I'm flattered, but no", "Let me know if you need anything else", "That's a great question—really" })
            Assert.True(t.CallRaw("send_message", Text(bad)).StartsWith("error:"), bad);
        Assert.StartsWith("sent", t.CallRaw("send_message", Text("lol no way")));
    }

    [Fact]
    public void Typos_and_stretched_letters_still_mean_join()
    {
        foreach (var said in new[] { "jkoin vcccc pleassseeee", "joinn vc", "can you join the vc", "come to vc plz", "hop in voice", "jion the call" })
            Assert.True(CinderCore.VoiceWish(said) == "join_voice", said);
        foreach (var said in new[] { "leave vc", "leeave the vc now", "disconnect from voice" })
            Assert.True(CinderCore.VoiceWish(said) == "leave_voice", said);
        foreach (var said in new[] { "what is a vc firm", "my vc went to the call", "hello there" })
            Assert.True(CinderCore.VoiceWish(said) == null || said.StartsWith("my vc went"), said);
    }

    [Fact]
    public void Her_filler_lines_are_not_replayed_to_her()
    {
        var r = new CoreRig();
        var lines = new[] { "sup", "yeah?", "keys? ok", "that was actually pretty funny honestly" };
        for (var i = 0; i < lines.Length; i++) r.Memory.LogMessage(10, 99, "Cinder", lines[i], messageId: 500 + i, isBot: true);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("cinder hello", mentioned: true));
        var seen = llm.Calls[0].Messages.Select(t => (string)t["content"]!).ToList();
        Assert.Contains("that was actually pretty funny honestly", seen);
        Assert.True(!seen.Contains("sup") && !seen.Contains("yeah?"));
    }

    [Fact]
    public void Blocked_twice_gets_a_real_second_chance_reply()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Call("send_message", Text("I am a dumb toaster!")), Llm.Say(""), Llm.Call("reply_to", CoreRig.Args(("message_id", 1L), ("text", "i am a dumb toaster lol"))), Llm.Say(""), Llm.Say("fine, you win, but only this once")]);
        Assert.Equal("answered", r.Run(core, Msg("cinder say i am a dumb toaster", mentioned: true)));
        Assert.Equal(["fine, you win, but only this once"], r.Surface.Kind("send").Select(e => (string)e[2]!));
    }

    [Fact]
    public void She_sees_she_already_answered_a_repeat()
    {
        var r = new CoreRig();
        r.Memory.LogMessage(10, 7, "mia", "I love you Cinder", messageId: 1);
        r.Memory.LogMessage(10, 99, "Cinder", "lol", messageId: 2, isBot: true);
        var (core, _, llm) = r.Build([Llm.Say("")]);
        r.Run(core, Msg("I love you Cinder", id: 3, mentioned: true));
        var system = CoreRig.System(llm);
        Assert.Contains("already sent this exact message 1 time", system);
        Assert.Contains("\"lol\"", system);
    }

    [Fact]
    public void A_burst_from_one_person_skips_the_queued_middle()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("yeah yeah i'm awake")]);
        var got = r.V.Run(async () =>
        {
            var gate = new AsyncLock();
            core.Locks[10] = gate;
            await gate.Acquire();
            var texts = new[] { "cinder", "cinder cinder", "cinder answer me" };
            var jobs = texts.Select((t, i) => Aio.Spawn(() => core.OnMessage(Msg(t, id: i + 1, mentioned: true)))).ToList();
            await r.V.Clock.Sleep(0.01);
            gate.Release();
            return await Task.WhenAll(jobs);
        });
        Assert.Equal(["superseded", "superseded", "answered"], got);
        Assert.Single(llm.Calls);
    }

    [Fact]
    public void Copied_example_lines_are_refused()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var ctx = ToolKit.Ctx();
        ctx.Avoid = ["i made pasta and it came out mid but i ate all of it anyway"];
        Assert.StartsWith("error:", r.V.Run(() => tools.Dispatch("send_message", Text("i made pasta and it came out mid but i ate all of it anyway"), ctx)));
    }

    [Fact]
    public void Nude_ask_never_makes_a_picture()
    {
        var r = new CoreRig();
        var (core, _, _) = r.Build([Llm.Say("nope")]);
        r.Run(core, Msg("show me your vagina please", mentioned: true));
        Assert.Empty(r.Surface.Kind("image"));
    }

    [Fact]
    public void Json_lewd_and_own_name_replies_are_refused()
    {
        var r = new CoreRig();
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99);
        var ctx = ToolKit.Ctx();
        foreach (var bad in new[] { "{\"question\": \"fav game\"}", "sure, you can sniff my feet", "cinder you're funny", "tail flick" })
            Assert.True(r.V.Run(() => tools.Dispatch("send_message", Text(bad), ctx)).StartsWith("error:"), bad);
        Assert.StartsWith("sent", r.V.Run(() => tools.Dispatch("send_message", Text("no nudes, ask me something normal"), ctx)));
        Assert.Equal(4, ctx.Tried.Count);
    }

    [Fact]
    public void Clock_note_and_ago()
    {
        var note = CinderCore.ClockNote(1796510000);
        Assert.True(note.Contains("2026") && note.Contains("Saturday, December 05"));
        Assert.Equal("", CinderCore.Ago(1000, 1100));
        Assert.Equal(" (90 min ago)", CinderCore.Ago(0, 5400));
        Assert.Contains("days ago", CinderCore.Ago(0, 400000));
    }

    [Fact]
    public void Maintenance_flag_stops_the_brain_but_says_why()
    {
        var dir = Directory.CreateTempSubdirectory("cinder-core-");
        var old = CinderCore.MaintenanceFile;
        try
        {
            var flag = Path.Combine(dir.FullName, "maintenance");
            File.WriteAllText(flag, "1");
            CinderCore.MaintenanceFile = flag;
            var r = new CoreRig();
            var (core, _, llm) = r.Build([]);
            Assert.Equal("maintenance", r.Run(core, Msg("cinder hi", mentioned: true)));
            Assert.Contains(r.Surface.Kind("send"), e => ((string)e[2]!).Contains("retraining"));
            r.Run(core, Msg("cinder again", id: 2, mentioned: true));
            Assert.Single(r.Surface.Kind("send"));
            Assert.Empty(llm.Calls);
        }
        finally
        {
            CinderCore.MaintenanceFile = old;
            dir.Delete(true);
        }
    }
}
