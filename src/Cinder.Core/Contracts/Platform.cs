namespace Cinder.Core;

public interface IClock
{
    double Time();

    double Monotonic();

    Task Sleep(double seconds, CancellationToken ct = default);

    Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default);

    Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default);

    Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default);
}

public interface IRandom
{
    double Random();

    long RandBelow(long n);

    long RandRange(long start, long stop);

    long RandInt(long a, long b);

    double Uniform(double a, double b);

    T Choice<T>(IReadOnlyList<T> seq);

    void Shuffle<T>(IList<T> x);

    List<T> Sample<T>(IReadOnlyList<T> population, int k);

    ulong GetRandBits(int k);
}

public interface ISecrets
{
    byte[] TokenBytes(int n);

    string TokenUrlSafe(int n);

    string TokenHex(int n);

    Guid Uuid4();
}

public sealed record FileStat(long Size, double MTime, bool IsDir);

public interface IFileSystem
{
    bool Exists(string path);

    bool IsFile(string path);

    bool IsDir(string path);

    string ReadText(string path);

    byte[] ReadBytes(string path);

    void WriteText(string path, string text);

    void WriteBytes(string path, byte[] data);

    void AppendText(string path, string text);

    void Delete(string path);

    void Rename(string from, string to);

    void MakeDirs(string path);

    void RemoveTree(string path);

    IReadOnlyList<string> List(string dir);

    FileStat Stat(string path);
}

public sealed record ProcessResult(int Code, byte[] Stdout, byte[] Stderr);

public interface IProcessHandle
{
    int Pid { get; }

    int? ExitCode { get; }

    IAsyncEnumerable<string> Lines(CancellationToken ct = default);

    Task<int> Wait(CancellationToken ct = default);

    void Signal(int signal, bool group = true);
}

public interface IProcessRunner
{
    Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default);

    IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true);
}

public interface IOutput
{
    void Print(string line);
}

public sealed record Env(IReadOnlyDictionary<string, string> Values)
{
    public static Env Process() => new(System.Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? ""));

    public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    public string Get(string key, string fallback) => Values.TryGetValue(key, out var v) ? v : fallback;

    public string Or(string key, string fallback) => Values.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;
}

public sealed class Platform
{
    public required IClock Clock { get; init; }
    public required IRandom Random { get; init; }
    public required ISecrets Secrets { get; init; }
    public required IFileSystem Files { get; init; }
    public required IProcessRunner Processes { get; init; }
    public required IOutput Out { get; init; }
    public required Env Env { get; init; }
    public Func<long>? SqlRandom { get; init; }
}
