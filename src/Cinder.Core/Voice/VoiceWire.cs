using System.Text.Json.Nodes;

namespace Cinder.Core;

public interface IDaveSession
{
    bool Ready { get; }

    string? Status => null;

    object? Epoch => null;

    byte[] Decrypt(long userId, object media, byte[] payload);
}

public interface IDaveConn
{
    IDaveSession? DaveSession { get; }

    long DaveProtocolVersion { get; }

    int PendingTransitions => 0;

    DaveStats? Stats => null;
}

public sealed record DaveStats(bool On, long Version, bool Ready, long Ok, long Plain, long Failed, long MissingKey, int Users);

public sealed record RtpPacket(long Ssrc, bool? Padding = null, bool? Extended = null)
{
    public bool Bare { get; init; }

    public static implicit operator RtpPacket(long ssrc) => new(ssrc) { Bare = true };
}

public sealed class Dave
{
    readonly IOutput output;
    readonly Every warn;
    readonly Every opusWarn;

    public Dave(IDaveConn conn, IReadOnlyDictionary<long, long> ids, object audio, Func<double>? clock = null, bool debug = false, IOutput? output = null)
    {
        Conn = conn;
        Ids = ids;
        AudioKind = audio;
        Debug = debug;
        this.output = output ?? ConsoleOutput.Instance;
        var c = clock ?? SystemClock.Instance.Monotonic;
        warn = new Every(5, c);
        opusWarn = new Every(5, c);
    }

    public IDaveConn Conn { get; }
    public IReadOnlyDictionary<long, long> Ids { get; }
    public object AudioKind { get; }
    public bool Debug { get; }
    public long Ok { get; set; }
    public long Plain { get; set; }
    public long Failed { get; set; }
    public long BadOpus { get; set; }
    public long Unpadded { get; set; }
    public long Raw { get; set; }
    public long RawSmall { get; set; }
    public Dictionary<long, long> PerUser { get; } = new();
    public int Samples { get; set; }
    public bool WasReady { get; set; }

    public bool Ready => Conn.DaveSession is { Ready: true };

    public string Line()
    {
        DaveStats? stats;
        try
        {
            stats = Conn.Stats;
        }
        catch (Exception)
        {
            stats = null;
        }
        if (stats == null) return Summary();
        if (!stats.On) return "dave off, plain audio";
        var epoch = Conn.DaveSession?.Epoch;
        return Py.F("dave v%d ready=%s%s users=%d ok=%d plain=%d failed=%d missing_key=%d", stats.Version, stats.Ready ? "True" : "False",
            epoch != null ? Py.F(" epoch=%s", epoch) : "", stats.Users, stats.Ok, stats.Plain, stats.Failed, stats.MissingKey);
    }

    public JsonObject Info()
    {
        DaveStats? stats;
        try
        {
            stats = Conn.Stats;
        }
        catch (Exception)
        {
            stats = null;
        }
        if (stats == null)
            return new JsonObject { ["ready"] = Ready, ["ok"] = Ok, ["failed"] = Failed, ["plain"] = Plain, ["bad_opus"] = BadOpus, ["text"] = Summary() };
        return new JsonObject
        {
            ["on"] = stats.On,
            ["version"] = stats.Version,
            ["ready"] = stats.On && stats.Ready,
            ["ok"] = stats.Ok,
            ["failed"] = stats.Failed,
            ["plain"] = stats.Plain,
            ["missing_key"] = stats.MissingKey,
            ["bad_opus"] = BadOpus,
            ["text"] = Line(),
        };
    }

    public string Summary()
    {
        var session = Conn.DaveSession;
        var ops = string.Join(",", Voice.OpsSeen.OrderBy(kv => kv.Key).Select(kv => Py.F("%d:%d", kv.Key, kv.Value)));
        var users = string.Join(",", PerUser.OrderBy(kv => kv.Key).Select(kv => Py.F("%s:%d", kv.Key, kv.Value)));
        return Py.F("dave v%s ready=%s status=%s epoch=%s pending=%d ops=%s ok=%d plain=%d failed=%d bad_opus=%d unpadded=%d raw=%d raw_small=%d failed_by_user=%s",
            Conn.DaveProtocolVersion, session != null && session.Ready, session?.Status, session?.Epoch, Conn.PendingTransitions,
            ops.Length > 0 ? ops : "none", Ok, Plain, Failed, BadOpus, Unpadded, Raw, RawSmall, users.Length > 0 ? users : "none");
    }

    public void OpusFailed(Exception err)
    {
        BadOpus++;
        if (opusWarn.Ready()) Voice.Log(output, Py.F("opus decode failed (%d so far): %s", BadOpus, Voice.Show(err)));
    }

    public byte[] Fail(string why, long? userId = null)
    {
        Failed++;
        if (userId is { } u) PerUser[u] = PerUser.GetValueOrDefault(u) + 1;
        if (warn.Ready()) Voice.Log(output, Py.F("dave decrypt failed (%d so far): %s", Failed, why));
        return Voice.Silence;
    }

    public void Sample(RtpPacket packet, byte[] payload)
    {
        if (!Debug || Samples >= 20) return;
        Samples++;
        Voice.Log(output, Py.F("raw frame ssrc=%s len=%d pad=%s ext=%s head=%s tail=%s",
            packet.Ssrc, payload.Length, packet.Bare ? null : packet.Padding, packet.Bare ? null : packet.Extended,
            Py.Hex(payload[..Math.Min(4, payload.Length)]), Py.Hex(payload[Math.Max(0, payload.Length - 4)..])));
    }

