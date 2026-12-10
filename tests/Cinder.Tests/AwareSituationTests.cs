using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;
using SkiaSharp;

namespace Cinder.Tests;

[Collection("core")]
public sealed class AwareSituationTests : IDisposable
{
    const double Now = 10000;

    public void Dispose()
    {
        Situation.Where = null;
        Situation.Busy = null;
        Situation.Share = null;
        AutoShare.Current = null;
    }

    static Row R(long mid, long author, string name, string text, double ago, bool bot = false, long replyTo = 0) => new(new Dictionary<string, object?>
    {
        ["id"] = mid, ["message_id"] = mid, ["channel_id"] = 10L, ["author_id"] = author, ["author_name"] = name,
        ["text"] = text, ["ts"] = Now - ago, ["is_bot"] = bot ? 1L : 0L, ["reply_to"] = replyTo == 0 ? null : replyTo,
    });

    static Incoming In(string name = "mia", bool voice = false, bool dm = false) =>
        new(50, 10, 1, 7, name, "cinder what's on your screen", ViaVoice: voice, Dm: dm);

    static string System(FakeLLM llm, int call = 0) => (string)llm.Calls[call].Messages[0]["content"]!;

    [Fact]
    public void Nothing_to_say_means_no_block()
    {
        var rows = new List<Row> { R(1, 7, "mia", "hi", 5) };
        Assert.Equal("", Situation.Line(In(), rows, Now, false, null, [], null));
    }

    [Fact]
    public void Voice_room_lists_guests_with_flags_and_who_is_speaking()
    {
        var room = new Room("hangout", [new Guest("mia"), new Guest("joe", Cam: true), new Guest("bob", Stream: true), new Guest("amy", Muted: true), new Guest("zed", Deaf: true, Muted: true)]);
        var rows = new List<Row> { R(1, 8, "joe", "wait what", 6), R(2, 7, "mia", "cinder what's on your screen", 1) };
        var line = Situation.Line(In(voice: true), rows, Now, false, room, [], "your screen is live in the activity, 2 watching");
        Assert.StartsWith("Situation: you're in voice channel hangout with mia, joe (camera on), bob (streaming), amy (muted), zed (deafened)", line);
        Assert.Contains("speaking now: mia, before that joe 6s ago", line);
        Assert.Contains("your screen is live in the activity, 2 watching", line);
        Assert.DoesNotContain("\n", line);
    }

    [Fact]
    public void Block_is_capped_and_flat()
    {
        var guests = Enumerable.Range(0, 30).Select(i => new Guest("someone\nwith a very long name number " + i, Cam: true, Stream: true)).ToList();
        var line = Situation.Line(In(voice: true), [], Now, false, new Room("big room", guests), ["making pictures", "playing a game", "being retrained"], "your screen is live in the activity, 12 watching");
        Assert.True(line.Length <= Situation.Cap, line.Length.ToString());
        Assert.DoesNotContain("\n", line);
        Assert.Contains("and 22 more", line);
    }

    [Fact]
    public void Text_chat_shows_speed_partners_and_topic_only_when_they_apply()
    {
        var rows = new List<Row>
        {
            R(1, 8, "joe", "the nether portal is broken again", 50),
            R(2, 99, "cinder", "rebuild it", 45, bot: true, replyTo: 1),
            R(3, 7, "mia", "portal portal portal", 30),
            R(4, 8, "joe", "ugh", 20), R(5, 7, "mia", "lol", 10), R(6, 8, "joe", "ok", 5),
        };
        var line = Situation.Line(In(), rows, Now, false, null, [], null);
        Assert.Contains("chat is moving fast, about 5 messages a minute", line);
        Assert.Contains("you've been talking with joe, lately about portal", line);
        var quiet = Situation.Line(In(), rows.Take(3).ToList(), Now, false, null, [], null);
        Assert.DoesNotContain("moving fast", quiet);
        Assert.Equal("", Situation.Line(In(dm: true), rows, Now, false, null, [], null));
    }

