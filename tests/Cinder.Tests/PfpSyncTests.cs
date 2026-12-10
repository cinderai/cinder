using System.Net;
using System.Text;
using Cinder.Core;
using Cinder.Fakes;
using Xunit;

namespace Cinder.Tests;

[Collection("core")]
public class PfpSyncTests : IDisposable
{
    sealed class Handler(Func<string, byte[]?> serve) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = serve(request.RequestUri!.ToString());
            return Task.FromResult(body == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    sealed class Runner(int code) : IProcessRunner
    {
        public readonly List<string[]> Calls = [];

        public Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default)
        {
            Calls.Add(argv.ToArray());
            return Task.FromResult(new ProcessResult(code, [], []));
        }

        public IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true) => throw new NotSupportedException();
    }

    readonly Memory memory = new(":memory:", SystemClock.Instance, new PyRandom());
    string hash = "abc123";
    bool connected = true;

    public void Dispose() => memory.Dispose();

    static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, .. Enumerable.Repeat((byte)7, 200)];

    PfpSync Make(Runner runner) => new(memory, "tok", runner, RealFileSystem.Instance, () => connected, "/srv/cinder/home/cinder/pfp.png",
        new Handler(url => url.EndsWith("/users/@me") ? Encoding.UTF8.GetBytes("{\"id\":\"42\",\"avatar\":" + (hash.Length > 0 ? "\"" + hash + "\"" : "null") + "}") : url.Contains("/avatars/42/") ? Png() : null));

    [Fact]
    public void Installs_the_new_avatar_once_and_remembers_the_hash()
    {
        var runner = new Runner(0);
        var sync = Make(runner);
        Assert.True(ToolKit.Run(sync.Tick()));
        Assert.Equal("abc123", memory.GetState(PfpSync.HashKey));
        Assert.Single(runner.Calls);
        Assert.Equal(["sudo", "-n", "install", "-o", "cinder", "-g", "cinder", "-m", "644"], runner.Calls[0].Take(9).ToArray());
        Assert.Equal("/srv/cinder/home/cinder/pfp.png", runner.Calls[0][^1]);
        Assert.False(ToolKit.Run(sync.Tick()));
        Assert.Single(runner.Calls);
    }

    [Fact]
    public void A_changed_avatar_is_installed_again()
    {
        var runner = new Runner(0);
        var sync = Make(runner);
        ToolKit.Run(sync.Tick());
        hash = "def456";
        Assert.True(ToolKit.Run(sync.Tick()));
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal("def456", memory.GetState(PfpSync.HashKey));
    }

    [Fact]
    public void Failed_install_is_retried_and_default_avatar_or_offline_do_nothing()
    {
        var bad = new Runner(1);
        Assert.False(ToolKit.Run(Make(bad).Tick()));
        Assert.Null(memory.GetState(PfpSync.HashKey));
        hash = "";
        var runner = new Runner(0);
        Assert.False(ToolKit.Run(Make(runner).Tick()));
        hash = "abc123";
        connected = false;
        Assert.False(ToolKit.Run(Make(runner).Tick()));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Odd_hash_characters_never_reach_a_url()
    {
        hash = "../etc";
        var runner = new Runner(0);
        Assert.False(ToolKit.Run(Make(runner).Tick()));
        Assert.Empty(runner.Calls);
    }
}
