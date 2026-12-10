using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[CollectionDefinition("voice", DisableParallelization = true)]
public class VoiceCollection
{
}

public sealed class AioEvent
{
    TaskCompletionSource<bool> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsSet => tcs.Task.IsCompleted;

    public void Set() => tcs.TrySetResult(true);

    public void Clear()
    {
        if (tcs.Task.IsCompleted) tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task Wait() => tcs.Task;
}

public sealed class FakeLink : IVoiceLink
{
    public readonly List<byte[]> Played = new();
    public int Stops;
    public bool Gone;
    public readonly AioEvent Release = new();
    public PcmSink? OnPcm;
    public Func<string, Func<Task>, Task>? Around;

    public Task Play(string path, CancellationToken ct = default) => Around != null ? Around(path, () => Inner(path)) : Inner(path);

    async Task Inner(string path)
    {
        Played.Add(File.ReadAllBytes(path));
        await Release.Wait();
    }

    public Task Stop()
    {
        Stops++;
        Release.Set();
        return Task.CompletedTask;
    }

    public Task Disconnect()
    {
        Gone = true;
        return Task.CompletedTask;
    }
}

public sealed class FakeTts : ITtsClient
{
    public Func<string, Task<byte[]>> Say = text => Task.FromResult(Py.Utf8("wav:" + text));

    public string Name => "tts";
    public Func<JsonObject?>? Tuning { get; set; }

    public Task<byte[]> Speak(string text, JsonObject? tune = null, CancellationToken ct = default) => Say(text);

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
}

public sealed class FakeWhisper(string text = "hi cinder") : IWhisperClient
{
    public string Text = text;
    public readonly List<byte[]> Got = new();

    public string Name => "whisper";

    public Task<string> Transcribe(byte[] wav, CancellationToken ct = default)
    {
        Got.Add(wav);
        return Task.FromResult(Text);
    }

    public Task Load(CancellationToken ct = default) => Task.CompletedTask;

    public Task Unload(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
}

public sealed class TClock
{
    public double T;

    public double Call() => T;
}

public sealed class VoiceRig
{
    public readonly Vloop V = new();
    public readonly FakeLink Link = new();
    public readonly TClock Clock = new();
    public readonly VoiceManager Vm;

    public VoiceRig(double rng = 0.9, IWhisperClient? whisper = null)
    {
        Avatar.Bus = new AvatarBus();
        Vm = new VoiceManager(V.Platform, tts: new FakeTts(), whisper: whisper, connector: (ch, onPcm) =>
        {
            Link.OnPcm = onPcm;
            return Task.FromResult<IVoiceLink>(Link);
        }, rng: () => rng, clock: Clock.Call, tick: 0.01, tapeOff: true);
        Vm.Record = (_, _, _) => { };
    }

    public string Out => string.Join("\n", V.Out.Lines);

    public void Run(Func<Task> body) => V.Run(body);

    public Task Sleep(double s) => V.Clock.Sleep(s);

    public void Talk(long userId, string name, int ms, double start = 0.5, byte[]? frame = null)
    {
        Clock.T = start;
        for (var i = 0; i < ms / 20; i++)
        {
            Clock.T += 0.02;
            Link.OnPcm!(userId, name, frame ?? VoiceTests.Loud);
        }
    }

    public Task WaitFor(Task task, double s) => V.Clock.WaitFor(_ => task, s);
}

[Collection("voice")]
public partial class VoiceTests
{
    public static readonly byte[] Magic = [0xfa, 0xfa];
    public static readonly byte[] Loud = Frame(3000);
    public static readonly byte[] Quiet = Frame(0);

    static byte[] Frame(short v)
    {
        var b = new byte[1920 * 2];
        for (var i = 0; i < 1920; i++) BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(i * 2), v);
        return b;
    }

    public static byte[] Times(byte[] b, int n) => Enumerable.Repeat(b, n).SelectMany(x => x).ToArray();

    static byte[] B(string s) => Py.Utf8(s);

