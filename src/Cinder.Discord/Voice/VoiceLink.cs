using System.Diagnostics;
using System.Reflection;

namespace Cinder.Discord;

public sealed class DiscordDave(IAudioClient audio) : IDaveConn
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    static object? Member(object? target, string name)
    {
        if (target == null) return null;
        try
        {
            var t = target.GetType();
            var p = t.GetProperty(name, Any);
            if (p != null) return p.GetValue(target);
            var f = t.GetField(name, Any) ?? t.GetField("<" + name + ">k__BackingField", Any);
            return f?.GetValue(target);
        }
        catch (Exception)
        {
            return null;
        }
    }

    static long Number(object? v) => v switch
    {
        null => 0,
        bool b => b ? 1 : 0,
        IConvertible c => Convert.ToInt64(c),
        _ => 0,
    };

    public object? Manager => Member(audio, "_dave");

    public object? LibSession => Member(Manager, "_session");

    public bool Disabled => Member(Manager, "IsDisabled") is true;

    public long DaveProtocolVersion => Manager == null || Disabled ? 0 : Number(Member(LibSession, "ProtocolVersion"));

    public DaveStats? Stats
    {
        get
        {
            var manager = Manager;
            if (manager == null || Disabled) return new DaveStats(false, 0, false, 0, 0, 0, 0, 0);
            var version = DaveProtocolVersion;
            long ok = 0, plain = 0, failed = 0, missing = 0;
            var users = 0;
            if (Member(manager, "_decryptors") is System.Collections.IDictionary decryptors)
            {
                foreach (var decryptor in decryptors.Values)
                {
                    if (decryptor == null) continue;
                    users++;
                    var stats = ReadStats(decryptor);
                    if (stats == null) continue;
                    ok += Number(Member(stats, "DecryptSuccessCount"));
                    plain += Number(Member(stats, "PassThroughCount"));
                    failed += Number(Member(stats, "DecryptFailureCount"));
                    missing += Number(Member(stats, "DecryptMissingKeyCount"));
                }
            }
            var alive = Member(LibSession, "IsAlive") is not false;
            return new DaveStats(version > 0, version, version > 0 && LibSession != null && alive, ok, plain, failed, missing, users);
        }
    }

    static object? ReadStats(object decryptor)
    {
        if (Member(decryptor, "IsAlive") is not true || Member(decryptor, "_lock") is not { } gate) return null;
        if (!Monitor.TryEnter(gate)) return null;
        try
        {
            if (Member(decryptor, "IsAlive") is not true) return null;
            var method = decryptor.GetType().GetMethod("GetStats", Any);
            if (method == null) return null;
            var kind = method.GetParameters()[0].ParameterType;
            var audioKind = Enum.GetNames(kind).Contains("Audio") ? Enum.Parse(kind, "Audio") : Enum.ToObject(kind, 0);
            return method.Invoke(decryptor, [audioKind]);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }

    public IDaveSession? DaveSession => Manager is { } m ? new Session(m, this) : null;

    public int PendingTransitions => Member(Manager, "_pendingTransitions") is System.Collections.ICollection c ? c.Count : 0;

    sealed class Session(object manager, DiscordDave conn) : IDaveSession
    {
        public bool Ready => conn.DaveProtocolVersion > 0 && Member(manager, "_session") != null;

        public string? Status => conn.Disabled ? "disabled" : conn.DaveProtocolVersion > 0 ? "active" : "passthrough";

        public object? Epoch => null;

        public byte[] Decrypt(long userId, object media, byte[] payload) => throw new NotSupportedException("Discord.Net decrypts DAVE frames itself");
    }
}

public sealed partial class DiscordLink(IAudioClient audio, SocketVoiceChannel channel, Platform platform, Dave? dave = null, CancellationTokenSource? listening = null) : IVoiceLink
{
    AudioOutStream? pcm;
    CancellationTokenSource? playing;

    public IAudioClient Audio { get; } = audio;
    public Dave? Dave { get; } = dave;

    public void WatchDrop(Action dropped) => Audio.Disconnected += _ =>
    {
        dropped();
        return Task.CompletedTask;
    };

    public bool IsPlaying => playing != null;

    public bool IsListening => listening is { IsCancellationRequested: false };

    public static string Ffmpeg { get; set; } = "ffmpeg";

    public async Task Play(string path, CancellationToken ct = default)
    {
        pcm ??= Audio.CreatePCMStream(AudioApplication.Music, 128000, 200, 15);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        playing = cts;
        Process? proc = null;
        try
        {
            var info = new ProcessStartInfo(Ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = false, RedirectStandardInput = true, UseShellExecute = false };
            foreach (var a in new[] { "-i", path, "-f", "s16le", "-ar", "48000", "-ac", "2", "-loglevel", "warning", "-blocksize", "8192", "pipe:1" }) info.ArgumentList.Add(a);
            proc = Process.Start(info) ?? throw new IOException("ffmpeg didn't start");
            await proc.StandardOutput.BaseStream.CopyToAsync(pcm, 8192, cts.Token);
            await pcm.FlushAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                await pcm.ClearAsync(CancellationToken.None);
            }
            catch (Exception)
            {
            }
        }
        catch (Exception e)
        {
            Voice.Log(platform.Out, Py.F("playback error: %s", Voice.Show(e)));
        }
        finally
        {
            playing = null;
            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited) proc.Kill(true);
                }
                catch (Exception)
                {
                }
                proc.Dispose();
            }
        }
    }

    public Task Stop()
    {
        if (IsPlaying) playing!.Cancel();
        return Task.CompletedTask;
    }

    public async Task Disconnect()
    {
        if (IsListening) listening!.Cancel();
        pcm?.Dispose();
        pcm = null;
        await channel.DisconnectAsync();
    }
}

