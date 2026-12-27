using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public sealed class WhereTests
{
    readonly CoreRig r = new();

    static Config Make(params string[] lines)
    {
        var env = lines.Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        env["ALLOWED_GUILD_ID"] = "1";
        env["OWNER_ID"] = "1";
        env["CONTEXT_MESSAGES"] = "15";
        return Config.From(env);
    }

    static Incoming Msg(string text, long id = 1, bool mentioned = false, long author = 7, bool voice = false) => new(id, 10, 1, author, "mia", text, mentioned, ViaVoice: voice);

    [Fact]
    public void Modes_follow_the_closest_listed_place()
    {
        var rules = Make("CHANNELS_OFF=5", "CHANNELS_MENTION=10,20", "CHANNELS_SILENT=30", "CHANNELS_CHAT=11", "CHANNELS_DEFAULT=mention").Channels;
        rules.Above = id => id switch { 11 => [10, 5], 12 => [40, 5], _ => [] };
        Assert.Equal(ChannelMode.Chat, rules.Mode(11));
        Assert.Equal(ChannelMode.Off, rules.Mode(12));
        Assert.Equal(ChannelMode.Mention, rules.Mode(10));
        Assert.Equal(ChannelMode.Silent, rules.Mode(30));
        Assert.Equal(ChannelMode.Mention, rules.Mode(99));
        Assert.Equal(ChannelMode.Normal, new ChannelRules().Mode(99));
    }

    [Fact]
    public void Only_shuts_out_everything_else()
    {
        var rules = Make("CHANNELS_ONLY=10,40", "CHANNELS_MENTION=10,50").Channels;
        rules.Above = id => id == 41 ? [40] : [];
        Assert.Equal((ChannelMode.Mention, ChannelMode.Normal, ChannelMode.Off, ChannelMode.Off), (rules.Mode(10), rules.Mode(41), rules.Mode(50), rules.Mode(60)));
    }

    [Fact]
    public void One_channel_in_two_lists_is_a_mistake()
    {
        Assert.Contains("10 is in both CHANNELS_OFF and CHANNELS_CHAT", ChannelRules.Problems(new Dictionary<string, string> { ["CHANNELS_OFF"] = "10", ["CHANNELS_CHAT"] = "10,11" }).Single());
    }

    [Fact]
    public void Off_is_not_even_logged_and_blocked_people_neither()
    {
        foreach (var line in new[] { "CHANNELS_OFF=10", "CHANNELS_ONLY=11", "CHANNELS_DEFAULT=off", "USERS_BLOCKED=7" })
        {
            var memory = r.Fresh();
            var (core, _, llm) = r.Build([Llm.Say("hi")], memory: memory, config: Make(line));
            Assert.Equal("ignored", r.Run(core, Msg("cinder hey", mentioned: true)));
            Assert.Empty(memory.Recent(10, 5));
            Assert.Empty(llm.Calls);
        }
    }

    [Fact]
    public void Silent_reads_but_never_answers()
    {
        var (core, _, llm) = r.Build([Llm.Say("hi")], config: Make("CHANNELS_SILENT=10"));
        Assert.Equal("skipped", r.Run(core, Msg("cinder hey", mentioned: true)));
        Assert.Single(r.Memory.Recent(10, 5));
        Assert.Empty(llm.Calls);
        Assert.Empty(r.Surface.Events);
    }

    [Fact]
    public void Mention_waits_for_a_ping_even_mid_chat()
    {
        var (core, _, llm) = r.Build([Llm.Say("hey, what do you need")], [Llm.Say("YES")], config: Make("CHANNELS_MENTION=10"));
        Assert.Equal("answered", r.Run(core, Msg("cinder hey", mentioned: true)));
        Assert.Equal("skipped", r.Run(core, Msg("so what are you up to then", 2)));
        Assert.Single(llm.Calls);
    }

    [Fact]
    public void Chat_only_offers_no_tools_and_runs_none()
    {
        var (core, _, llm) = r.Build([Llm.Say("nah, just talking in here today")], config: Make("CHANNELS_CHAT=10"));
        Assert.Equal("answered", r.Run(core, Msg("cinder remember that my dog is called rex", mentioned: true)));
        Assert.Equal(0, r.Memory.Count("facts"));
        var names = llm.Calls[0].Tools!.Select(t => (string)t!["function"]!["name"]!).ToHashSet();
        Assert.Subset(Tools.ChatOnly, names);
        Assert.Contains("reply_to", names);
    }

    [Fact]
    public void Turned_off_asks_do_nothing_and_say_so()
    {
        var config = Make("TOOLS_OFF=memory,voice");
        var tools = new Tools(r.Surface, r.Memory, r.Platform, selfId: 99, voice: new FakeVoice()) { Rules = config };
        tools.TurnOff(config.ToolsOff);
        var (core, _, llm) = r.Build([Llm.Say("can't do that one here, sorry"), Llm.Say("no calls for me in this place")], tools: tools, config: config);
        r.Run(core, Msg("cinder remember that my dog is called rex", mentioned: true));
        Assert.Contains(CinderCore.OffNote, CoreRig.System(llm));
        Assert.Equal(0, r.Memory.Count("facts"));
        r.Run(core, Msg("cinder join vc", 2, mentioned: true));
        Assert.Contains(CinderCore.OffNote, CoreRig.System(llm, 1));
    }

    [Fact]
    public void Notes_stay_out_with_memory_off()
    {
        r.Memory.AddFact("likes tuna sandwiches a lot", "7");
        r.Memory.AddFact("the spoon incident", "server", "joke");
        foreach (var (line, seen) in new[] { ("CINDER_MEMORY=1", true), ("CINDER_MEMORY=0", false), ("TOOLS_OFF=memory", false), ("TOOLS_ONLY=react", false) })
        {
            var config = Make(line);
            Assert.Equal(seen, config.NotesOn);
            var talk = Enumerable.Range(0, 40).Select(_ => r.Build([], config: config).Core.BuildNotes(Msg("hello there"), [])).ToList();
            Assert.Equal(seen, talk.Any(t => t.Contains("spoon incident")));
            var (core, _, _) = r.Build([], config: config);
            Assert.Equal(seen, core.BuildNotes(Msg("what do i like"), []).Contains("tuna"));
        }
    }

    [Fact]
    public void One_person_gets_a_limit_and_the_owner_does_not()
    {
        var says = new object[] { Llm.Say("first answer goes here"), Llm.Say("second one is about cats"), Llm.Say("third thing, rain again") };
        var (core, _, _) = r.Build(says, config: Make("USER_REPLIES_PER_HOUR=1"));
        Assert.Equal("answered", r.Run(core, Msg("cinder hey", 1, true)));
        Assert.Equal("skipped", r.Run(core, Msg("cinder you there", 2, true)));
        Assert.Equal("answered", r.Run(core, Msg("cinder what about me", 3, true, author: 1)));
        Assert.Equal("answered", r.Run(core, Msg("cinder and now tell me", 4, true, author: 1)));
    }

    [Fact]
    public void Long_messages_get_cut_at_a_sentence()
    {
        var tools = new Tools(r.Surface, r.Memory, r.Platform) { Rules = Make("REPLY_MAX_CHARS=40") };
        Assert.Equal("This one is short enough. Then more.", tools.Shorter("This one is short enough. Then more. And this part is gone."));
        Assert.Equal("short", tools.Shorter("short"));
        Assert.Equal(new string('a', 40), tools.Shorter(new string('a', 90)));
        Assert.Equal(new string('a', 90), new Tools(r.Surface, r.Memory, r.Platform).Shorter(new string('a', 90)));
    }

    [Fact]
    public void Dms_can_be_owner_only_or_off()
    {
        foreach (var (mode, owner, member) in new[] { ("members", "chat", "chat"), ("owner", "chat", "") })
        {
            var client = new DmClient(r.Memory, null!, r.Platform, memberIds: [2], crew: [2]) { Config = Make("DM_MODE=" + mode) };
            r.Memory.SetOptin(2, true);
            Assert.Equal((owner, member), (r.V.Run(() => CinderClient.Verdict(client, 1)), r.V.Run(() => CinderClient.Verdict(client, 2))));
        }
        foreach (var line in new[] { "DM_MODE=off", "USERS_BLOCKED=1" })
        {
            var (core, _, llm) = r.Build([Llm.Say("hi")]);
            var off = new DmClient(r.Memory, core, r.Platform) { Config = Make(line) };
            r.V.Run(() => CinderClient.OnDmMessage(off, new Said(77, 500, null, 1, "ned", false, "hey", false, false), _ => Task.CompletedTask));
            Assert.Empty(llm.Calls);
        }
    }

    [Fact]
    public async Task Voice_rules_hold_for_everyone_who_asks()
    {
        Assert.Null(Make().NoCall(5));
        Assert.NotNull(Make("VOICE_JOIN=off").NoCall(5));
        Assert.NotNull(Make("VOICE_CHANNELS=6").NoCall(5));
        Assert.NotNull(Make("CHANNELS_OFF=5").NoCall(5));
        Assert.Null(Make("CHANNELS_ONLY=9").NoCall(5));
        Assert.Null(Make("CHANNELS_DEFAULT=off").NoCall(5));
        var voice = new VoiceManager(r.Platform, connector: (_, _) => throw new InvalidOperationException("dialed"), tapeOff: true) { Refuse = Make("VOICE_CHANNELS=6").NoCall };
        await Assert.ThrowsAsync<VoiceUnavailable>(() => voice.JoinVc(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => voice.JoinVc(6));
        var tools = new Tools(r.Surface, r.Memory, r.Platform, voice: new FakeVoice()) { Rules = Make("VOICE_JOIN=owner", "ADMIN_IDS=8") };
        await Assert.ThrowsAsync<ValueError>(() => tools.JoinVoice(new RunContext { AuthorId = 7 }, 5L));
        await tools.JoinVoice(new RunContext { AuthorId = 8 }, 5L);
        await tools.JoinVoice(new RunContext { AuthorId = 1, Owner = true }, 5L);
    }

    [Fact]
    public void She_only_starts_things_where_she_may()
    {
        var talk = new TalkRig();
        var (drive, core, _, _, _) = talk.World(config: Make("CHANNELS_MENTION=10"), voiceRooms: [(60, 3)]);
        Assert.Equal("channel rules", drive.TextOk(10).Why);
        Assert.Single(drive.Rooms());
        Assert.True(core.Initiative.On());
        var (quiet, still, _, _, _) = talk.World(config: Make("VOICE_CHANNELS=61", "TALK_FIRST=0", "TALK_PRESET=quiet"), voiceRooms: [(60, 3)]);
        Assert.True(quiet.TextOk(10).Ok);
        Assert.Empty(quiet.Rooms());
        Assert.False(still.Initiative.On());
        Assert.Equal("quiet", still.Initiative.Preset());
        still.Initiative.SetOn(true);
        Assert.True(still.Initiative.On());
    }

    [Fact]
    public void Old_messages_go_away()
    {
        r.Memory.LogMessage(10, 7, "mia", "old words", ts: 100);
        r.Memory.LogMessage(10, 7, "mia", "new words", ts: 900);
        Assert.Equal(1, r.Memory.DropOld(500));
        Assert.Equal("new words", r.Memory.Recent(10, 5).Single().Str("text"));
        Assert.Empty(r.Memory.Search("old"));
    }
}