    public byte[] Invoke(RtpPacket packet, byte[] payload)
    {
        var ssrc = packet.Ssrc;
        var session = Conn.DaveSession;
        if (payload.AsSpan().SequenceEqual(Voice.Silence) || Conn.DaveProtocolVersion == 0)
        {
            Plain++;
            return payload;
        }
        if (session == null || !session.Ready) return Fail("session not ready yet");
        if (!WasReady)
        {
            WasReady = true;
            Voice.Log(output, "dave ready, decrypting");
        }
        if (!Ids.TryGetValue(ssrc, out var userId)) return Fail(Py.F("no user for ssrc %s", ssrc));
        if (packet.Padding == true && !payload.AsSpan().EndsWith(Voice.Marker))
        {
            var trimmed = Voice.Unpad(payload);
            if (trimmed.AsSpan().EndsWith(Voice.Marker))
            {
                Unpadded++;
                payload = trimmed;
            }
        }
        if (!payload.AsSpan().EndsWith(Voice.Marker))
        {
            Raw++;
            if (payload.Length <= 8) RawSmall++;
            Sample(packet, payload);
            return payload;
        }
        byte[] clear;
        try
        {
            clear = session.Decrypt(userId, AudioKind, payload);
        }
        catch (Exception e)
        {
            return Fail(Voice.Show(e), userId);
        }
        Ok++;
        return clear;
    }
}

public sealed class DecodeGuard(Func<object, (object Packet, byte[] Pcm)> decode)
{
    public Func<object, (object Packet, byte[] Pcm)> Decode { get; set; } = decode;
    public Action<Exception>? Hook { get; set; }
    public bool Guarded { get; set; }
}

public sealed class OpTap(Func<JsonObject, Task> json, Func<byte[], Task> binary)
{
    public Func<JsonObject, Task> Json { get; set; } = json;
    public Func<byte[], Task> Binary { get; set; } = binary;
    public bool Counting { get; set; }
}

public sealed class RtpDecryptor(Func<RtpPacket, byte[]> decrypt)
{
    public Func<RtpPacket, byte[]> DecryptRtp { get; set; } = decrypt;
}

public interface IGuildVoice
{
    string? MyVoiceChannel { get; }

    bool HasVoiceClient { get; }

    Task LeaveVoice();
}

public static partial class Voice
{
    public static Dictionary<long, long> OpsSeen { get; set; } = new();

    public static Action<string, string>? DebugSink { get; set; }

    public static byte[] Unpad(byte[] payload)
    {
        var count = payload.Length > 0 ? payload[^1] : 0;
        if (0 < count && count <= payload.Length) return payload[..^count];
        return payload;
    }

    public static bool DebugLogging(Env env, IOutput? stream = null)
    {
        if (env.Get("VOICE_DEBUG") != "1") return false;
        var output = stream ?? ConsoleOutput.Instance;
        DebugSink = (name, message) =>
        {
            if (Hush.Any(h => message.Contains(h, StringComparison.Ordinal))) return;
            output.Print("voice-debug " + name + ": " + message);
        };
        return true;
    }

    public static void CountDaveOps(OpTap cls, Dictionary<long, long>? seen = null)
    {
        seen ??= OpsSeen;
        if (cls.Counting) return;
        var jsonIn = cls.Json;
        var binaryIn = cls.Binary;
        cls.Json = msg =>
        {
            var raw = msg.TryGetPropertyValue("op", out var node) ? PyJson.ToPlain(node) : null;
            var op = raw is long or int ? Py.Int(raw) : (long?)null;
            if (op is { } o && o >= 21) seen[o] = seen.GetValueOrDefault(o) + 1;
            return jsonIn(msg);
        };
        cls.Binary = msg =>
        {
            if (msg.Length > 2) seen[msg[2]] = seen.GetValueOrDefault(msg[2]) + 1;
            return binaryIn(msg);
        };
        cls.Counting = true;
    }

    public static void GuardDecode(DecodeGuard cls, Action<Exception> hook)
    {
        cls.Hook = hook;
        if (cls.Guarded) return;
        var inner = cls.Decode;
        cls.Decode = packet =>
        {
            try
            {
                return inner(packet);
            }
            catch (Exception e)
            {
                cls.Hook!(e);
                return (packet, QuietFrame);
            }
        };
        cls.Guarded = true;
    }

    public static void PatchDave(RtpDecryptor decryptor, Dave dave)
    {
        var inner = decryptor.DecryptRtp;
        decryptor.DecryptRtp = packet => dave.Invoke(packet, inner(packet));
    }

    public static async Task ShutdownVoice(IVoiceControl voice, Platform platform, double timeout = 5)
    {
        if (!voice.Connected) return;
        try
        {
            await platform.Clock.WaitFor(_ => voice.LeaveVc("shutting down"), timeout);
        }
        catch (Exception e)
        {
            Log(platform.Out, Py.F("leave on shutdown failed: %s", Show(e)));
        }
    }

    public static async Task<bool> DropStaleVoice(IGuildVoice? guild, IVoiceControl voice, IOutput output)
    {
        var channel = guild?.MyVoiceChannel;
        if (channel == null || guild!.HasVoiceClient || voice.Connected) return false;
        Log(output, Py.F("stale voice state in %s, leaving", channel));
        await guild.LeaveVoice();
        return true;
    }
}