public sealed class GuildVoice(SocketGuild guild) : IGuildVoice
{
    public string? MyVoiceChannel => guild.CurrentUser?.VoiceChannel?.Name;

    public bool HasVoiceClient => guild.AudioClient != null;

    public Task LeaveVoice() => guild.CurrentUser.VoiceChannel.DisconnectAsync();
}

public static partial class VoiceConnect
{
    public static bool DebugLogging(DiscordSocketClient socket, Env env, IOutput? stream = null)
    {
        if (!Voice.DebugLogging(env, stream)) return false;
        socket.Log += msg =>
        {
            if (Shows(msg.Source) || msg.Severity <= LogSeverity.Warning)
                Voice.DebugSink?.Invoke("discord." + msg.Source.ToLowerInvariant(), msg.Message ?? msg.Exception?.ToString() ?? "");
            return Task.CompletedTask;
        };
        return true;
    }

    public static SocketVoiceChannel? FindVoice(DiscordSocketClient bot, long channelId)
    {
        if (bot.GetChannel((ulong)channelId) is SocketVoiceChannel exact) return exact;
        var all = bot.Guilds.SelectMany(g => g.VoiceChannels).ToList();
        return Snowflake.Match(all.Select(c => (long)c.Id), channelId) is { } id ? all.First(c => (long)c.Id == id) : null;
    }

    public static bool Shows(string source) =>
        source is "Gateway" or "Voice" || source.StartsWith("Audio", StringComparison.Ordinal) || source.StartsWith("Dave", StringComparison.Ordinal) || source.StartsWith("Shard", StringComparison.Ordinal);

    public static VoiceConnector DiscordConnector(CinderClient client) => DiscordConnector(client.Socket, client.Loop, client.Platform);

    public static VoiceConnector DiscordConnector(DiscordSocketClient bot, SynchronizationContext loop, Platform platform) => async (channelId, onPcm) =>
    {
        var output = platform.Out;
        var channel = FindVoice(bot, channelId) ?? throw new NoVoiceChannel(channelId);
        var audio = await channel.ConnectAsync(selfDeaf: false, selfMute: false);
        var reading = new CancellationTokenSource();
        var strangers = new Every(10, platform.Clock.Monotonic);
        var conn = new DiscordDave(audio);
        var dave = new Dave(conn, new Dictionary<long, long>(), "audio", platform.Clock.Monotonic, platform.Env.Get("VOICE_DEBUG") == "1", output);

        void Say(string line) => loop.Post(_ => Voice.Log(output, line), null);

        async Task Read(ulong userId, AudioInStream stream)
        {
            while (!reading.IsCancellationRequested)
            {
                RTPFrame frame;
                try
                {
                    frame = await stream.ReadFrameAsync(reading.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e)
                {
                    Say(Py.F("stopped listening: %s", Voice.Show(e)));
                    return;
                }
                var user = channel.Guild.GetUser(userId);
                if (user == null)
                {
                    if (strangers.Ready()) Say("audio from an ssrc with no user yet");
                    continue;
                }
                if (user.IsBot || frame.Payload == null || frame.Payload.Length == 0) continue;
                var id = (long)user.Id;
                var name = user.DisplayName;
                var data = frame.Payload;
                loop.Post(_ => onPcm(id, name, data), null);
            }
        }

        audio.StreamCreated += (userId, stream) =>
        {
            _ = Read(userId, stream);
            return Task.CompletedTask;
        };
        foreach (var (userId, stream) in audio.GetStreams()) _ = Read(userId, stream);
        var session = conn.DaveSession;
        var version = conn.DaveProtocolVersion;
        Voice.Log(output, Py.F("joined %s (%s), dave %s, ready %s, mode %s, davey %s",
            channel.Name, channelId, version != 0 ? version : "off", session != null && session.Ready, "discord.net", CinderClient.DaveAvailable() ? "libdave" : "missing"));
        return new DiscordLink(audio, channel, platform, dave, reading);
    };

    public static Task ShutdownVoice(IVoice voice, Platform platform, double timeout = 5) => Voice.ShutdownVoice(voice, platform, timeout);

    public static Task<bool> DropStaleVoice(SocketGuild? guild, IVoice voice, IOutput? output = null) => Voice.DropStaleVoice(guild == null ? null : new GuildVoice(guild), voice, output ?? (voice as VoiceManager)?.Output ?? ConsoleOutput.Instance);
}
