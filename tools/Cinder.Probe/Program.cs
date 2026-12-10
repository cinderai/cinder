using Cinder.Core;
using Cinder.Discord;
using Discord;
using Discord.WebSocket;

namespace Cinder.Probe;

public static class Program
{
    static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static int Main(string[] args)
    {
        var token = Environment.GetEnvironmentVariable("CINDER_PROBE_TOKEN");
        var channel = Arg(args, "--channel");
        if (string.IsNullOrEmpty(token) || channel == null)
        {
            Console.Error.WriteLine("usage: CINDER_PROBE_TOKEN=... cinder-probe --channel <voice channel id> [--seconds 60] [--say file.wav] [--debug]");
            return 2;
        }
        var seconds = double.Parse(Arg(args, "--seconds") ?? "60", System.Globalization.CultureInfo.InvariantCulture);
        var say = Arg(args, "--say");
        var env = new Dictionary<string, string>();
        if (args.Contains("--debug")) env["VOICE_DEBUG"] = "1";
        var loop = new EventLoop();
        var platform = new Platform
        {
            Clock = SystemClock.Instance,
            Random = new PyRandom(),
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = ConsoleOutput.Instance,
            Env = new Env(env),
        };
        var socket = new DiscordSocketClient(new DiscordSocketConfig { GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates | GatewayIntents.GuildMembers, AlwaysDownloadUsers = true });
        VoiceConnect.DebugLogging(socket, platform.Env);
        Console.WriteLine("probe: libdave available " + CinderClient.DaveAvailable());
        var ready = new TaskCompletionSource();
        socket.Ready += () =>
        {
            ready.TrySetResult();
            return Task.CompletedTask;
        };
        loop.Run(async () =>
        {
            await socket.LoginAsync(TokenType.Bot, token);
            await socket.StartAsync();
            await ready.Task;
            Console.WriteLine("probe: ready as " + socket.CurrentUser);
            var voice = new VoiceManager(platform, connector: VoiceConnect.DiscordConnector(socket, loop, platform), tapeOff: true);
            voice.Record = (_, _, _) => { };
            voice.Report.Gap = 5;
            var frames = new Dictionary<string, long>();
            var inner = voice.Connector!;
            voice.Connector = (id, sink) => inner(id, (user, name, pcm) =>
            {
                frames[name] = frames.GetValueOrDefault(name) + 1;
                if (frames[name] == 1) Console.WriteLine(Py.F("probe: first frame from %s (%s), %d bytes, rms %d", name, user, pcm.Length, Audio.Rms(pcm, 2)));
                sink(user, name, pcm);
            });
            await voice.JoinVc(long.Parse(channel));
            var link = voice.Link as DiscordLink;
            Console.WriteLine("probe: " + link?.Dave?.Summary());
            if (say != null && link != null)
            {
                Console.WriteLine("probe: playing " + say);
                await link.Play(say);
                Console.WriteLine("probe: played");
            }
            var until = platform.Clock.Monotonic() + seconds;
            while (platform.Clock.Monotonic() < until)
            {
                await platform.Clock.Sleep(5);
                Console.WriteLine("probe: " + string.Join(" ", frames.Select(kv => kv.Key + "=" + kv.Value)) + " | " + link?.Dave?.Summary());
            }
            await voice.LeaveVc("probe done");
            await socket.StopAsync();
        });
        return 0;
    }
}
