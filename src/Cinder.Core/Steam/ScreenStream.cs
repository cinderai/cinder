using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class ScreenStream
{
    public const string EnabledKey = "selkies_on";
    public const string DefaultUnit = "cinder-selkies.service";
    public const int DefaultPort = 8083;
    public const double StartWait = 20;

    public static ScreenStream? Instance { get; set; }

    readonly Platform platform;
    readonly Memory memory;
    readonly Func<double, Task> sleep;
    readonly Func<double> now;
    readonly object gate = new();
    readonly List<CancellationTokenSource> open = new();

    public ScreenStream(Platform platform, Memory memory, string? unit = null, int port = DefaultPort, Func<double, Task>? sleep = null, Func<double>? now = null)
    {
        this.platform = platform;
        this.memory = memory;
        Unit = unit is { Length: > 0 } ? unit : DefaultUnit;
        Port = port;
        this.sleep = sleep ?? (s => Task.Delay(TimeSpan.FromSeconds(s)));
        this.now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        Instance = this;
    }

    static readonly HttpClient Ping = new() { Timeout = TimeSpan.FromSeconds(2) };

    public static ScreenStream Probing(Platform platform, Memory memory)
    {
        var port = int.TryParse(platform.Env.Get("SELKIES_PORT", ""), out var p) && p is > 0 and < 65536 ? p : DefaultPort;
        var stream = new ScreenStream(platform, memory, platform.Env.Get("SELKIES_UNIT"), port);
        stream.Probe = async () =>
        {
            try
            {
                using var answer = await Ping.GetAsync("http://127.0.0.1:" + port + "/");
                return answer.IsSuccessStatusCode;
            }
            catch (Exception err) when (err is HttpRequestException or TaskCanceledException)
            {
                return false;
            }
        };
        return stream;
    }

    public string Unit { get; }
    public int Port { get; }
    public Func<Task<bool>> Probe { get; set; } = () => Task.FromResult(false);
    public bool Enabled => memory.GetState(EnabledKey) != "0";
    public bool Up { get; private set; }
    public string Problem { get; private set; } = "";

    public CancellationToken Track(out Action release)
    {
        var cts = new CancellationTokenSource();
        lock (gate) open.Add(cts);
        release = () =>
        {
            lock (gate) open.Remove(cts);
            cts.Dispose();
        };
        return cts.Token;
    }

    public int Open
    {
        get
        {
            lock (gate) return open.Count;
        }
    }

    public void DropAll()
    {
        CancellationTokenSource[] all;
        lock (gate)
        {
            all = open.ToArray();
            open.Clear();
        }
        foreach (var cts in all)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    Task<ProcessResult> Systemctl(string verb) => platform.Processes.Run(["sudo", "-n", "systemctl", verb, Unit], 30, env: ShellRunner.Env);

    static string FirstLine(ProcessResult done)
    {
        var text = System.Text.Encoding.UTF8.GetString(done.Stderr.Length > 0 ? done.Stderr : done.Stdout);
        return Py.Head(Py.Strip(text.Split('\n')[0]), 160);
    }

    public async Task<bool> Start()
    {
        Problem = "";
        Up = false;
        if (!Enabled)
        {
            Problem = "selkies view is switched off";
            return false;
        }
        try
        {
            var done = await Systemctl("start");
            if (done.Code != 0)
            {
                Problem = FirstLine(done) is { Length: > 0 } line ? line : "systemctl start failed";
                return false;
            }
            var until = now() + StartWait;
            while (true)
            {
                if (await Probe())
                {
                    Up = true;
                    return true;
                }
                if (now() >= until) break;
                await sleep(0.5);
            }
            Problem = "selkies did not answer in time";
            await Systemctl("stop");
            return false;
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Problem = Py.Head(err.Message, 160);
            return false;
        }
    }

    public async Task Stop()
    {
        DropAll();
        Up = false;
        try
        {
            await Systemctl("stop");
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            platform.Out.Print("screen: stopping selkies failed: " + err.Message);
        }
    }

    public JsonObject Status() => new()
    {
        ["enabled"] = Enabled,
        ["up"] = Up,
        ["problem"] = Problem,
    };
}
