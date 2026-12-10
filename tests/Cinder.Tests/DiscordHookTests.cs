using ChannelType = Discord.ChannelType;
using Cinder.Core;
using Cinder.Discord;
using static Cinder.Tests.ToolKit;

namespace Cinder.Tests;

public partial class MentionsTests
{
    [Fact]
    public void Ping_timer_survives_restart()
    {
        using var memory = new Memory(":memory:");
        var gate = new Gate(memory, new Config { OwnerId = 1 }, Platform());
        Assert.True(gate.PingDue(2));
        gate.MarkPinged();
        Assert.False(gate.PingDue(2));
        memory.SetState("last_ping", 0L);
        Assert.True(new Gate(memory, new Config { OwnerId = 1 }, Platform()).PingDue(2));
    }
}

public partial class FeedbackTests
{
    [Fact]
    public void Bot_hook_filters_guild_and_self()
    {
        Seed(memory);
        Feedback.Ensure(memory);
        var fake = new FakeSide { Config = new Config { AllowedGuildId = 1 }, SelfId = Me, Memory = memory, OwnerCache = Owner, Owner = uid => Task.FromResult(uid == Owner) };

        Reaction Payload(long guild, long user, string emoji = Up) => new(guild, user, 5, Ch, emoji);

        Run(CinderClient.Rated(fake, Payload(2, Owner), true));
        Run(CinderClient.Rated(fake, Payload(1, Me), true));
        Assert.Empty(Rows(memory));
        Run(CinderClient.Rated(fake, Payload(1, Owner), true));
        Assert.Single(Rows(memory));
        Run(CinderClient.Rated(fake, Payload(1, Owner), false));
        Assert.Empty(Rows(memory));
    }
}

public partial class VoiceWiringTests
{
    sealed class FakeVC : IVoice
    {
        public List<string> Spoken { get; } = new();
        public bool Connected => true;
        public long? ChannelId => 55;
        public bool Talking => false;
        public IReadOnlyDictionary<long, System.Text.Json.Nodes.JsonObject> Counts => new Dictionary<long, System.Text.Json.Nodes.JsonObject>();
        public IVoiceLink? Link => null;
        public ITtsClient? Tts => null;
        public VoiceConnector? Connector { get; set; }
        public Func<long, string?>? Namer { get; set; }
        public Func<int>? Crowd { get; set; }

        public Task JoinVc(long channelId) => Task.CompletedTask;

        public Task LeaveVc(string reason = "asked") => Task.CompletedTask;

        public void SetListener(VoiceListener listener)
        {
        }

        public Task Speak(string text)
        {
            Spoken.Add(text);
            return Task.CompletedTask;
        }
    }

    static (DiscordSurface, FakeSide, FakeVC, FakeChan) SurfacePair()
    {
        var chan = new FakeChan(10, "general");
        var vc = new FakeVC();
        var client = new FakeSide { Voice = vc, Channels = _ => chan };
        return (new DiscordSurface(client), client, vc, chan);
    }

    [Fact]
    public void Text_in_voice_channel_chat_is_not_spoken()
    {
        var (surface, _, vc, chan) = SurfacePair();
        new Fakes.VirtualLoop(new Fakes.VirtualClock()).Run(async () =>
        {
            await surface.Send(10, "hey [laugh] there");
            await Task.Yield();
            return 0;
        });
        Assert.Equal(["hey there"], chan.Sent);
        Assert.Empty(vc.Spoken);
    }

    [Fact]
    public void Voice_turn_is_spoken_not_posted()
    {
        var (surface, _, vc, chan) = SurfacePair();
        var sid = new Fakes.VirtualLoop(new Fakes.VirtualClock()).Run(async () =>
        {
            var id = await surface.Say(10, "hey [laugh] there");
            await Task.Yield();
            await Task.Yield();
            return id;
        });
        Assert.True(sid >= 1L << 60);
        Assert.Empty(chan.Sent);
        Assert.Equal(["hey [laugh] there"], vc.Spoken);
    }
}

public partial class DashTabsTests
{
    [Fact]
    public void Discord_live_reads_guild()
    {
        var mia = new FakeMember(1, "mia_x") { DisplayName = "mia", Voice = new VoiceState(5, true, false, false, false) };
        var robot = new FakeMember(2, "robot", bot: true);
        var vc = new FakeChan(5, "hangout");
        vc.People.AddRange([mia, robot]);
        var guild = new FakeGuild([new FakeChan(4, "general")], [vc]);
        guild.ById.Clear();
        guild.ById[1] = mia;
        guild.ById[2] = robot;
        var client = new FakeSide { Guilds = _ => guild, Channels = cid => cid == 5 ? vc : null };
        var live = new DiscordLive(client, new Config { AllowedGuildId = 1, OwnerId = 0 });
        Assert.Equal([new ChannelInfo("4", "general", "text")], live.TextChannels());
        Assert.Equal(["mia"], live.VoiceChannels()[0].People!);
        Assert.Equal("[{\"name\": \"mia\", \"muted\": true, \"deaf\": false}]", Py.JsonDumps(live.VoicePeople(5)));
        Assert.Equal("[{\"id\": \"1\", \"name\": \"mia\"}]", Py.JsonDumps(live.Members("mi")));
        Assert.Empty(live.Members("ro"));
        Assert.Equal("mia", live.MemberName(1));
    }
}