    static byte[] Cat(params byte[][] parts) => parts.SelectMany(x => x).ToArray();

    [Fact]
    public void Segmenter_cuts_after_silence()
    {
        var seg = new Segmenter(minMs: 100);
        Assert.True(seg.Feed(1, "mia", Times(Loud, 10), 0.0));
        Assert.False(seg.Feed(1, "mia", Times(Loud, 10), 0.2));
        Assert.Empty(seg.Poll(0.5));
        var output = seg.Poll(1.0);
        Assert.True(output.Count == 1 && output[0].UserId == 1 && output[0].Name == "mia");
        Assert.False(seg.Speaking());
    }

    [Fact]
    public void Segmenter_ignores_quiet_and_blips()
    {
        var seg = new Segmenter(minMs: 300);
        Assert.False(seg.Feed(1, "mia", Times(Quiet, 50), 0.0));
        seg.Feed(1, "mia", Loud, 0.0);
        Assert.Empty(seg.Poll(1.0));
    }

    [Fact]
    public void To_wav_is_mono_wav()
    {
        var data = Voice.ToWav(Loud);
        Assert.Equal(B("RIFF"), data[..4]);
    }

    [Fact]
    public void Join_leave()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            Assert.True(r.Vm.Connected && r.Vm.ChannelId == 5);
            await r.Vm.LeaveVc();
            Assert.True(!r.Vm.Connected && r.Link.Gone);
        });
    }

    [Fact]
    public void Speak_plays_tts()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            Assert.True(r.Link.Played.Count == 1 && r.Link.Played[0].SequenceEqual(B("wav:hello")) && r.Vm.Talking);
            r.Link.Release.Set();
            await task;
            Assert.False(r.Vm.Talking);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Barge_in_stops_playback()
    {
        var r = new VoiceRig(rng: 0.9);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 1000);
            await r.WaitFor(task, 1);
            Assert.Equal(1, r.Link.Stops);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Short_blips_dont_interrupt()
    {
        var r = new VoiceRig(rng: 0.9);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 300);
            r.Talk(2, "bo", 300, start: 2.0);
            r.Talk(2, "bo", 300, start: 4.0);
            r.Talk(3, "mia", 2000, start: 0.0, frame: Quiet);
            await r.Sleep(0.05);
            Assert.True(r.Link.Stops == 0 && r.Vm.Talking);
            r.Link.Release.Set();
            await task;
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Grace_period_ignores_early_speech()
    {
        var r = new VoiceRig(rng: 0.9);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Vm.BargeMs = 300;
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 380, start: 0.0);
            await r.Sleep(0.05);
            Assert.Equal(0, r.Link.Stops);
            r.Link.Release.Set();
            await task;
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Stubborn_keeps_talking()
    {
        var r = new VoiceRig(rng: 0.0);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 3000);
            await r.Sleep(0.05);
            Assert.True(r.Link.Stops == 0 && r.Vm.Talking && r.Vm.StubbornNow);
            r.Link.Release.Set();
            await task;
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Urgent_words_stop_her_when_she_decides_to_listen()
    {
        var whisper = new FakeWhisper("cinder wait");
        var r = new VoiceRig(rng: 0.9, whisper: whisper);
        r.Vm.SetListener((u, n, t, d, s, q) => Task.CompletedTask);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 1000);
            r.Clock.T = 5.0;
            await r.WaitFor(task, 1);
            Assert.Equal(1, r.Link.Stops);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Speak_skips_empty()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await r.Vm.Speak("\U0001F600 **");
            Assert.Empty(r.Link.Played);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Speak_cleans_text()
    {
        var r = new VoiceRig();
        r.Vm.Namer = id => id == 5 ? "Mia" : null;
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var task = Aio.Spawn(() => r.Vm.Speak("hi <@5> \U0001F600"));
            await r.Sleep(0.05);
            r.Link.Release.Set();
            await task;
            Assert.Single(r.Link.Played);
            Assert.Equal(B("wav:hi Mia"), r.Link.Played[0]);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Shutdown_voice_leaves()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            await Voice.ShutdownVoice(r.Vm, r.V.Platform);
            Assert.True(!r.Vm.Connected && r.Link.Gone);
            await Voice.ShutdownVoice(r.Vm, r.V.Platform);
        });
    }

    sealed class StaleGuild : IGuildVoice
    {
        public string? MyVoiceChannel { get; set; } = "general";
        public bool HasVoiceClient { get; set; }
        public readonly List<object?> Changed = new();

        public Task LeaveVoice()
        {
            Changed.Add(null);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Drop_stale_voice()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            var guild = new StaleGuild();
            Assert.True(await Voice.DropStaleVoice(guild, r.Vm, r.V.Out));
            Assert.Equal([null], guild.Changed);
            guild.HasVoiceClient = true;
            Assert.False(await Voice.DropStaleVoice(guild, r.Vm, r.V.Out));
            guild.HasVoiceClient = false;
            guild.MyVoiceChannel = null;
            Assert.False(await Voice.DropStaleVoice(guild, r.Vm, r.V.Out));
        });
    }

    [Fact]
    public void Utterance_reaches_listener()
    {
        var whisper = new FakeWhisper();
        var r = new VoiceRig(whisper: whisper);
        var heard = new List<(long, string, string, bool)>();
        r.Vm.SetListener((u, n, t, d, s, q) =>
        {
            heard.Add((u, n, t, d));
            return Task.CompletedTask;
        });
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.OnPcm!(3, "mia", Times(Loud, 20));
            r.Clock.T = 1.0;
            await r.Sleep(0.1);
            Assert.Equal([(3L, "mia", "hi cinder", true)], heard);
            await r.Vm.LeaveVc();
        });
    }

    sealed class FakeSession(bool ready = true, bool boom = false) : IDaveSession
    {
        public bool Ready { get; set; } = ready;
        public string? Status { get; set; }
        public object? Epoch { get; set; }
        public readonly List<(long, object, byte[])> Calls = new();

        public byte[] Decrypt(long userId, object media, byte[] payload)
        {
            Calls.Add((userId, media, payload));
            if (boom) throw new ValueError("bad tag");
            return B("opus");
        }
    }

    sealed class FakeConn(IDaveSession? session = null, long version = 1) : IDaveConn
    {
        public IDaveSession? DaveSession { get; } = session;
        public long DaveProtocolVersion { get; } = version;
        public int PendingTransitions { get; set; }
    }

    static Dictionary<long, long> Ids(params (long, long)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void Dave_passthrough_without_session()
    {
        var dave = new Dave(new FakeConn(null, 0), Ids((7, 3)), "audio", output: new CaptureOutput());
        Assert.Equal(B("plain"), dave.Invoke(7, B("plain")));
        Assert.True(dave.Plain == 1 && dave.Failed == 0);
    }

    [Fact]
    public void Dave_decrypts_when_ready()
    {
        var output = new CaptureOutput();
        var session = new FakeSession();
        var dave = new Dave(new FakeConn(session), Ids((7, 3)), "audio", output: output);
        Assert.Equal(B("opus"), dave.Invoke(7, Cat(B("secret"), Magic)));
        Assert.Single(session.Calls);
        Assert.True(session.Calls[0].Item1 == 3 && (string)session.Calls[0].Item2 == "audio" && session.Calls[0].Item3.SequenceEqual(Cat(B("secret"), Magic)));
        Assert.Equal(1, dave.Ok);
        Assert.Contains("dave ready", string.Join("\n", output.Lines));
    }

    [Fact]
    public void Dave_leaves_silence_alone()
    {
        var session = new FakeSession();
        var dave = new Dave(new FakeConn(session), Ids((7, 3)), "audio", output: new CaptureOutput());
        Assert.Equal(Voice.Silence, dave.Invoke(7, Voice.Silence));
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void Dave_failure_is_counted_and_silenced()
    {
        var clock = new TClock();
        var output = new CaptureOutput();
        var dave = new Dave(new FakeConn(new FakeSession(boom: true)), Ids((7, 3)), "audio", clock: clock.Call, output: output);
        Assert.Equal(Voice.Silence, dave.Invoke(7, Cat(B("x"), Magic)));
        Assert.Equal(Voice.Silence, dave.Invoke(7, Cat(B("x"), Magic)));
        Assert.Equal(Voice.Silence, dave.Invoke(9, Cat(B("x"), Magic)));
        Assert.Equal(3, dave.Failed);
        var text = string.Join("\n", output.Lines);
        Assert.True(Count(text, "dave decrypt failed") == 1 && text.Contains("bad tag"));
    }

    static int Count(string text, string bit) => (text.Length - text.Replace(bit, "").Length) / bit.Length;

    [Fact]
    public void Dave_not_ready_drops_everything_but_silence()
    {
        var dave = new Dave(new FakeConn(new FakeSession(ready: false)), Ids((7, 3)), "audio", output: new CaptureOutput());
        Assert.Equal(Voice.Silence, dave.Invoke(7, Cat(B("x"), Magic)));
        Assert.Equal(Voice.Silence, dave.Invoke(7, B("looks plain")));
        Assert.Equal(Voice.Silence, dave.Invoke(7, Voice.Silence));
        Assert.True(dave.Failed == 2 && dave.Plain == 1);
    }

    [Fact]
    public void Dave_negotiated_without_session_drops()
    {
        var dave = new Dave(new FakeConn(null, 1), Ids((7, 3)), "audio", output: new CaptureOutput());
        Assert.Equal(Voice.Silence, dave.Invoke(7, B("x")));
        Assert.Equal(1, dave.Failed);
    }

    [Fact]
    public void Dave_ready_transition_starts_decrypting()
    {
        var output = new CaptureOutput();
        var session = new FakeSession(ready: false);
        var dave = new Dave(new FakeConn(session), Ids((7, 3)), "audio", output: output);
        Assert.Equal(Voice.Silence, dave.Invoke(7, Cat(B("x"), Magic)));
        session.Ready = true;
        Assert.Equal(B("opus"), dave.Invoke(7, Cat(B("x"), Magic)));
        Assert.True(dave.Ok == 1 && dave.Failed == 1);
        Assert.Contains("dave ready, decrypting", string.Join("\n", output.Lines));
    }

    [Fact]
    public void Decode_error_survives()
    {
        var output = new CaptureOutput();
        var decoder = new DecodeGuard(packet => (string)packet == "bad" ? throw new ValueError("corrupted stream") : (packet, B("pcm")));
        var dave = new Dave(new FakeConn(null, 0), Ids(), "audio", output: output);
        Voice.GuardDecode(decoder, dave.OpusFailed);
        Voice.GuardDecode(decoder, dave.OpusFailed);
        var good = decoder.Decode("good");
        Assert.True((string)good.Packet == "good" && good.Pcm.SequenceEqual(B("pcm")));
        var bad = decoder.Decode("bad");
        Assert.True((string)bad.Packet == "bad" && bad.Pcm.SequenceEqual(Voice.QuietFrame));
        bad = decoder.Decode("bad");
        Assert.True((string)bad.Packet == "bad" && bad.Pcm.SequenceEqual(Voice.QuietFrame));
        Assert.Equal(2, dave.BadOpus);
        Assert.Contains("bad_opus=2", dave.Summary());
        Assert.Equal(1, Count(string.Join("\n", output.Lines), "opus decode failed"));
    }

    [Fact]
    public void Rejoin_resets_counts()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.OnPcm!(3, "mia", Quiet);
            Assert.Equal(new Dictionary<string, long> { ["mia"] = 1 }, r.Vm.Counts);
            await r.Vm.JoinVc(6);
            Assert.Empty(r.Vm.Counts);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Patch_dave_wraps_transport_decrypt()
    {
        var decryptor = new RtpDecryptor(_ => Cat(B("secret"), Magic));
        Voice.PatchDave(decryptor, new Dave(new FakeConn(new FakeSession()), Ids((7, 3)), "audio", output: new CaptureOutput()));
        Assert.Equal(B("opus"), decryptor.DecryptRtp(new RtpPacket(7)));
    }

    [Fact]
    public void Logs_voice_path()
    {
        var whisper = new FakeWhisper();
        var r = new VoiceRig(whisper: whisper);
        r.Vm.SetListener((u, n, t, d, s, q) => Task.CompletedTask);
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.OnPcm!(3, "mia", Times(Loud, 20));
            r.Clock.T = 1.0;
            await r.Sleep(0.1);
            var task = Aio.Spawn(() => r.Vm.Speak("hello"));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 1000, start: r.Clock.T + 0.5);
            await r.WaitFor(task, 1);
            await r.Vm.LeaveVc("test");
        });
        foreach (var bit in new[] { "packets mia=", "utterance from mia", "whisper heard mia: 'hi cinder'", "tts start", "tts done", "playing", "bo talked over me for 900 ms, shutting up", "done playing", "leaving 5 (test)" })
            Assert.True(r.Out.Contains(bit), bit);
    }

    [Fact]
    public void Debug_logging_off_by_default()
    {
        Assert.False(Voice.DebugLogging(new Env(new Dictionary<string, string>())));
    }

    [Fact]
    public void Debug_logging_hides_secrets()
    {
        var output = new CaptureOutput();
        var before = Voice.DebugSink;
        try
        {
            Assert.True(Voice.DebugLogging(new Env(new Dictionary<string, string> { ["VOICE_DEBUG"] = "1" }), output));
            Voice.DebugSink!("discord.gateway", "frame op 4 secret_key [1, 2]");
            Voice.DebugSink!("discord.gateway", "MLS commit processed");
            var text = string.Join("\n", output.Lines);
            Assert.True(text.Contains("MLS commit processed") && !text.Contains("secret_key"));
        }
        finally
        {
            Voice.DebugSink = before;
        }
    }

    [Fact]
    public void Count_dave_ops()
    {
        var got = new List<long>();
        var ws = new OpTap(msg =>
        {
            got.Add(Py.Int(PyJson.ToPlain(msg["op"])));
            return Task.CompletedTask;
        }, msg =>
        {
            got.Add(msg[2]);
            return Task.CompletedTask;
        });
        var seen = new Dictionary<long, long>();
        Voice.CountDaveOps(ws, seen);
        Voice.CountDaveOps(ws, seen);
        new Vloop().Run(async () =>
        {
            await ws.Json(new JsonObject { ["op"] = 2 });
            await ws.Json(new JsonObject { ["op"] = 24 });
            await ws.Binary([0, 1, 29, 9]);
            await ws.Binary([0, 2, 29]);
        });
        Assert.Equal(new Dictionary<long, long> { [24] = 1, [29] = 2 }, seen);
        Assert.Equal([2L, 24, 29, 29], got);
    }

    [Fact]
    public void Summary_shows_session_state()
    {
        var session = new FakeSession(ready: false) { Status = "pending", Epoch = 3L };
        var conn = new FakeConn(session) { PendingTransitions = 1 };
        var line = new Dave(conn, Ids(), "audio", output: new CaptureOutput()).Summary();
        Assert.Contains("v1 ready=False status=pending epoch=3 pending=1", line);
    }

    [Fact]
    public void Dave_strips_rtp_padding()
    {
        var session = new FakeSession();
        var dave = new Dave(new FakeConn(session), Ids((7, 3)), "audio", output: new CaptureOutput());
        Assert.Equal(B("opus"), dave.Invoke(new RtpPacket(7, Padding: true), Cat(B("secret"), Magic, [0, 0, 3])));
        Assert.Equal(Cat(B("secret"), Magic), session.Calls.Single().Item3);
        Assert.True(dave.Unpadded == 1 && dave.Failed == 0);
    }

    [Fact]
    public void Dave_passes_unencrypted_frames()
    {
        var session = new FakeSession();
        var dave = new Dave(new FakeConn(session), Ids((7, 3)), "audio", output: new CaptureOutput());
        var big = Cat([0x78], Times(B("o"), 60));
        Assert.Equal(big, dave.Invoke(new RtpPacket(7, Padding: false), big));
        Assert.Equal(new byte[] { 0x78, 0x01 }, dave.Invoke(new RtpPacket(7, Padding: false), [0x78, 0x01]));
        Assert.True(session.Calls.Count == 0 && dave.Raw == 2 && dave.RawSmall == 1);
        Assert.Contains("raw=2 raw_small=1", dave.Summary());
    }

    [Fact]
    public void Dave_counts_failures_per_user()
    {
        var dave = new Dave(new FakeConn(new FakeSession(boom: true)), Ids((7, 3), (8, 4)), "audio", output: new CaptureOutput());
        dave.Invoke(new RtpPacket(7, Padding: false), Cat(B("x"), Magic));
        dave.Invoke(new RtpPacket(7, Padding: false), Cat(B("x"), Magic));
        dave.Invoke(new RtpPacket(8, Padding: false), Cat(B("x"), Magic));
        Assert.Contains("failed_by_user=3:2,4:1", dave.Summary());
    }

    [Fact]
    public void Dave_debug_samples_raw_frames()
    {
        var output = new CaptureOutput();
        var dave = new Dave(new FakeConn(new FakeSession()), Ids((7, 3)), "audio", debug: true, output: output);
        dave.Invoke(new RtpPacket(7, Padding: true), Cat([0x78], B("abc")));
        Assert.Contains("raw frame ssrc=7 len=4 pad=True", string.Join("\n", output.Lines));
    }

    [Fact]
    public void Unpad()
    {
        Assert.Equal(B("abc"), Voice.Unpad(Cat(B("abc"), [0, 2])));
        Assert.Equal(Cat(B("abc"), [0]), Voice.Unpad(Cat(B("abc"), [0])));
        Assert.Equal(Cat(B("ab"), [9]), Voice.Unpad(Cat(B("ab"), [9])));
    }

    [Fact]
    public void Segmenter_keeps_a_bit_before_the_start()
    {
        var seg = new Segmenter(minMs: 20, prerollMs: 40);
        for (var i = 0; i < 5; i++) seg.Feed(1, "mia", Quiet, 0.0);
        seg.Feed(1, "mia", Loud, 0.0);
        var output = seg.Poll(5.0);
        Assert.Equal(Quiet.Length * 2 + Loud.Length, output[0].Pcm.Length);
    }

    [Fact]
    public void Segmenter_blip_after_preroll_still_dropped()
    {
        var seg = new Segmenter(minMs: 300, prerollMs: 300);
        seg.Feed(1, "mia", Times(Quiet, 50), 0.0);
        seg.Feed(1, "mia", Loud, 0.0);
        Assert.Empty(seg.Poll(5.0));
    }

    [Fact]
    public void To_wav_is_16k_normalised_and_padded()
    {
        var quietTalk = Times(Frame(300), 10);
        var wav = Voice.ToWav(quietTalk);
        Assert.Equal((16000u, (ushort)1), (BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(24)), BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22))));
        var frames = wav[44..];
        var samples = Enumerable.Range(0, frames.Length / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(frames.AsSpan(i * 2))).ToArray();
        Assert.True(samples.Max() >= 6000);
        Assert.True(samples.Take(100).All(s => s == 0));
        Assert.Equal(4000 * 2 + 3200, samples.Length);
    }

    [Fact]
    public void Tape_keeps_last_few()
    {
        var tmp = Directory.CreateTempSubdirectory("cinder-voice-");
        try
        {
            var t = 1.0;
            var tape = new Tape(Path.Join(tmp.FullName, "dbg"), keep: 2, clock: () => t, output: new CaptureOutput());
            for (var i = 0; i < 4; i++)
            {
                t = 1.0 + i;
                tape.Save("m/ia", B("RIFF"), Py.F("hi %d", i));
            }
            var names = Directory.GetFiles(Path.Join(tmp.FullName, "dbg")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["3000-m_ia.txt", "3000-m_ia.wav", "4000-m_ia.txt", "4000-m_ia.wav"], names);
            Assert.Equal("hi 3", File.ReadAllText(Path.Join(tmp.FullName, "dbg", "4000-m_ia.txt")));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void Make_tape_only_with_debug()
    {
        Assert.Null(Voice.MakeTape(new Env(new Dictionary<string, string>())));
        Assert.Equal("/x", Voice.MakeTape(new Env(new Dictionary<string, string> { ["VOICE_DEBUG"] = "1", ["VOICE_DEBUG_DIR"] = "/x" }))!.Folder);
    }

    [Fact]
    public void Who_gets_an_answer()
    {
        var whisper = new FakeWhisper("what time is it");
        var r = new VoiceRig(whisper: whisper);
        var heard = new List<(bool, bool, bool)>();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Vm.SetListener((u, n, t, d, s, q) =>
            {
                heard.Add((d, s, q));
                return Task.CompletedTask;
            });
            var longPcm = Times(Loud, 80);
            r.Vm.Crowd = () => 2;
            await r.Vm.Handle(3, "mia", longPcm);
            r.Vm.Crowd = () => 5;
            r.Vm.LastSpoke = r.Clock.T - 5;
            await r.Vm.Handle(3, "mia", longPcm);
            r.Vm.Answered = 3;
            await r.Vm.Handle(3, "mia", longPcm);
            r.Vm.LastSpoke = r.Clock.T - 20;
            await r.Vm.Handle(3, "mia", longPcm);
            await r.Vm.Handle(3, "mia", Times(Loud, 20));
            whisper.Text = "cinder?";
            await r.Vm.Handle(3, "mia", Times(Loud, 20));
            whisper.Text = "";
            await r.Vm.Handle(3, "mia", longPcm);
            Assert.Equal([(false, true, true), (false, false, true), (true, false, false), (true, false, false), (false, false, true), (true, false, false)], heard);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Seven_replies_a_minute_unless_named()
    {
        var whisper = new FakeWhisper("so anyway what now");
        var r = new VoiceRig(whisper: whisper);
        var heard = new List<(bool, bool)>();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Vm.SetListener((u, n, t, d, s, q) =>
            {
                heard.Add((d, q));
                return Task.CompletedTask;
            });
            r.Vm.Replies = [r.Clock.T - 55, r.Clock.T - 50, r.Clock.T - 45, r.Clock.T - 40, r.Clock.T - 30, r.Clock.T - 10, r.Clock.T - 1];
            r.Vm.LastSpoke = r.Clock.T - 1;
            await r.Vm.Handle(3, "mia", Times(Loud, 80));
            whisper.Text = "cinder what now";
            await r.Vm.Handle(3, "mia", Times(Loud, 80));
            r.Clock.T += 15;
            whisper.Text = "so anyway what now";
            await r.Vm.Handle(3, "mia", Times(Loud, 80));
            Assert.Equal([(false, true), (true, false), (false, true)], heard);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Reply_survives_other_speakers_but_not_age()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.Release.Set();
            r.Vm.LatestBy = new() { ["joe"] = 9, ["bo"] = 10 };
            r.Clock.T = 10;
            Voice.Turn.Value = new VoiceTurn { Seq = 1, Name = "mia", User = 3, Heard = 0 };
            await r.Vm.Speak("still on time");
            Assert.Single(r.Link.Played);
            r.Clock.T = 15;
            Voice.Turn.Value = new VoiceTurn { Seq = 2, Name = "mia", User = 3, Heard = 0 };
            await r.Vm.Speak("way too late");
            Assert.Single(r.Link.Played);
            await r.Vm.LeaveVc();
        });
        Assert.Contains("dropped: reply to mia, older than 14s", r.Out);
    }

    [Fact]
    public void Stale_reply_is_dropped()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Vm.Latest = 2;
            r.Vm.LatestBy = new() { ["mia"] = 2 };
            Voice.Turn.Value = new VoiceTurn { Seq = 1, Name = "mia" };
            await r.Vm.Speak("old answer");
            Assert.Empty(r.Link.Played);
            Voice.Turn.Value = new VoiceTurn { Seq = 2, Name = "mia" };
            var task = Aio.Spawn(() => r.Vm.Speak("new answer"));
            await r.Sleep(0.05);
            r.Link.Release.Set();
            await task;
            Assert.Equal(B("wav:new answer"), r.Link.Played.Single());
            await r.Vm.LeaveVc();
        });
        Assert.Contains("dropped: reply to mia, mia said something newer to me", r.Out);
    }

    [Fact]
    public void Only_one_reply_waits()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            var first = Aio.Spawn(() => r.Vm.Speak("one"));
            await r.Sleep(0.02);
            var second = Aio.Spawn(() => r.Vm.Speak("two"));
            var third = Aio.Spawn(() => r.Vm.Speak("three"));
            await r.Sleep(0.02);
            r.Link.Release.Set();
            await r.WaitFor(Task.WhenAll(first, second, third), 1);
            Assert.Equal([B("wav:one"), B("wav:three")], r.Link.Played);
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Waits_while_someone_talks()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.OnPcm!(3, "mia", Loud);
            var task = Aio.Spawn(() => r.Vm.Speak("hi"));
            await r.Sleep(0.05);
            Assert.Empty(r.Link.Played);
            r.Vm.Segmenter.Users.Clear();
            await r.Sleep(0.05);
            Assert.Empty(r.Link.Played);
            r.Clock.T += 0.8;
            await r.Sleep(0.05);
            Assert.Equal([B("wav:hi")], r.Link.Played);
            r.Link.Release.Set();
            await task;
            await r.Vm.LeaveVc();
        });
    }

    [Fact]
    public void Parts_play_in_order_and_barge_cuts_the_rest()
    {
        var r = new VoiceRig();
        r.Run(async () =>
        {
            await r.Vm.JoinVc(5);
            r.Link.Release.Set();
            Voice.Turn.Value = new VoiceTurn { Seq = 0, Name = "mia", End = 0.0, Cut = 0.5, Heard = 1.0 };
            await r.Vm.Speak("Sure thing. I can do that. Give me a sec.");
            Assert.Equal([B("wav:Sure thing. I can do that."), B("wav:Give me a sec.")], r.Link.Played);
            r.Link.Played.Clear();
            r.Link.Release.Clear();
            Voice.Turn.Value = null;
            var task = Aio.Spawn(() => r.Vm.Speak("Sure thing. I can do that. Give me a sec."));
            await r.Sleep(0.05);
            r.Talk(2, "bo", 1000, start: r.Clock.T + 0.5);
            await r.WaitFor(task, 1);
            Assert.Equal([B("wav:Sure thing. I can do that.")], r.Link.Played);
            await r.Vm.LeaveVc();
        });
        Assert.True(r.Out.Contains("turn mia:") && r.Out.Contains("total"));
    }

    [Fact]
    public void Debug_tape_saves_utterances()
    {
        var tmp = Directory.CreateTempSubdirectory("cinder-voice-");
        try
        {
            var r = new VoiceRig(whisper: new FakeWhisper());
            r.Vm.SetListener((u, n, t, d, s, q) => Task.CompletedTask);
            r.Run(async () =>
            {
                await r.Vm.JoinVc(5);
                r.Vm.Tape = new Tape(tmp.FullName, output: r.V.Out);
                await r.Vm.Handle(3, "mia", Times(Loud, 20));
                Assert.Equal([".txt", ".wav"], Directory.GetFiles(tmp.FullName).Select(Path.GetExtension).Order(StringComparer.Ordinal).ToList());
                await r.Vm.LeaveVc();
            });
        }
        finally
        {
            tmp.Delete(true);
        }
    }
}
