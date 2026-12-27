using Cinder.Core;

namespace Cinder.Host;

public static class Cli
{
    public static Platform Real() => new()
    {
        Clock = SystemClock.Instance,
        Random = Rng.Global,
        Secrets = SystemSecrets.Instance,
        Files = RealFileSystem.Instance,
        Processes = ProcessRunner.Instance,
        Out = ConsoleOutput.Instance,
        Env = Settings.Current is { } ready ? new Env(ready.Values) : Env.Process(),
    };

    static int ActivityDev(string[] args)
    {
        var port = args.Length > 0 ? int.Parse(args[0]) : 8098;
        var folder = Environment.GetEnvironmentVariable("AVATAR_DIR") is { Length: > 0 } dir ? dir : Path.Join(Config.Root, "..", "cinder-ui", "tests", "fixtures", "avatar");
        var loop = new EventLoop();
        loop.Run(() => Cinder.Web.ActivityDev.Run(Real(), loop, port, folder));
        return 0;
    }

    public static int? Tool(string[] args) => args.FirstOrDefault() switch
    {
        "train_gate" or "train" => TrainGate.Main(args[1..], Real()).GetAwaiter().GetResult(),
        "train_export" => TrainExport.Main(args[1..]),
        "avatar" => Avatar.Main(["avatar.py", .. args[1..]]),
        "activity-dev" => ActivityDev(args[1..]),
        "set-bio-link" => BioLink(args[1..]),
        "rpc-serve" => RpcServe(args[1..]),
        "config" => ConfigCommand(args[1..]),
        _ => null,
    };

    const string ConfigUsage = """
        usage: cinder config check   look for mistakes and show which features are on
               cinder config show    every setting, its value and where it came from. Add --changed to skip the defaults
               cinder config init    write a cinder.toml to fill in
        add --env path/to/cinder.env to use another file, its cinder.toml is looked for next to it
        """;

    static int ConfigCommand(string[] args)
    {
        var at = Array.IndexOf(args, "--env");
        var file = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        var verb = args.FirstOrDefault() is { } first && !first.StartsWith("--", StringComparison.Ordinal) ? first : "check";
        var rest = args.Where((a, i) => (at < 0 || i != at && i != at + 1) && !(i == 0 && a == verb)).ToList();
        if (verb is not ("check" or "show" or "init" or "table") || at >= 0 && file == null || rest.Any(a => !(verb == "show" && a == "--changed")))
        {
            Console.Error.WriteLine(ConfigUsage);
            return 2;
        }
        if (verb == "table")
        {
            Console.Write(ConfigFile.Table());
            return 0;
        }
        var settings = file == null ? Settings.Current ?? Settings.Read() : Settings.Read(file);
        if (verb == "init") return Init(settings);
        var check = new ConfigCheck(settings, root: settings.Values.GetValueOrDefault("CINDER_ROOT") ?? Config.Root);
        if (verb == "show")
        {
            Console.WriteLine(check.Show(rest.Contains("--changed")));
            if (check.Ok) return 0;
            Console.Error.WriteLine(check.Summary());
            return ConfigCheck.ExitCode;
        }
        Console.WriteLine(check.Report());
        return check.Ok ? 0 : ConfigCheck.ExitCode;
    }

    static int Init(Settings settings)
    {
        try
        {
            using var file = new StreamWriter(new FileStream(settings.ConfigPath, FileMode.CreateNew));
            file.Write(ConfigFile.Starter());
        }
        catch (IOException) when (File.Exists(settings.ConfigPath))
        {
            Console.Error.WriteLine(settings.ConfigPath + " is already there, I left it alone");
            return 1;
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(Py.F("couldn't write %s: %s", settings.ConfigPath, err.Message));
            return 1;
        }
        Console.WriteLine(Py.F("wrote %s. Change what you like, then run: cinder config check", settings.ConfigPath));
        return 0;
    }

    static int RpcServe(string[] args)
    {
        string Opt(string name, string fallback)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
        var dir = Opt("--dir", Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : "/tmp");
        var state = Opt("--state", Environment.GetEnvironmentVariable("RPC_STATE") is { Length: > 0 } st ? st : RpcState.DefaultPath);
        int? only = int.TryParse(Opt("--index", ""), out var n) ? n : null;
        var server = new RpcServer(dir, state, SystemClock.Instance, log: Console.Error.WriteLine, only: only);
        var listener = server.Bind();
        if (listener == null)
        {
            Console.Error.WriteLine("rpc: no free discord-ipc socket in " + dir);
            return 1;
        }
        using var cts = new CancellationTokenSource();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c =>
        {
            c.Cancel = true;
            cts.Cancel();
        });
        using var inter = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            cts.Cancel();
        });
        Console.WriteLine("rpc: listening on " + server.SocketPath + ", state file " + state);
        server.Run(listener, cts.Token).GetAwaiter().GetResult();
        return 0;
    }

    static int BioLink(string[] args)
    {
        var config = Config.Load();
        using var db = new SqlDb(config.DbPath);
        var keep = Path.Join(Path.GetDirectoryName(config.DbPath) ?? ".", Py.F("bio-before-link-%d.txt", (long)SystemClock.Instance.Time()));
        return new Cinder.Web.SiteBio(db, config.DiscordToken, ConsoleOutput.Instance).Run(!args.Contains("--off"), args.Contains("--dry-run"), keep).GetAwaiter().GetResult();
    }
}
