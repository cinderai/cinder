using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public partial class ProfilesTests
{
    [Fact]
    public void Training_text_is_exact()
    {
        Assert.Equal("training, cant do anything rn", Dress.Status);
    }

    [Fact]
    public void Status_is_refused_while_training()
    {
        var k = Make();
        k.Rig.Memory.SetState("train_dress", "1");
        var owner = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, AuthorName = "ned", Owner = true, Force = true };
        Assert.Contains("training", k.Call("set_status", new { text = "hi" }));
        Assert.Contains("training", ToolKit.Run(k.Profile.SetStatus(owner, "hi"))!);
        Assert.Empty(k.Account.Calls);
        Assert.Contains("changed", k.Call("set_bio", new { text = "hi im cinder" }));
    }

    [Fact]
    public void Status_needs_no_profile_switch_but_bio_does()
    {
        var k = Make();
        k.Rig.Memory.SetState("profile_on", "0");
        Assert.Contains("changed my status", k.Call("set_status", new { text = "napping" }));
        Assert.Contains("off right now", k.Call("set_bio", new { text = "hello there" }));
    }

    [Fact]
    public void Status_text_checks_still_apply_without_the_switch()
    {
        var k = Make();
        k.Rig.Memory.SetState("profile_on", "0");
        Assert.StartsWith("error:", k.Call("set_status", new { text = "so horny" }));
        Assert.StartsWith("error:", k.Call("set_status", new { text = new string('x', 129) }));
        Assert.Empty(k.Account.Calls);
    }

    [Fact]
    public void Status_cooldown_is_two_minutes_and_owner_force_skips_it()
    {
        var k = Make();
        k.Call("set_status", new { text = "one" });
        Assert.Contains("too recently", k.Call("set_status", new { text = "two" }));
        k.Rig.Clock.Now += 119;
        Assert.Contains("too recently", k.Call("set_status", new { text = "two" }));
        k.Rig.Clock.Now += 2;
        Assert.Contains("changed", k.Call("set_status", new { text = "three" }));
        var owner = new RunContext { ChannelId = 10, GuildId = 1, AuthorId = 7, AuthorName = "ned", Owner = true, Force = true };
        Assert.StartsWith("done", ToolKit.Run(k.Profile.SetStatus(owner, "four"))!);
    }

    [Fact]
    public void Status_cooldown_reads_the_environment()
    {
        var k = Make();
        Environment.SetEnvironmentVariable("STATUS_COOLDOWN_S", "30");
        try
        {
            k.Call("set_status", new { text = "one" });
            k.Rig.Clock.Now += 31;
            Assert.Contains("changed", k.Call("set_status", new { text = "two" }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("STATUS_COOLDOWN_S", null);
        }
    }

    [Fact]
    public void Hand_set_status_stamps_the_manual_time()
    {
        var k = Make();
        k.Call("set_status", new { text = "one" });
        Assert.NotNull(k.Rig.Memory.GetState(SelfStatus.ManualKey));
    }

    [Fact]
    public void Status_tool_is_offered_for_activity_questions_but_not_always()
    {
        Assert.DoesNotContain("set_status", Tools.Always);
        foreach (var text in new[] { "what's your status", "what are you up to", "wyd", "what are u doing", "change your activity" })
            Assert.Contains(Tools.Extras, e => e.Re.Search(text) != null && e.Names.Contains("set_status"));
        Assert.Contains("set_status", Tools.NotInVoice);
        Assert.NotNull(Tools.LeadTool.Search("set_status: hi"));
    }
}

public sealed class SelfStatusTests : IDisposable
{
    readonly VirtualClock clock = new();
    readonly Platform platform;
    readonly Memory memory;
    readonly FakeAccount account = new();
    readonly Profile profile;
    string game = "";
    bool connected = true;

    public SelfStatusTests()
    {
        platform = new Platform
        {
            Clock = clock,
            Random = new PyRandom(),
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = new CaptureOutput(),
            Env = new Env(new Dictionary<string, string>()),
        };
        memory = new Memory(":memory:", clock, platform.Random);
        profile = new Profile(memory, platform, null, account);
    }

    public void Dispose() => memory.Dispose();

    SelfStatus Make() => new(memory, profile, () => connected, () => game, new PyRandom(1));

    string? Tick(SelfStatus s) => ToolKit.Run(s.Tick());

    void Pin(string activity)
    {
        var state = Life.Load(memory, clock.Time(), new PyRandom(1));
        state["activity"] = activity;
        state["until"] = clock.Time() + 86400 * 3;
        Life.Save(memory, state);
    }

    [Fact]
    public void Sets_a_lowercase_custom_line_and_saves_it_for_restore()
    {
        var s = Make();
        var line = Tick(s);
        Assert.NotNull(line);
        Assert.Equal(line, Py.Lower(line!));
        Assert.True(line!.Length <= SelfStatus.LineMax);
        Assert.Equal(["presence", "custom", line], account.Calls.Single().Select(x => x?.ToString()));
        Assert.Equal("custom", memory.GetState("status_kind"));
        Assert.Equal(line, memory.GetState("status_text"));
        account.Calls.Clear();
        ToolKit.Run(profile.Restore());
        Assert.Equal(["presence", "custom", line], account.Calls.Single().Select(x => x?.ToString()));
    }

    [Fact]
    public void Nothing_changed_means_nothing_sent()
    {
        var s = Make();
        Pin("nap");
        Assert.NotNull(Tick(s));
        clock.Advance(3600);
        Assert.Null(Tick(s));
        Assert.Single(account.Calls);
    }

    [Fact]
    public void A_new_activity_changes_it_but_not_more_than_every_twenty_minutes()
    {
        var s = Make();
        Pin("nap");
        Assert.NotNull(Tick(s));
        Pin("bored");
        clock.Advance(600);
        Assert.Null(Tick(s));
        clock.Advance(601);
        Assert.NotNull(Tick(s));
        Assert.Equal(2, account.Calls.Count);
    }

    [Fact]
    public void Starting_a_game_puts_it_in_the_line()
    {
        var s = Make();
        Pin("nap");
        Tick(s);
        game = "Stardew Valley";
        clock.Advance(1300);
        var line = Tick(s);
        Assert.Contains("stardew valley", line);
        game = "";
        clock.Advance(1300);
        var after = Tick(s);
        Assert.NotNull(after);
        Assert.DoesNotContain("stardew", after);
    }

    [Fact]
    public void A_hand_set_status_holds_it_off_for_half_an_hour()
    {
        var s = Make();
        profile.Memory.SetState(SelfStatus.ManualKey, Py.Str(clock.Time()));
        Assert.Null(Tick(s));
        clock.Advance(1799);
        Assert.Null(Tick(s));
        clock.Advance(2);
        Assert.NotNull(Tick(s));
    }

    [Fact]
    public void Never_while_training_and_the_status_comes_back_after()
    {
        var s = Make();
        memory.SetState("train_dress", "1");
        Assert.Null(Tick(s));
        Assert.Empty(account.Calls);
        memory.DropState("train_dress");
        Assert.NotNull(Tick(s));
    }

    [Fact]
    public void Only_when_connected()
    {
        var s = Make();
        connected = false;
        Assert.Null(Tick(s));
        connected = true;
        Assert.NotNull(Tick(s));
    }

    [Fact]
    public void Toggle_defaults_on_and_the_owner_flips_it()
    {
        var s = Make();
        Assert.True(SelfStatus.On(memory));
        Assert.Equal("owner only sorry", SelfStatus.Command(memory, false, "off"));
        Assert.Equal("auto status off", SelfStatus.Command(memory, true, "off"));
        Assert.Null(Tick(s));
        Assert.Equal("auto status is off", SelfStatus.Command(memory, false, "status"));
        Assert.Equal("auto status on", SelfStatus.Command(memory, true, "on"));
        Assert.NotNull(Tick(s));
    }

    [Fact]
    public void A_failing_send_is_retried_next_tick()
    {
        var s = Make();
        connected = true;
        var bad = new Profile(memory, platform, null, new Boom());
        var t = new SelfStatus(memory, bad, () => true, () => game, new PyRandom(1));
        Assert.Null(ToolKit.Run(t.Tick()));
        Assert.Null(memory.GetState("status_text"));
        Assert.NotNull(Tick(s));
    }

    sealed class Boom : IAccount
    {
        public Task Presence(string kind, string text) => throw new IOException("down");

        public Task Edit(string field, byte[] data) => Task.CompletedTask;

        public Task Bio(string text) => Task.CompletedTask;

        public Task Username(string name) => Task.CompletedTask;

        public IReadOnlyList<string> Names() => [];
    }

    [Fact]
    public void Every_template_is_short_clean_and_deterministic()
    {
        var state = Life.Fresh(clock.Time(), new PyRandom(3));
        foreach (var (key, _, _) in Life.Activities.Select(a => (a.Key, a.Text, a.Weights)).Concat([("other", "", new Dictionary<string, long>())]))
            foreach (var part in new[] { "morning", "afternoon", "evening", "late night" })
                for (var i = 0; i < 40; i++)
                {
                    var sig = key + part + i;
                    var line = SelfStatus.Line(sig, i % 5 == 0 ? new string('g', 200) : "", key, part, state);
                    Assert.NotEmpty(line);
                    Assert.True(line.Length <= SelfStatus.LineMax && line.Length <= Profiles.StatusMax, line);
                    Assert.Equal(line, Profiles.CheckText(line));
                    Assert.Equal(line, Py.Lower(line));
                    Assert.Equal(line, SelfStatus.Line(sig, i % 5 == 0 ? new string('g', 200) : "", key, part, state));
                }
    }

    [Fact]
    public void A_rude_game_title_falls_back()
    {
        var state = Life.Fresh(clock.Time(), new PyRandom(3));
        Assert.Equal("chilling", SelfStatus.Line("x", "Hentai Maker", "nap", "morning", state));
    }
}