    [Fact]
    public void Late_night_only_for_ned()
    {
        var threeAm = new DateTimeOffset(2026, 12, 9, 9, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Contains("3:30 AM for ned", Situation.Late(threeAm, true));
        Assert.Equal("", Situation.Late(threeAm, false));
        Assert.Equal("", Situation.Late(threeAm + 8 * 3600, true));
    }

    [Fact]
    public void Busy_note_tells_her_to_say_so_in_one_line()
    {
        var note = Situation.BusyNote(["making pictures"]);
        Assert.Contains("making pictures", note);
        Assert.Contains("one short line", note);
        Assert.Equal("", Situation.BusyNote([]));
    }

    [Fact]
    public void Broken_providers_do_not_break_the_turn()
    {
        Situation.Where = () => throw new InvalidOperationException("boom");
        Situation.Busy = () => throw new InvalidOperationException("boom");
        Assert.Empty(Situation.Notes(In(), [], Now, false));
    }

    [Fact]
    public void Turn_gets_the_block_and_the_busy_note_only_when_providers_say_so()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("hm"), Llm.Say("hm")]);
        r.Run(core, CoreRig.Msg("cinder how are you", id: 1, mentioned: true));
        Assert.DoesNotContain("Situation:", System(llm));
        Assert.DoesNotContain("You're busy right now", System(llm));
        Situation.Where = () => new Room("lounge", [new Guest("mia", Cam: true), new Guest("joe")]);
        Situation.Busy = () => ["making pictures"];
        r.Run(core, CoreRig.Msg("cinder what are you doing", id: 2, mentioned: true));
        var sys = System(llm, llm.Calls.Count - 1);
        Assert.Contains("Situation: you're in voice channel lounge with mia (camera on), joe", sys);
        Assert.Contains("busy: making pictures", sys);
        Assert.Contains("You're busy right now (making pictures)", sys);
        Assert.Contains(r.Surface.Events, e => (string?)e[0] == "typing");
    }

    static byte[] Png()
    {
        using var bmp = new SKBitmap(40, 20);
        bmp.Erase(SKColors.Red);
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public void Typing_starts_before_the_slow_picture_look()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("nice cat")]);
        core.Sight = new Sight((u, m, ct) => Task.FromResult(Png()), (j, q) =>
        {
            r.Surface.Events.Add(["vision"]);
            return Task.FromResult("a red box");
        }, (raw, ct) => Task.FromResult(new Frames(1, [Png()])));
        var pic = new Attach(1, "a.png", "image/png", 1000, "https://cdn.discordapp.com/attachments/1/2/a.png", 40, 20);
        r.Run(core, new Incoming(1, 10, 1, 7, "mia", "cinder what is this", Mentioned: true, Files: [pic]));
        var kinds = r.Surface.Events.Select(e => (string?)e[0]).ToList();
        Assert.True(kinds.IndexOf("typing") >= 0 && kinds.IndexOf("typing") < kinds.IndexOf("vision"), string.Join(",", kinds));
        Assert.Contains("a red box", System(llm));
    }

    [Fact]
    public void Two_people_asking_at_once_get_one_answer_naming_both()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Call("reply_to", CoreRig.Args(("message_id", 1L), ("text", "mia: the ice map is best. joe: hit its weak point with the staff")))]);
        r.Memory.LogMessage(10, 8, "joe", "ok so what now", messageId: 5);
        r.V.Clock.Advance(5);
        var a = new Incoming(1, 10, 1, 7, "mia", "cinder which map is best", Mentioned: true);
        var b = new Incoming(2, 10, 1, 8, "joe", "cinder how do i beat the boss", Mentioned: true);
        var results = r.V.Run(async () =>
        {
            var first = core.OnMessage(a);
            await Task.Yield();
            var second = core.OnMessage(b);
            return await Task.WhenAll(first, second);
        });
        Assert.Equal(["answered", "superseded"], results);
        Assert.Single(llm.Calls);
        var sys = System(llm);
        Assert.Contains("Two people talked to you at almost the same time", sys);
        Assert.Contains("mia (\"cinder which map is best\")", sys);
        Assert.Contains("joe (\"cinder how do i beat the boss\")", sys);
        Assert.Single(r.Surface.Kind("send"));
    }

    [Fact]
    public void A_failed_combined_answer_hands_the_other_person_back()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say(""), Llm.Say(""), Llm.Say(""), Llm.Say(""), Llm.Say(""), Llm.Say("")]);
        r.Memory.LogMessage(10, 8, "joe", "ok so what now", messageId: 5);
        r.V.Clock.Advance(5);
        var a = new Incoming(1, 10, 1, 7, "mia", "cinder which map is best", Mentioned: true);
        var b = new Incoming(2, 10, 1, 8, "joe", "cinder how do i beat the boss", Mentioned: true);
        var results = r.V.Run(async () =>
        {
            var first = core.OnMessage(a);
            await Task.Yield();
            var second = core.OnMessage(b);
            return await Task.WhenAll(first, second);
        });
        Assert.DoesNotContain("superseded", results);
    }

    [Fact]
    public void Nobody_else_talking_means_no_wait_and_no_note()
    {
        var r = new CoreRig();
        var (core, _, llm) = r.Build([Llm.Say("hm")]);
        r.Run(core, CoreRig.Msg("cinder which map is best", id: 1, mentioned: true));
        Assert.DoesNotContain("at almost the same time", System(llm));
    }

    [Fact]
    public void Filler_counts_the_picture_she_was_shown()
    {
        var rows = new List<Row> { R(1, 7, "mia", "what do you think", 5) };
        Assert.True(Aware.Filler("that sofa looks cozy, what's up", rows, "what do you think"));
        Assert.False(Aware.Filler("that sofa looks cozy, what's up", rows, "what do you think", "a cat asleep on a cozy sofa"));
        Assert.Contains("say what is actually in it", Aware.FillerNudge(rows, true));
        Assert.Contains(Aware.HonestLine, Aware.FillerNudge(rows));
    }

    [Fact]
    public void Third_bounce_on_a_pinged_turn_lets_the_honest_line_through()
    {
        var r = new CoreRig();
        var reply = (string text) => Llm.Call("reply_to", CoreRig.Args(("message_id", 1L), ("text", text)));
        var (core, _, llm) = r.Build([reply("what's next"), reply("let's goo"), reply("you ready"), Llm.Say("never reached")]);
        r.Run(core, CoreRig.Msg("cinder look at the picture i just posted of my cat", id: 1, mentioned: true));
        Assert.Equal(3, llm.Calls.Count);
        var sent = r.Surface.Kind("send");
        Assert.Single(sent);
        Assert.Equal(Aware.HonestLine, sent[0][2]);
    }

    [Fact]
    public void Third_bounce_on_an_unpinged_turn_stays_quiet()
    {
        var r = new ToolRig();
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, TriggerText = "i posted a picture of my cat", Bounces = Aware.BounceCap };
        var err = Assert.Throws<ValueError>(() => r.Tools.CheckFresh(ctx, "what's next"));
        Assert.Equal(Aware.CutOff, err.Message);
        Assert.True(ctx.Done);
    }

    [Fact]
    public void Voice_turns_keep_the_old_bounce_behaviour()
    {
        var r = new ToolRig();
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, TriggerText = "tell me about the cat", Bounces = Aware.BounceCap, ViaVoice = true, Force = true };
        Assert.Throws<ValueError>(() => r.Tools.CheckFresh(ctx, "what's next"));
    }

    sealed class FakeStage : IShareStage
    {
        public bool Enabled { get; set; } = true;
        public bool OwnerOn { get; set; } = true;
        public bool HerOn { get; set; }
        public bool InVoice { get; set; } = true;
        public int Viewers { get; set; }
        public string Mode { get; set; } = "live";
        public List<string> Calls { get; } = new();
        public string StreamMode => HerOn ? Mode : "off";

        public string SetLive(bool on)
        {
            Calls.Add("live " + on);
            HerOn = on;
            return on ? "live" : "hidden";
        }

        public void SetScreen(bool on) => OwnerOn = on;

        public void SetEnabled(bool on) => Enabled = on;
    }

    sealed class Auto
    {
        public double T = 0;
        public bool Playing;
        public bool Blocked;
        public bool Audience = true;
        public bool Control;
        public FakeStage Stage = new();
        public Memory Memory = new(":memory:");
        public AutoShare Share;

        public Auto(bool enabled = true) =>
            Share = new AutoShare(Memory, () => T, () => Stage, () => Task.FromResult(new ShareProbe(Playing, Blocked)), () => Audience, () => Control, enabled: enabled);

        public string Tick(double at)
        {
            T = at;
            return Share.Tick().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Auto_share_starts_with_a_game_and_someone_in_voice_and_announces_once()
    {
        var a = new Auto { Playing = true };
        Assert.Equal("live", a.Tick(0));
        Assert.True(a.Stage.HerOn);
        Assert.True(a.Share.Mine);
        Assert.Contains("watch it", a.Share.TakeNote());
        Assert.Equal("", a.Share.TakeNote());
        Assert.Equal(["live True"], a.Stage.Calls);
    }

    [Fact]
    public void Auto_share_waits_for_people_and_for_a_task()
    {
        var a = new Auto { Audience = false };
        Assert.Equal("idle", a.Tick(0));
        a.Share.Used("paint_open");
        Assert.Equal("waiting", a.Tick(1));
        Assert.False(a.Stage.HerOn);
        a.Audience = true;
        Assert.Equal("live", a.Tick(2));
    }

    [Theory]
    [InlineData("desktop_open", "brave", true)]
    [InlineData("desktop_open", "pinta", true)]
    [InlineData("desktop_open", "terminal", false)]
    [InlineData("game_session", "", true)]
    [InlineData("reply_to", "", false)]
    public void Only_game_browser_and_paint_tools_count(string tool, string app, bool task)
    {
        Assert.Equal(task, AutoShare.IsTask(tool, app));
    }

    [Fact]
    public void Show_me_asks_want_the_screen()
    {
        Assert.NotNull(AutoShare.ShowAsk.Search("cinder show me the game"));
        Assert.NotNull(AutoShare.ShowAsk.Search("show us what you're playing"));
        Assert.Null(AutoShare.ShowAsk.Search("show me a cat picture"));
    }

    [Fact]
    public void Auto_share_never_starts_with_a_blocked_window_and_says_when_hidden()
    {
        var a = new Auto { Playing = true, Blocked = true };
        Assert.Equal("blocked", a.Tick(0));
        Assert.False(a.Stage.HerOn);
        Assert.Empty(a.Stage.Calls);
        a.Blocked = false;
        Assert.Equal("live", a.Tick(1));
        a.Share.TakeNote();
        a.Stage.Mode = "hidden";
        Assert.Contains("hidden", a.Share.TakeNote());
        Assert.Contains("say plainly", a.Share.TakeNote());
    }

    [Fact]
    public void Auto_share_respects_the_owner_switches_and_take_control()
    {
        var a = new Auto { Playing = true };
        a.Stage.OwnerOn = false;
        Assert.Equal("locked", a.Tick(0));
        a.Stage.OwnerOn = true;
        a.Control = true;
        Assert.Equal("control", a.Tick(1));
        Assert.Empty(a.Stage.Calls);
        a.Control = false;
        a.Memory.SetState(AutoShare.Key, "0");
        Assert.Equal("off", a.Tick(2));
        Assert.Empty(a.Stage.Calls);
        Assert.False(new Auto(enabled: false) { Playing = true }.Share.On);
    }

    [Fact]
    public void Auto_share_turns_off_after_the_cooldown_and_never_flaps()
    {
        var a = new Auto { Playing = true };
        a.Tick(0);
        a.Playing = false;
        Assert.Equal("live", a.Tick(100));
        Assert.Equal("live", a.Tick(299));
        Assert.True(a.Stage.HerOn);
        Assert.Equal("cooling", a.Tick(300));
        Assert.False(a.Stage.HerOn);
        a.Playing = true;
        Assert.Equal("cooling", a.Tick(350));
        Assert.False(a.Stage.HerOn);
        Assert.Equal("live", a.Tick(450));
        Assert.Equal(["live True", "live False", "live True"], a.Stage.Calls);
    }

    [Fact]
    public void Auto_share_only_turns_off_what_it_turned_on_and_notices_when_the_stage_hides_it()
    {
        var a = new Auto { Playing = false };
        a.Stage.HerOn = true;
        Assert.Equal("manual", a.Tick(0));
        Assert.Equal("manual", a.Tick(5000));
        Assert.True(a.Stage.HerOn);
        a.Stage.HerOn = false;
        a.Playing = true;
        a.Tick(6000);
        Assert.True(a.Share.Mine);
        a.Stage.HerOn = false;
        Assert.Equal("cooling", a.Tick(6010));
        Assert.False(a.Share.Mine);
    }

    [Fact]
    public void Auto_share_board_is_plain_json_status()
    {
        var a = new Auto { Playing = true };
        a.Tick(0);
        var board = a.Share.Board();
        Assert.Equal(true, board["on"]);
        Assert.Equal("live", board["state"]);
        Assert.Equal(true, board["mine"]);
    }
}

[Collection("core")]
public class JoinGreetTests
{
    readonly TalkRig r = new();

    (Drive Drive, CinderCore Core, ManualClock Wall, TalkVoice Voice) World(bool on)
    {
        var (drive, core, wall, voice, _) = r.World(rolls: Rolls.Rest(0.99), voiceRooms: [(70, 2)]);
        voice.ChannelId = 70;
        if (on) core.Memory.SetState(Drive.JoinGreetKey, "1");
        return (drive, core, wall, voice);
    }

    int Said() => r.Surface.Kind("say").Count;

    [Fact]
    public void Off_by_default_so_the_old_greeting_roll_rules()
    {
        var (drive, _, _, _) = World(false);
        Assert.False(drive.JoinGreetOn);
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), null, 70));
        Assert.Equal(0, Said());
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), 70, null));
        Assert.Equal(0, Said());
    }

    [Fact]
    public void On_greets_joins_and_says_bye_to_leavers_with_a_cooldown()
    {
        var (drive, _, wall, _) = World(true);
        Assert.True(drive.JoinGreetOn);
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), null, 70));
        Assert.Equal(1, Said());
        Assert.Contains("joe", (string)r.Surface.Kind("say")[0][2]!);
        r.V.Run(() => drive.Moved(new FakeMember(9, "bob"), null, 70));
        Assert.Equal(1, Said());
        wall.Now += 400;
        r.V.Run(() => drive.Moved(new FakeMember(9, "bob"), 70, null));
        Assert.Equal(2, Said());
        Assert.Contains(Aware.Farewells.Select(f => f.Replace("{name}", "bob")), l => l == (string)r.Surface.Kind("say")[1][2]!);
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), null, 70));
        Assert.Equal(2, Said());
    }

    [Fact]
    public void Never_in_the_middle_of_a_conversation()
    {
        var (drive, core, wall, _) = World(true);
        core.Memory.LogMessage(70, 7, "mia", "so then he said no way", ts: wall.Now - 5);
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), null, 70));
        Assert.Equal(0, Said());
        wall.Now += 30;
        r.V.Run(() => drive.Moved(new FakeMember(8, "joe"), null, 70));
        Assert.Equal(1, Said());
    }

    [Fact]
    public void The_decision_is_plain()
    {
        Assert.False(Aware.AckOk(1000, 0, double.NegativeInfinity, 10).Ok);
        Assert.False(Aware.AckOk(1000, 900, double.NegativeInfinity, null).Ok);
        Assert.False(Aware.AckOk(1000, 0, 500, null).Ok);
        Assert.True(Aware.AckOk(1000, 0, double.NegativeInfinity, 60).Ok);
    }
}
