using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

[Collection("voice")]
public sealed class AvatarVoiceTests
{
    static byte[] Tone(double seconds, int rate = 48000, int amp = 12000, int freq = 440, int channels = 2)
    {
        var n = (int)(seconds * rate);
        var output = new byte[n * 2 * channels];
        for (var i = 0; i < n; i++)
        {
            var v = (short)(int)(amp * Math.Sin(2 * Math.PI * freq * i / rate));
            for (var c = 0; c < channels; c++) BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan((i * channels + c) * 2), v);
        }
        return output;
    }

    static byte[] Wav(byte[][] parts, int rate = 48000, int channels = 2) => Audio.Wav(parts.SelectMany(p => p).ToArray(), channels, 2, rate);

    static byte[] Silence(double seconds, int rate = 48000, int channels = 2) => new byte[(int)(seconds * rate) * 2 * channels];

    static AvatarBus FreshBus()
    {
        var h = new AvatarBus();
        Avatar.Bus = h;
        return h;
    }

    static List<JsonObject> Drain(AvatarSub sub)
    {
        var output = new List<JsonObject>();
        while (!sub.Empty) output.Add(sub.Take()!);
        return output;
    }

    static Task<byte[]> FakeTts(string text) => Task.FromResult(Wav([Tone(0.4), Silence(0.1)]));

    [Fact]
    public void Voice_publishes_speech_right_before_playback()
    {
        var r = new VoiceRig();
        var bus = FreshBus();
        var seen = new List<List<JsonObject>>();
        List<JsonObject> after = [];
        r.Run(async () =>
        {
            var sub = bus.Subscribe();
            r.Vm.Hold = 0;
            ((FakeTts)r.Vm.Tts!).Say = FakeTts;
            await r.Vm.JoinVc(5);
            r.Link.Around = async (path, inner) =>
            {
                seen.Add(Drain(sub));
                r.Link.Release.Set();
                await inner();
            };
            await r.Vm.Speak("haha that is so funny [laugh] okay. second bit here!");
            after = Drain(sub);
            await r.Vm.LeaveVc();
        });
        var first = seen[0];
        Assert.Equal(["speak"], first.Select(e => (string)e["type"]!));
        Assert.True((string)first[0]["emotion"]! == "laugh" && (string)first[0]["tag"]! == "laugh");
        var env = ((JsonArray)first[0]["env"]!).Select(x => (double)x!).ToList();
        Assert.True(env.Count > 20 && env.Max() > 0.9);
        Assert.True(Math.Abs((long)first[0]["start_ms"]! - Avatar.NowMs()) < 5000);
        Assert.All(seen[1], e => Assert.Equal("speak", (string)e["type"]!));
        Assert.Equal(["idle"], after.Select(e => (string)e["type"]!));
    }

    [Fact]
    public void Barge_in_publishes_idle()
    {
        var r = new VoiceRig();
        var bus = FreshBus();
        List<string> types = [];
        var played = 0;
        r.Run(async () =>
        {
            var sub = bus.Subscribe();
            r.Vm.Hold = 0;
            ((FakeTts)r.Vm.Tts!).Say = FakeTts;
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("one thing. and another thing after that one."));
            for (var i = 0; i < 50; i++)
            {
                await r.Sleep(0.01);
                if (r.Link.Played.Count > 0) break;
            }
            r.Vm.ShutUp();
            await r.WaitFor(task, 5);
            types = Drain(sub).Select(e => (string)e["type"]!).ToList();
            await r.Vm.LeaveVc();
            played = r.Link.Played.Count;
        });
        Assert.Equal(1, played);
        Assert.Equal(["speak", "idle"], types);
    }

    [Fact]
    public void Voice_listening_on_new_speaker()
    {
        var r = new VoiceRig();
        var bus = FreshBus();
        List<JsonObject> output = [];
        r.Run(async () =>
        {
            var sub = bus.Subscribe();
            await r.Vm.JoinVc(5);
            r.Vm.OnPcm(7, "mia", VoiceTests.Loud);
            r.Vm.OnPcm(7, "mia", VoiceTests.Loud);
            output = Drain(sub);
            await r.Vm.LeaveVc();
        });
        Assert.Equal([("listening", "mia")], output.Select(e => ((string)e["type"]!, (string)e["who"]!)));
    }
}
