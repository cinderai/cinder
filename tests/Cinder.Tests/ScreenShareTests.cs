using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public sealed class ScreenShareTests : IDisposable
{
    sealed class FakeStage : IShareStage
    {
        public bool Enabled { get; set; } = true;
        public bool OwnerOn { get; set; } = true;
        public bool HerOn { get; set; }
        public bool InVoice { get; set; }
        public int Viewers { get; set; }
        public List<string> Calls { get; } = new();

        public string SetLive(bool on)
        {
            Calls.Add("live " + on);
            HerOn = on;
            return on ? "your desktop is live in the activity" : "your desktop is hidden in the activity";
        }

        public void SetScreen(bool on)
        {
            Calls.Add("screen " + on);
            OwnerOn = on;
        }

        public void SetEnabled(bool on)
        {
            Calls.Add("enabled " + on);
            Enabled = on;
        }
    }

    public void Dispose() => ScreenShare.Stage = null;

    public static TheoryData<string> Asks =>
    [
        "cinder screen chair",
        "Cinder screen chair!",
        "cinder screen shear",
        "cinder share your screen",
        "can you share your screen",
        "share ur screen pls",
        "cinder, show me your screen",
        "show us your desktop",
        "can you screenshare",
        "screenshare?",
        "cinder screen share",
        "can u screen share",
        "can you stream",
        "will you stream for us",
        "could you stream for us",
        "cinder go live",
        "can you go live",
        "go live cinder",
        "stream your screen",
        "stream your desktop for us",
        "show me your pc",
        "share your computer screen",
        "cinder can you share your desktop",
        "yo cinder screenshare pls",
        "please share your screen with us",
        "show us your computer",
        "show me what's on your screen",
        "show me what you're doing on your computer",
        "ok cinder, screen-share now",
    ];

    public static TheoryData<string> NotAsks =>
    [
        "can i share my screen",
        "watch my stream",
        "i'm streaming",
        "i'm gonna go live later",
        "take a screenshot",
        "send a screenshot of your screen",
        "record your screen",
        "what's on your screen",
        "my screen is broken",
        "the stream was fun",
        "she streams on twitch",
        "did you see my screenshare",
        "share the link",
        "show me a picture of a cat",
        "look at my screen",
        "cinder can you watch my screen",
    ];

    [Theory]
    [MemberData(nameof(Asks))]
    public void Ask_catches_share_requests(string text) => Assert.NotNull(ScreenShare.Ask.Search(CinderCore.Asked(text)));

    [Theory]
    [MemberData(nameof(NotAsks))]
    public void Ask_skips_other_talk(string text) => Assert.Null(ScreenShare.Ask.Search(CinderCore.Asked(text)));

    [Fact]
    public void Decide_covers_every_state()
    {
        Assert.Equal(ShareMove.Missing, ScreenShare.Decide(null, true));
        var s = new FakeStage { Enabled = false };
        Assert.Equal(ShareMove.ActivityOff, ScreenShare.Decide(s, true));
        s = new FakeStage { OwnerOn = false };
        Assert.Equal(ShareMove.OwnerOff, ScreenShare.Decide(s, true));
        s = new FakeStage();
        Assert.Equal(ShareMove.NeedsVoice, ScreenShare.Decide(s, false));
        Assert.Equal(ShareMove.Live, ScreenShare.Decide(s, true));
        Assert.Equal(ShareMove.Live, ScreenShare.Decide(new FakeStage { InVoice = true }, false));
        Assert.Equal(ShareMove.Live, ScreenShare.Decide(new FakeStage { Viewers = 2 }, false));
        Assert.Equal(ShareMove.ActivityOff, ScreenShare.Decide(new FakeStage { Enabled = false, OwnerOn = false, InVoice = true }, true));
    }

    static string Ask(FakeStage? stage, bool owner, bool inVoice)
    {
        var asked = 0;
        var note = ScreenShare.Request(stage, "mia", owner, () => { asked++; return Task.FromResult(inVoice); }).GetAwaiter().GetResult();
        if (stage != null && (!stage.Enabled || !stage.OwnerOn || stage.InVoice || stage.Viewers > 0)) Assert.Equal(0, asked);
        return note ?? "<null>";
    }

    [Fact]
    public void Request_turns_her_screen_on_only_when_someone_can_watch()
    {
        var s = new FakeStage();
        var note = Ask(s, false, true);
        Assert.Equal(["live True"], s.Calls);
        Assert.Contains("live now", note);
        Assert.Contains("Screen tab", note);
        Assert.DoesNotContain("/cinder", note);

        s = new FakeStage { InVoice = true };
        Ask(s, false, false);
        Assert.Equal(["live True"], s.Calls);

        s = new FakeStage();
        note = Ask(s, false, false);
        Assert.Empty(s.Calls);
        Assert.Contains("hop in a voice channel", note);
        Assert.Contains("offer to join", note);
    }

    [Fact]
    public void Request_explains_switches_and_hints_only_the_owner()
    {
        var s = new FakeStage { OwnerOn = false };
        var them = Ask(s, false, true);
        var ned = Ask(s, true, true);
        Assert.Empty(s.Calls);
        Assert.Contains("only ned can turn that master switch on", them);
        Assert.DoesNotContain("/cinder activity", them);
        Assert.Contains("/cinder activity screen on", ned);

        s = new FakeStage { Enabled = false };
        them = Ask(s, false, true);
        ned = Ask(s, true, true);
        Assert.Empty(s.Calls);
        Assert.Contains("turned off", them);
        Assert.DoesNotContain("/cinder activity", them);
        Assert.Contains("/cinder activity on", ned);

        foreach (var note in new[] { them, ned, Ask(new FakeStage(), false, false), Ask(new FakeStage(), false, true) })
        {
            Assert.DoesNotContain("doesn't let bots", note);
            Assert.DoesNotContain("closest thing", note);
        }
        Assert.Equal("<null>", Ask(null, true, true));
    }

    [Fact]
    public void Toggle_never_flips_the_owner_switch()
    {
        var s = new FakeStage { OwnerOn = false };
        Assert.Contains("only ned can turn that on", ScreenShare.Toggle(s, true));
        Assert.Empty(s.Calls);
        s = new FakeStage { Enabled = false };
        Assert.Contains("only ned can turn it back on", ScreenShare.Toggle(s, true));
        Assert.Empty(s.Calls);
        s = new FakeStage();
        Assert.Contains("Screen tab", ScreenShare.Toggle(s, true));
        Assert.Equal("your desktop is hidden in the activity", ScreenShare.Toggle(s, false));
        Assert.Equal(["live True", "live False"], s.Calls);
        Assert.Equal("the activity isn't running right now", ScreenShare.Toggle(null, true));
    }

    [Fact]
    public void Command_is_owner_only()
    {
        var s = new FakeStage();
        foreach (var mode in new[] { "status", "on", "off", "screen on", "screen off" }) Assert.Equal("owner only sorry", ScreenShare.Command(s, false, mode));
        Assert.Empty(s.Calls);
        Assert.Equal("activity off", ScreenShare.Command(s, true, "off"));
        Assert.Equal("activity screen switch on (the activity itself is still off, /cinder activity on)", ScreenShare.Command(s, true, "screen on"));
        Assert.Equal("activity on", ScreenShare.Command(s, true, "on"));
        Assert.Equal("activity screen switch off", ScreenShare.Command(s, true, "screen off"));
        Assert.Equal(["enabled False", "screen True", "enabled True", "screen False"], s.Calls);
        Assert.Equal("activity on, ned's screen switch off, her screen hidden, 0 watching", ScreenShare.Command(s, true, "status"));
        Assert.Equal("say on, off, screen on, screen off or status", ScreenShare.Command(s, true, "loud"));
        Assert.Equal("the activity isn't running right now", ScreenShare.Command(null, true, "on"));
    }

    [Fact]
    public void Tool_schema_and_offering()
    {
        var spec = Tools.Schemas().Single(s => (string)s!["function"]!["name"]! == "stage_screen")!;
        Assert.Equal("""{"function":{"description":"Show your desktop live in the Cinder Activity, so people in voice can watch it from the voice channel's activity button (Screen tab). on false hides it again. Use it when someone wants you to share your screen, stream or go live. Private windows get blanked for you.","name":"stage_screen","parameters":{"properties":{"on":{"default":true,"type":"boolean"}},"required":[],"type":"object"}},"type":"function"}""",
            Py.JsonDumps(spec, JsonStyle.Canonical));
        var r = new ToolRig();
        bool Offered(string text, bool voice = false) => r.Tools.SchemasFor(text, voice).Any(s => (string)s!["function"]!["name"]! == "stage_screen");
        foreach (var text in new[] { "cinder share your screen", "can you stream", "go live", "show me your screen", "what are you doing on your computer", "screenshare pls", "open the activity" })
        {
            Assert.True(Offered(text), text);
            Assert.True(Offered(text, voice: true), text);
        }
        foreach (var text in new[] { "watch my screen", "hey cinder", "i'm streaming tonight", "draw a cat" }) Assert.False(Offered(text), text);
        Assert.Contains("stage_screen", Tools.ToolNames);
        Assert.NotNull(Tools.ToolTalk.Search("ok let me stage_screen"));
        Assert.Equal("sure", Tools.CleanText("stage_screen: sure"));
    }

    [Fact]
    public void Tool_dispatch_uses_the_live_stage()
    {
        var r = new ToolRig();
        r.Ctx.Offered = null;
        Assert.Equal("the activity isn't running right now", r.Call("stage_screen", "{}"));
        var s = new FakeStage();
        ScreenShare.Stage = s;
        Assert.Contains("live in the Cinder Activity", r.Call("stage_screen", "{}"));
        Assert.Equal("your desktop is hidden in the activity", r.Call("stage_screen", """{"on": false}"""));
        Assert.Equal(["live True", "live False"], s.Calls);
    }

    [Fact]
    public void Voice_request_runs_the_share_before_clips()
    {
        var rig = new CoreRig();
        var (core, _, _) = rig.Build([]);
        var s = new FakeStage();
        ScreenShare.Stage = s;
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, AuthorName = "mia" };
        var note = rig.V.Run(() => core.VoiceRequest(CoreRig.Msg("cinder can you share your screen", mentioned: true), ctx, "base"));
        Assert.StartsWith("base\n\n", note);
        Assert.Contains("live now", note);
        Assert.Equal(["live True"], s.Calls);

        rig.Surface.VoiceChannel = null;
        s.Calls.Clear();
        note = rig.V.Run(() => core.VoiceRequest(CoreRig.Msg("go live", mentioned: true), ctx, "base"));
        Assert.Contains("hop in a voice channel", note);
        Assert.Empty(s.Calls);

        note = rig.V.Run(() => core.VoiceRequest(CoreRig.Msg("go live", mentioned: true, viaVoice: true), ctx, "base"));
        Assert.Contains("live now", note);

        note = rig.V.Run(() => core.VoiceRequest(CoreRig.Msg("hop in vc", mentioned: true), ctx, "base"));
        Assert.DoesNotContain("Activity", note);
    }
}
