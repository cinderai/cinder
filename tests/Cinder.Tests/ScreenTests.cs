using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class ScreenTests
{
    [Fact]
    public void Off_by_default()
    {
        var b = new Bench();
        Assert.False(b.Memory.ScreenOn());
        var output = b.Call("screenshot", new JsonObject());
        Assert.Contains("off", output);
        Assert.Equal(0, b.Screen.Shots);
        Assert.Empty(b.Surface.Events);
        Assert.Empty(b.Memory.ScreenEntries());
    }

    [Fact]
    public void On_works()
    {
        var b = new Bench();
        b.Memory.SetScreen(true);
        Assert.StartsWith("posted", b.Call("screenshot", new JsonObject()));
        Assert.True(b.Surface.Has("image", 10L, "screen-png"u8.ToArray()));
        var entry = b.Memory.ScreenEntries()[0];
        Assert.Equal((7L, 10L, 1L, "screenshot"), (entry.Long("user_id"), entry.Long("channel_id"), entry.Long("guild_id"), entry.Str("kind")));
    }

    [Fact]
    public void Rate_limit()
    {
        var b = new Bench();
        b.Memory.SetScreen(true);
        b.Call("screenshot", new JsonObject());
        Assert.StartsWith("posted", b.Call("screen_clip", new JsonObject { ["seconds"] = 5 }));
        Assert.StartsWith("posted", b.Call("screenshot", new JsonObject()));
        Assert.Equal(3, b.Memory.Count("screen_log"));
    }

    [Fact]
    public void Rate_limit_per_guild()
    {
        var b = new Bench();
        b.Memory.SetScreen(true);
        b.Call("screenshot", new JsonObject());
        var other = new RunContext { ChannelId = 11, GuildId = 2, AuthorId = 8, AuthorName = "bo" };
        Assert.StartsWith("posted", b.Call("screenshot", new JsonObject(), other));
    }

    [Fact]
    public void Owner_only_toggle()
    {
        using var memory = new Memory(":memory:");
        Assert.Equal("owner only sorry", Screen.ScreenCommand(memory, false, "on"));
        Assert.False(memory.ScreenOn());
        Assert.Equal("screen sharing on", Screen.ScreenCommand(memory, true, "on"));
        Assert.True(memory.ScreenOn());
        Assert.Equal("screen sharing is on", Screen.ScreenCommand(memory, false, "status"));
        Screen.ScreenCommand(memory, true, "off");
        Assert.False(memory.ScreenOn());
    }

    [Fact]
    public void Clip_clamping()
    {
        var b = new Bench();
        b.Memory.SetScreen(true);
        foreach (var (given, want) in new (JsonNode, int)[] { (1, 3), (99, 15), (8, 8), ("junk", 5) })
        {
            b.Clock.Now += 31;
            b.Call("screen_clip", new JsonObject { ["seconds"] = given });
            Assert.Equal(want, b.Screen.Clips[^1]);
        }
        Assert.Equal(3, Screen.ClampSeconds(0));
    }

    [Fact]
    public void Clip_too_big()
    {
        var b = new Bench();
        b.Memory.SetScreen(true);
        b.Screen.ClipData = new byte[Screen.MaxBytes + 1];
        Assert.StartsWith("error:", b.Call("screen_clip", new JsonObject { ["seconds"] = 5 }));
        Assert.Empty(b.Surface.Events);
    }
}
