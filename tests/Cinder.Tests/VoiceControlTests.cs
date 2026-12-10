using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public sealed class TuneTts : ITtsClient
{
    public readonly List<JsonObject?> Tunes = new();
    public string Name => "tts";
    public Func<JsonObject?>? Tuning { get; set; }

    public Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default)
    {
        Tunes.Add(tune);
        return Task.FromResult(Py.Utf8("wav:" + text));
    }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
}

public sealed class SelfVoice(VoiceOverride tune, Func<bool>? on = null) : IVoiceControl
{
    public bool Connected => true;
    public long? ChannelId => 5;
    public Task JoinVc(long channelId) => Task.CompletedTask;
    public Task LeaveVc(string reason = "asked") => Task.CompletedTask;

    public string? ChangeVoice(double? pitch, double? speed, bool reset) =>
        !reset && (pitch != null || speed != null) && !(on?.Invoke() ?? true) ? "changing my own voice is switched off" : tune.Set(pitch, speed, reset);
}

public class VoiceControlTests
{
    static JsonObject Saved() => new() { ["pitch"] = 1.1, ["tempo"] = 1.04, ["length"] = 0.92 };

    static (VoiceOverride Tune, double[] Now) Make()
    {
        var now = new[] { 100.0 };
        return (new VoiceOverride(Saved, () => now[0]), now);
    }

    [Fact]
    public void Nothing_changes_unless_she_asks()
    {
        var (t, now) = Make();
        for (var i = 0; i < 50; i++)
        {
            now[0] += 1;
            Assert.Null(t.Next());
        }
    }

    [Fact]
    public void Values_are_clamped_and_scale_the_saved_voice()
    {
        var (t, _) = Make();
        t.Set(0.1, 9, false);
        var tune = t.Next()!;
        Assert.Equal(Math.Round(1.1 * 0.5, 3), (double)tune["pitch"]!);
        Assert.Equal(Math.Round(1.04 * 1.6, 3), (double)tune["tempo"]!);
        Assert.Equal(0.92, (double)tune["length"]!);
        t.Set(5, 0.1, false);
        tune = t.Next()!;
        Assert.Equal(2.0, (double)tune["pitch"]!);
        Assert.Equal(Math.Round(1.04 * 0.6, 3), (double)tune["tempo"]!);
    }

    [Fact]
    public void Override_lasts_three_replies()
    {
        var (t, _) = Make();
        t.Set(0.7, null, false);
        Assert.NotNull(t.Next());
        Assert.NotNull(t.Next());
        Assert.NotNull(t.Next());
        Assert.Null(t.Next());
    }

    [Fact]
    public void Override_lasts_ninety_seconds()
    {
        var (t, now) = Make();
        t.Set(0.7, null, false);
        now[0] += 89;
        Assert.NotNull(t.Next());
        now[0] += 2;
        Assert.Null(t.Next());
        Assert.Null(t.Next());
    }

    [Fact]
    public void Reset_clears_it_right_away()
    {
        var (t, _) = Make();
        t.Set(0.7, null, false);
        Assert.Equal("back to my normal voice", t.Set(null, null, true));
        Assert.Null(t.Next());
        t.Set(0.7, null, false);
        t.Set(null, null, false);
        Assert.Null(t.Next());
    }

    [Fact]
    public void Results_are_short_and_honest()
    {
        var (t, _) = Make();
        Assert.Equal("voice set: deeper, slower for the next replies", t.Set(0.7, 0.8, false));
        Assert.Equal("voice set: higher, faster for the next replies", t.Set(1.5, 1.3, false));
    }

    [Fact]
    public void Tool_refuses_in_text_channels()
    {
        var (t, _) = Make();
        var r = new ToolRig();
        r.Tools.Voice = new SelfVoice(t);
        var output = r.Call("set_voice", """{"pitch": 0.7}""");
        Assert.Contains("only for voice", output);
        Assert.Null(t.Next());
    }

    [Fact]
    public void Tool_sets_and_resets_in_voice_turns()
    {
        var (t, _) = Make();
        var r = new ToolRig();
        r.Tools.Voice = new SelfVoice(t);
        var ctx = ToolKit.Ctx();
        ctx.ViaVoice = true;
        Assert.Equal("voice set: deeper for the next replies", r.Call("set_voice", """{"pitch": 0.7}""", ctx));
        Assert.True(t.Active);
        Assert.Equal("back to my normal voice", r.Call("set_voice", """{"reset": true}""", ctx));
        Assert.False(t.Active);
    }

    [Fact]
    public void Switch_off_stops_her_changing_it()
    {
        var (t, _) = Make();
        var r = new ToolRig();
        r.Tools.Voice = new SelfVoice(t, () => false);
        var ctx = ToolKit.Ctx();
        ctx.ViaVoice = true;
        Assert.Contains("switched off", r.Call("set_voice", """{"pitch": 0.7}""", ctx));
        Assert.False(t.Active);
    }

    [Fact]
    public void Tool_is_offered_in_calls_and_on_voice_words_only()
    {
        var r = new ToolRig();
        Assert.Contains("set_voice", r.Names("hey cinder", voice: true));
        Assert.Contains("set_voice", r.Names("say penis in a deep voice"));
        Assert.Contains("set_voice", r.Names("talk like a baby"));
        Assert.DoesNotContain("set_voice", r.Names("what's for dinner"));
        Assert.True(Tools.VoiceAsk("whisper it"));
    }

    [Fact]
    public void Next_speak_uses_the_override_and_the_saved_file_stays_untouched()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vc" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "voice.json");
        File.WriteAllText(file, """{"pitch": 1.1, "tempo": 1.04, "length": 0.92}""");
        var before = File.ReadAllBytes(file);
        var tts = new TuneTts();
        var r = new VoiceRig();
        r.Vm.Tts = tts;
        var now = 100.0;
        r.Vm.Tune = new VoiceOverride(() => JsonNode.Parse(File.ReadAllText(file)) as JsonObject, () => now);
        try
        {
            r.Run(async () =>
            {
                await r.Vm.JoinVc(5);
                r.Link.Release.Set();
                await r.Vm.Speak("one");
                Assert.Null(tts.Tunes[0]);
                Assert.Equal("voice set: deeper for the next replies", r.Vm.ChangeVoice(0.7, null, false));
                for (var i = 0; i < 3; i++) await r.Vm.Speak("two");
                Assert.Equal(0.77, (double)tts.Tunes[1]!["pitch"]!);
                Assert.NotNull(tts.Tunes[3]);
                await r.Vm.Speak("six");
                Assert.Null(tts.Tunes[4]);
                await r.Vm.LeaveVc();
            });
            Assert.Equal(before, File.ReadAllBytes(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
