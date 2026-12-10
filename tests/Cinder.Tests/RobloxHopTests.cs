using System.Net;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public class RobloxHopTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory().FullName;
    readonly ToolRig rig = new();
    readonly FakeHost host = new();
    readonly FakeUi ui = new();
    readonly Launchers launchers;
    readonly FakeHttp http = new();
    readonly ManualClock clock = new();
    readonly RunContext owner = new() { ChannelId = 10, GuildId = 1, AuthorId = 5, AuthorName = "ned", Owner = true };
    readonly RunContext other = new() { ChannelId = 10, GuildId = 1, AuthorId = 42, AuthorName = "mia" };

    const string Found = "{\"searchResults\":[{\"contentGroupType\":\"Game\",\"contents\":[{\"universeId\":1,\"name\":\"Blox Fruits\",\"rootPlaceId\":2753915549,\"contentType\":\"Game\",\"isSponsored\":false,\"contentMaturity\":\"mild\"}]}]}";

    public RobloxHopTests()
    {
        var desktop = new Cinder.Core.Desktop(rig.Memory, rig.Platform, new KeyRunner(), Path.Join(tmp, "none.json"), sleep: _ => Task.CompletedTask);
        var paths = new SteamPaths(Path.Join(tmp, ".steam", "debian-installation"), Path.Join(tmp, "lib"), "/x/steamcmd.sh", Path.Join(tmp, "data", "steam_policy.json"), Path.Join(tmp, "maintenance"));
        var steam = new Steam(rig.Memory, rig.Platform, desktop, host, new FakeStore(), paths, _ => 1L << 40, _ => Task.CompletedTask) { Tools = rig.Tools };
        launchers = new Launchers(steam, rig.Platform, ui, _ => Task.CompletedTask) { Tools = rig.Tools, Search = new RobloxSearch(http), Background = w => w() };
        launchers.Requests = new RobloxApprovals(clock, () => "r" + (++ids));
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        rig.Memory.SetState("roblox_on", "1");
        ui.Shown = ["Roblox"];
    }

    int ids;

    void AllowOthers()
    {
        var p = launchers.Policy();
        p.OthersLaunch = true;
        launchers.SavePolicy(p);
    }

    public void Dispose()
    {
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        Steam.Instance = null;
        Launchers.Instance = null;
        Directory.Delete(tmp, true);
    }

    [Theory]
    [InlineData("hop on roblox blox fruits", "blox fruits")]
    [InlineData("hop on roblox Blox Fruits please", "blox fruits")]
    [InlineData("hey cinder can you play adopt me on roblox", "adopt me")]
    [InlineData("play brookhaven on roblox rn", "brookhaven")]
    [InlineData("hope on roblox and play adopt me", "adopt me")]
    [InlineData("hop on roblocks tower of hell", "tower of hell")]
    [InlineData("jump on roadblocks murder mystery", "murder mystery")]
    [InlineData("open ro blocks", "")]
    [InlineData("open roblox", "")]
    [InlineData("can you open roblox for us", "")]
    [InlineData("hop on roblox", "")]
    [InlineData("lets play roblox", "")]
    [InlineData("go play adopt me on roblox with me", "adopt me")]
    [InlineData("launch roblox the strongest battlegrounds", "strongest battlegrounds")]
    public void Asks_are_understood_even_when_misheard(string text, string game)
    {
        Assert.Equal(game, RobloxAsk.Parse(text)?.Game);
    }

    [Theory]
    [InlineData("i like roblox")]
    [InlineData("do you like playing roblox")]
    [InlineData("i played roblox yesterday")]
    [InlineData("don't open roblox")]
    [InlineData("close roblox")]
    [InlineData("hop on the call")]
    [InlineData("play some music")]
    [InlineData("roblox is kind of boring honestly")]
    [InlineData("")]
    public void Chatter_about_roblox_is_not_a_request(string text)
    {
        Assert.Null(RobloxAsk.Parse(text));
    }

    [Fact]
    public async Task Search_takes_the_first_clean_real_game()
    {
        http.Answer(200, "{\"searchResults\":[{\"contents\":[{\"contentType\":\"Game\",\"name\":\"Ad Game\",\"rootPlaceId\":1,\"isSponsored\":true},{\"contentType\":\"Game\",\"name\":\"Sexy Time\",\"rootPlaceId\":2},{\"contentType\":\"Game\",\"name\":\"Cool <b>Obby</b>\",\"rootPlaceId\":3,\"universeId\":9,\"contentMaturity\":\"restricted\"},{\"contentType\":\"Game\",\"name\":\"Cool <b>Obby 2</b>\",\"rootPlaceId\":4,\"universeId\":10}]}]}");
        var game = await new RobloxSearch(http).Find("cool obby & more");
        Assert.Equal(4, game!.PlaceId);
        Assert.DoesNotContain("<", game.Name);
        Assert.Contains("searchQuery=cool obby %26 more", http.Requests[0].Url);
    }

    [Fact]
    public async Task Search_handles_nothing_junk_and_outages()
    {
        var s = new RobloxSearch(http);
        http.Answer(200, "{\"searchResults\":[]}").Answer(200, "not json").Answer(500, "{}");
        Assert.Null(await s.Find("zzzz"));
        Assert.Null(await s.Find("zzzz"));
        await Assert.ThrowsAsync<ValueError>(() => s.Find("zzzz"));
        http.Fail = new HttpRequestException("down");
        await Assert.ThrowsAsync<ValueError>(() => s.Find("zzzz"));
        Assert.Null(await s.Find("  "));
    }

    [Fact]
    public void Requests_go_pending_then_approved_denied_or_expired()
    {
        var a = new RobloxApprovals(clock, () => "x" + (++ids));
        var r = a.Ask(7, "Obby", "mia", 42, 10, false);
        Assert.Same(r, a.Ask(7, "Obby", "mia", 42, 10, false));
        Assert.Single(a.Pending());
        Assert.Equal("approved", a.Decide(r.Id, "approve").State);
        Assert.Throws<ValueError>(() => a.Decide(r.Id, "deny"));
        Assert.Empty(a.Pending());
        var b = a.Ask(8, "B", "mia", 42, 10, true);
        Assert.True(a.Decide(b.Id, "always").Always);
        var c = a.Ask(9, "C", "mia", 42, 10, false);
        Assert.Equal("denied", a.Decide(c.Id, "deny").State);
        Assert.Throws<ValueError>(() => a.Decide("nope", "approve"));
        var d = a.Ask(10, "D", "mia", 42, 10, false);
        Assert.Throws<ValueError>(() => a.Decide(d.Id, "maybe"));
        clock.Now += RobloxApprovals.Ttl + 1;
        Assert.Single(a.Expire());
        Assert.Equal("expired", d.State);
        Assert.Throws<ValueError>(() => a.Decide(d.Id, "approve"));
        for (var i = 0; i < RobloxApprovals.MaxPending; i++) a.Ask(100 + i, "G" + i, "mia", 42, 10, false);
        Assert.Throws<ValueError>(() => a.Ask(200, "too many", "mia", 42, 10, false));
    }

    [Fact]
    public async Task Open_roblox_with_no_game_starts_sober_alone()
    {
        var text = await launchers.Hop(owner, "");
        Assert.Contains("roblox is open", text);
        var (unit, argv) = host.Started.Single();
        Assert.Equal(Launchers.SoberUnit, unit);
        Assert.Equal(Launchers.Sober, argv[^1]);
        Assert.DoesNotContain(argv, x => x.StartsWith("roblox://"));
    }

    [Fact]
    public async Task Others_need_the_others_launch_rule_and_roblox_on()
    {
        Assert.Equal(Steam.OwnerOnly, await launchers.Hop(other, ""));
        Assert.Empty(host.Started);
        var p = launchers.Policy();
        p.OthersLaunch = true;
        launchers.SavePolicy(p);
        Assert.Contains("roblox is open", await launchers.Hop(other, ""));
        rig.Memory.SetState("roblox_on", "0");
        Assert.Contains("is off", await launchers.Hop(owner, ""));
    }

    [Fact]
    public async Task Unapproved_game_waits_for_ned_and_never_launches_on_its_own()
    {
        http.Answer(200, Found);
        var text = await launchers.Hop(owner, "blox fruits");
        Assert.Contains("popup is waiting", text);
        Assert.Contains("Blox Fruits", text);
        Assert.Empty(host.Started);
        var pending = launchers.Requests.Pending().Single();
        Assert.Equal(2753915549, pending.PlaceId);
        Assert.Contains("approved list", await SafeLaunch("2753915549"));
        Assert.Empty(host.Started);
    }

    async Task<string> SafeLaunch(string id)
    {
        try
        {
            return await launchers.Launch("roblox", id);
        }
        catch (ValueError err)
        {
            return err.PyStr;
        }
    }

    [Fact]
    public async Task Only_the_owner_can_answer_and_approve_launches_once()
    {
        AllowOthers();
        http.Answer(200, Found);
        await launchers.Hop(other, "blox fruits");
        var id = launchers.Requests.Pending().Single().Id;
        Assert.Equal("owner only sorry", await launchers.Answer(false, id, "approve"));
        Assert.Empty(host.Started);
        Assert.Single(launchers.Requests.Pending());
        Assert.Contains("approved", await launchers.Answer(true, id, "approve"));
        var (_, argv) = host.Started.Single();
        Assert.Contains("roblox://placeId=2753915549", argv);
        Assert.Contains(rig.Surface.Kind("send"), e => ((string)e[2]!).Contains("ned said yes, hopping on Blox Fruits"));
        Assert.Empty(launchers.Policy().Places);
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        Assert.Contains("approved list", await SafeLaunch("2753915549"));
    }

    [Fact]
    public async Task Approve_always_remembers_the_place_and_skips_the_popup_next_time()
    {
        http.Answer(200, Found).Answer(200, Found);
        await launchers.Hop(owner, "blox fruits");
        await launchers.Answer(true, launchers.Requests.Pending().Single().Id, "always");
        Assert.Equal(2753915549, launchers.Policy().Places.Single().Id);
        Steam.OtherNow = "";
        Launchers.OtherKind = "";
        host.Started.Clear();
        var text = await launchers.Hop(owner, "blox fruits");
        Assert.Contains("is open in roblox", text);
        Assert.Empty(launchers.Requests.Pending());
        Assert.Single(host.Started);
    }

    [Fact]
    public async Task Deny_and_expiry_tell_her_ned_said_no_and_launch_nothing()
    {
        http.Answer(200, Found).Answer(200, Found);
        await launchers.Hop(owner, "blox fruits");
        Assert.Equal("denied", await launchers.Answer(true, launchers.Requests.Pending().Single().Id, "deny"));
        Assert.Contains(rig.Surface.Kind("send"), e => ((string)e[2]!).Contains("ned said no"));
        await launchers.Hop(owner, "blox fruits");
        clock.Now += RobloxApprovals.Ttl + 1;
        Assert.Empty(await launchers.Live());
        Assert.Contains(rig.Surface.Kind("send"), e => ((string)e[2]!).Contains("never answered"));
        Assert.Empty(host.Started);
    }

    [Fact]
    public async Task Voice_asks_get_answered_out_loud()
    {
        http.Answer(200, Found);
        var voice = new RunContext { ChannelId = 77, AuthorId = 5, AuthorName = "ned", Owner = true, ViaVoice = true };
        await launchers.Hop(voice, "blox fruits");
        await launchers.Answer(true, launchers.Requests.Pending().Single().Id, "deny");
        Assert.Contains(rig.Surface.Kind("say"), e => (long)e[1]! == 77 && ((string)e[2]!).Contains("ned said no"));
    }

    [Fact]
    public async Task No_search_result_is_said_politely()
    {
        http.Answer(200, "{\"searchResults\":[]}");
        var text = await launchers.Hop(owner, "asdf qwer");
        Assert.Contains("no roblox game called asdf qwer", text);
        Assert.Empty(launchers.Requests.Pending());
    }

    [Fact]
    public async Task The_tool_is_registered_and_obeys_the_same_rules()
    {
        Assert.Contains("roblox_play", Launchers.ToolNames);
        var h = launchers.Handlers().First(x => x.Name == "roblox_play");
        Assert.Equal(Steam.OwnerOnly, await h.Run(other, new ToolArgs(new JsonObject { ["game"] = "x" })));
        Assert.Contains("roblox is open", (await h.Run(owner, new ToolArgs(new JsonObject())))!);
    }

    readonly Platform webPlatform = DashKit.Platform(new CaptureOutput());

    Activity Act()
    {
        var stage = new Stage(rig.Memory, null, null, () => 1000.0);
        return new Activity(rig.Memory, Config(), webPlatform, stage: stage, auth: new Auth(), relay: new Relay(new AvatarBus()), doing: () => Task.FromResult("x"), env: new Dictionary<string, string>(), clock: clock, mono: () => 1000.0);
    }

    sealed class Auth : IActivityAuth
    {
        public bool Ready => true;

        public Task<string> Exchange(string code) => Task.FromResult("a");

        public Task<(string Id, string Name)> Me(string access) => Task.FromResult(("5", "ned"));

        public Task<string?> Member(string uid) => Task.FromResult<string?>("n");
    }

    [Fact]
    public async Task Activity_shows_asks_to_the_owner_only()
    {
        AllowOthers();
        http.Answer(200, Found);
        await launchers.Hop(other, "blox fruits");
        Launchers.Instance = launchers;
        var act = Act();
        var d = Dash(rig.Memory, platform: webPlatform);
        var app = WebApp.BuildApp(d, new Dictionary<string, string>(), act);
        var c = new LocalClient(app) { RunStartup = false };
        try
        {
            var ned = new Dictionary<string, string> { ["Authorization"] = "Bearer " + act.Signer.Mint("5", "ned").Token };
            var mia = new Dictionary<string, string> { ["Authorization"] = "Bearer " + act.Signer.Mint("42", "mia").Token };
            var mine = await c.Get("/activity/api/roblox", ned);
            Assert.Equal(200, mine.Status);
            Assert.Contains("Blox Fruits", mine.Text);
            var theirs = await c.Get("/activity/api/roblox", mia);
            Assert.Equal(403, theirs.Status);
            Assert.DoesNotContain("Blox", theirs.Text);
            Assert.Equal(401, (await c.Get("/activity/api/roblox")).Status);
            var mineLive = await c.Request("GET", "/activity/api/events", ned, streamBytes: 300);
            Assert.Contains("event: asks", mineLive.Text);
            Assert.Contains("Blox Fruits", mineLive.Text);
            var id = launchers.Requests.Pending().Single().Id;
            var sneaky = await c.Post("/activity/api/roblox/answer", new Row { ["id"] = id, ["decision"] = "approve" }, mia);
            Assert.Equal(403, sneaky.Status);
            Assert.Equal(401, (await c.Post("/activity/api/roblox/answer", new Row { ["id"] = id, ["decision"] = "approve" })).Status);
            Assert.Single(launchers.Requests.Pending());
            Assert.Empty(host.Started);
            var ok = await c.Post("/activity/api/roblox/answer", new Row { ["id"] = id, ["decision"] = "deny" }, ned);
            Assert.Equal(200, ok.Status);
            Assert.Empty(launchers.Requests.Pending());
            var stream = await c.Request("GET", "/activity/api/events", mia, streamBytes: 200);
            Assert.DoesNotContain("asks", stream.Text);
            Assert.DoesNotContain("Blox", stream.Text);
        }
        finally
        {
            await c.Close();
        }
    }

    [Theory]
    [InlineData("Hop on dressed to impress you have sober you have roblox open so like use your mouse and stuff and click on dress to impress")]
    [InlineData("Cinder close steam and hop on roblox bro")]
    public void Mentions_catches_long_asks_the_parser_skips(string text)
    {
        Assert.Null(RobloxAsk.Parse(text));
        Assert.True(RobloxAsk.Mentions(text));
    }

    [Theory]
    [InlineData("i like roblox")]
    [InlineData("dont open roblox")]
    [InlineData("hop on the call")]
    public void Mentions_skips_other_talk(string text) => Assert.False(RobloxAsk.Mentions(text));

    [Theory]
    [InlineData("hop on dress to impress")]
    [InlineData("Cinder hop on dressed to impress")]
    [InlineData("open dress town press room")]
    [InlineData("can you play dress to impress with me")]
    public void Known_matches_an_approved_game_from_a_misheard_name(string text)
    {
        var policy = new LauncherPolicy();
        policy.Places.Add(new RobloxPlace(15101393044, "Dress To Impress"));
        policy.Places.Add(new RobloxPlace(17625359962, "Rivals (shooting range only)"));
        Assert.Equal("Dress To Impress", Launchers.Known(policy, text)?.Name);
        Assert.True(RobloxAsk.PlayAsk(text));
    }

    [Theory]
    [InlineData("what is the weather")]
    [InlineData("i hate that game")]
    public void Known_skips_unrelated_talk(string text)
    {
        var policy = new LauncherPolicy();
        policy.Places.Add(new RobloxPlace(15101393044, "Dress To Impress"));
        Assert.Null(Launchers.Known(policy, text));
    }
}
