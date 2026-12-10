using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public partial class VoiceWiringTests
{
    [Fact]
    public void Voice_turn_keeps_echo_check()
    {
        var v = new Vloop();
        var memory = new Memory(":memory:", v.Clock, v.Platform.Random);
        var surface = new FakeSurface();
        var tools = new Tools(surface, memory, v.Platform, selfId: 99);
        var ctx = new RunContext { ChannelId = 10, TriggerText = "what are you doing today", ViaVoice = true };
        var output = v.Run(() => tools.Dispatch("send_message", new JsonObject { ["text"] = "what are you doing today" }, ctx));
        Assert.True(output.StartsWith("error:") && surface.Events.Count == 0);
    }

    [Fact]
    public void Text_turn_strips_tags_from_log()
    {
        var v = new Vloop();
        var memory = new Memory(":memory:", v.Clock, v.Platform.Random);
        var surface = new FakeSurface();
        var tools = new Tools(surface, memory, v.Platform, selfId: 99);
        var ctx = new RunContext { ChannelId = 10, TriggerText = "lol" };
        v.Run(() => tools.Dispatch("send_message", new JsonObject { ["text"] = "no way [gasp]" }, ctx));
        Assert.Equal("send", surface.Events[0][0]);
        Assert.Equal("no way", (string)memory.Recent(10, 5)[^1]["text"]!);
    }
}
