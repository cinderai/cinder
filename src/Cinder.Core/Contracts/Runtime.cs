using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Cinder.Core;

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    static readonly Stopwatch Watch = Stopwatch.StartNew();
    static readonly double Boot = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public double Time() => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks / 1e7;

    public double Monotonic() => Boot + Watch.Elapsed.TotalSeconds;

    public Task Sleep(double seconds, CancellationToken ct = default) =>
        seconds <= 0 ? Task.Yield().AsTask() : Task.Delay(TimeSpan.FromSeconds(seconds), ct);

    public async Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var task = work(cts.Token);
        var timer = Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)), cts.Token);
        if (await Task.WhenAny(task, timer) == task)
        {
            cts.Cancel();
            return await task;
        }
        ct.ThrowIfCancellationRequested();
        cts.Cancel();
        try
        {
            await task;
        }
        catch
        {
        }
        throw new PyTimeoutError();
    }

    public async Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) =>
        await WaitFor(async t =>
        {
            await work(t);
            return true;
        }, seconds, ct);

    public async Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default)
    {
        if (task.IsCompleted) return true;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timer = Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)), cts.Token);
        var done = await Task.WhenAny(task, timer) == task;
        cts.Cancel();
        return done;
    }
}

static class TaskYield
{
    public static async Task AsTask(this YieldAwaitable y) => await y;
}

public static class Rng
{
    public static IRandom Global { get; set; } = new PyRandom();
}

public sealed class SystemSecrets : ISecrets
{
    public static readonly SystemSecrets Instance = new();

    public byte[] TokenBytes(int n) => System.Security.Cryptography.RandomNumberGenerator.GetBytes(n);

    public string TokenUrlSafe(int n) => Py.UrlSafeB64(TokenBytes(n));

    public string TokenHex(int n) => Py.Hex(TokenBytes(n));

    public Guid Uuid4() => Guid.NewGuid();
}

public sealed class DetSecrets(PyRandom rng) : ISecrets
{
    public byte[] TokenBytes(int n) => rng.TokenBytes(n);

    public string TokenUrlSafe(int n) => Py.UrlSafeB64(TokenBytes(n));

    public string TokenHex(int n) => Py.Hex(TokenBytes(n));

    public Guid Uuid4()
    {
        var b = TokenBytes(16);
        b[6] = (byte)((b[6] & 0x0F) | 0x40);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b, bigEndian: true);
    }
}

public sealed class ConsoleOutput : IOutput
{
    public static readonly ConsoleOutput Instance = new();

    public void Print(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}

public sealed class CopiedOutput(IOutput screen, string path, IClock clock) : IOutput
{
    readonly object gate = new();
    bool broken;

    public void Print(string line)
    {
        screen.Print(line);
        lock (gate)
        {
            if (broken) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.AppendAllText(path, DateTimeOffset.FromUnixTimeSeconds((long)clock.Time()).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss ", System.Globalization.CultureInfo.InvariantCulture) + line + "\n");
            }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException)
            {
                broken = true;
                screen.Print("can't write LOG_FILE, going on without it: " + err.Message);
            }
        }
    }
}

public sealed class RealFileSystem : IFileSystem
{
    public static readonly RealFileSystem Instance = new();

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    public bool IsFile(string path) => File.Exists(path);
    public bool IsDir(string path) => Directory.Exists(path);
    public string ReadText(string path) => File.ReadAllText(path, new UTF8Encoding(false));
    public byte[] ReadBytes(string path) => File.ReadAllBytes(path);
    public void WriteText(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));
    public void WriteBytes(string path, byte[] data) => File.WriteAllBytes(path, data);
    public void AppendText(string path, string text) => File.AppendAllText(path, text, new UTF8Encoding(false));

    public void Delete(string path)
    {
        if (!File.Exists(path)) throw new PyError("FileNotFoundError", "[Errno 2] No such file or directory: " + Py.Repr(path));
        File.Delete(path);
    }

    public void Rename(string from, string to) => File.Move(from, to, true);
    public void MakeDirs(string path) => Directory.CreateDirectory(path);

    public void RemoveTree(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    public IReadOnlyList<string> List(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).OfType<string>().Order(Py.Ordinal).ToList() : [];

    public FileStat Stat(string path)
    {
        if (Directory.Exists(path)) return new FileStat(0, (Directory.GetLastWriteTimeUtc(path) - DateTime.UnixEpoch).Ticks / 1e7, true);
        var info = new FileInfo(path);
        if (!info.Exists) throw new PyError("FileNotFoundError", "[Errno 2] No such file or directory: " + Py.Repr(path));
        return new FileStat(info.Length, (info.LastWriteTimeUtc - DateTime.UnixEpoch).Ticks / 1e7, false);
    }
}

public sealed class ProcessRunner : IProcessRunner
{
    public static readonly ProcessRunner Instance = new();

    static ProcessStartInfo Info(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env, string? cwd)
    {
        var info = new ProcessStartInfo(argv[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = cwd ?? "",
        };
        foreach (var a in argv.Skip(1)) info.ArgumentList.Add(a);
        if (env != null)
        {
            info.Environment.Clear();
            foreach (var kv in env) info.Environment[kv.Key] = kv.Value;
        }
        return info;
    }

    public async Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default)
    {
        using var p = Process.Start(Info(argv, env, cwd)) ?? throw new PyError("FileNotFoundError", "[Errno 2] No such file or directory: " + Py.Repr(argv[0]));
        if (stdin != null) await p.StandardInput.BaseStream.WriteAsync(stdin, ct);
        p.StandardInput.Close();
        var outTask = ReadAll(p.StandardOutput.BaseStream);
        var errTask = ReadAll(p.StandardError.BaseStream);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            ct.ThrowIfCancellationRequested();
            throw new PyTimeoutError();
        }
        return new ProcessResult(p.ExitCode, await outTask, await errTask);
    }

    static async Task<byte[]> ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    public IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true)
    {
        var info = newSession ? Info(["setsid", .. argv], env, cwd) : Info(argv, env, cwd);
        var p = Process.Start(info) ?? throw new PyError("FileNotFoundError", "[Errno 2] No such file or directory: " + Py.Repr(argv[0]));
        p.StandardInput.Close();
        return new Handle(p, mergeStderr);
    }

    sealed class Handle(Process p, bool merge) : IProcessHandle
    {
        public int Pid => p.Id;

        public int? ExitCode => p.HasExited ? p.ExitCode : null;

        public async IAsyncEnumerable<string> Lines([EnumeratorCancellation] CancellationToken ct = default)
        {
            var channel = System.Threading.Channels.Channel.CreateUnbounded<string>();
            async Task Pump(StreamReader r)
            {
                while (await r.ReadLineAsync(ct) is { } line) await channel.Writer.WriteAsync(line, ct);
            }
            var pumps = merge ? Task.WhenAll(Pump(p.StandardOutput), Pump(p.StandardError)) : Pump(p.StandardOutput);
            _ = pumps.ContinueWith(_ => channel.Writer.TryComplete(), TaskScheduler.Default);
            await foreach (var line in channel.Reader.ReadAllAsync(ct)) yield return line;
        }

        public async Task<int> Wait(CancellationToken ct = default)
        {
            await p.WaitForExitAsync(ct);
            return p.ExitCode;
        }

        public void Signal(int signal, bool group = true)
        {
            var target = group ? "-" + p.Id : p.Id.ToString(Py.Inv);
            using var kill = Process.Start(new ProcessStartInfo("kill", ["-" + signal, "--", target]) { UseShellExecute = false });
            kill?.WaitForExit();
        }
    }
}
