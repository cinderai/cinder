using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;

namespace Cinder.Tests;

sealed class PickyVoice(params long[] rooms) : IVoiceControl
{
    public long? Joined;

    public bool Connected => Joined != null;

    public long? ChannelId => Joined;

    public Task JoinVc(long channelId)
    {
        if (!rooms.Contains(channelId)) throw new NoVoiceChannel(channelId);
        Joined = channelId;
        return Task.CompletedTask;
    }

    public Task LeaveVc(string reason = "asked")
    {
        Joined = null;
        return Task.CompletedTask;
    }
}

[Collection("core")]
public class VoiceJoinTests
{
    const long Real = 1400000000000150878;

    [Fact]
    public void Big_ids_stay_exact_through_every_arg_shape()
    {
        var r = new ToolRig();
        var voice = (FakeVoice)r.Tools.Voice!;
        r.Call("join_voice", """{"channel_id": 1400000000000150878}""");
        Assert.Equal(Real, voice.Joined);
        r.CallRaw("join_voice", JsonValue.Create("""{"channel_id": 1400000000000150878}"""));
        Assert.Equal(Real, voice.Joined);
        r.CallRaw("join_voice", Py.JsonLoads("""{"channel_id": 1400000000000150878}"""));
        Assert.Equal(Real, voice.Joined);
        r.CallRaw("join_voice", new JsonObject { ["channel_id"] = "1400000000000150878" });
        Assert.Equal(Real, voice.Joined);
        var reply = Py.JsonLoads("""{"message": {"tool_calls": [{"function": {"name": "join_voice", "arguments": {"channel_id": 9223372036854775807}}}]}}""")!;
        r.CallRaw("join_voice", reply["message"]!["tool_calls"]![0]!["function"]!["arguments"]!.DeepClone());
        Assert.Equal(long.MaxValue, voice.Joined);
    }

    [Fact]
    public void Rounded_ids_find_their_channel()
    {
        long[] rooms = [Real, 1400000000000140000, 55];
        Assert.Equal(Real, Snowflake.Match(rooms, Real));
        Assert.Equal(Real, Snowflake.Match(rooms, 1400000000000150800));
        Assert.Equal(55L, Snowflake.Match(rooms, 55));
        Assert.Null(Snowflake.Match(rooms, 1500000000000841300));
        Assert.Null(Snowflake.Match([Real, Real + 1], 1400000000000150800));
    }

    [Fact]
    public void Join_falls_back_to_the_authors_room()
    {
        var r = new ToolRig();
        var voice = new PickyVoice(55);
        r.Tools.Voice = voice;
        Assert.Equal("ok", r.Call("join_voice", """{"channel_id": 1500000000000841300}"""));
        Assert.Equal(55L, voice.Joined);
        voice.Joined = null;
        r.Surface.VoiceChannel = null;
        var output = r.Call("join_voice", """{"channel_id": 1500000000000841300}""");
        Assert.StartsWith("error:", output);
        Assert.Contains("no voice channel 1500000000000841300", output);
        Assert.Null(voice.Joined);
    }

    [Fact]
    public void Manager_joins_the_real_id_or_says_no_room()
    {
        var rig = new VoiceRig();
        long? asked = null;
        rig.Vm.Connector = (ch, _) =>
        {
            asked = ch;
            return Task.FromResult<IVoiceLink>(rig.Link);
        };
        rig.Vm.Finder = id => Snowflake.Match([Real], id);
        rig.Run(async () =>
        {
            await rig.Vm.JoinVc(1400000000000150800);
            Assert.Equal(Real, asked);
            Assert.Equal(Real, rig.Vm.ChannelId);
            await rig.Vm.LeaveVc();
            var err = await Assert.ThrowsAsync<NoVoiceChannel>(() => rig.Vm.JoinVc(42));
            Assert.Equal(42L, err.ChannelId);
        });
    }

    [Fact]
    public void Gateway_handlers_return_before_the_work_finishes()
    {
        var loop = new EventLoop();
        var errors = new StringWriter();
        var gate = new TaskCompletionSource();
        var ran = new List<string>();
        loop.Run(async () =>
        {
            var handed = Net.Detach(loop, async () =>
            {
                ran.Add("start");
                await gate.Task;
                ran.Add("end");
            }, errors);
            Assert.True(handed.IsCompleted);
            var broken = Net.Detach(loop, () => throw new InvalidOperationException("boom"), errors);
            Assert.True(broken.IsCompleted);
            await Task.Delay(50);
            Assert.Equal(["start"], ran);
            gate.SetResult();
            await Task.Delay(50);
            Assert.Equal(["start", "end"], ran);
            Assert.Contains("boom", errors.ToString());
        });
    }

    [Fact]
    public void Voice_debug_shows_discord_net_sources()
    {
        Assert.True(VoiceConnect.Shows("Audio #1400000000000150000"));
        Assert.True(VoiceConnect.Shows("Dave #1"));
        Assert.True(VoiceConnect.Shows("Gateway"));
        Assert.False(VoiceConnect.Shows("Rest"));
    }
}
