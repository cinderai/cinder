using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;

namespace Cinder.Tests;

public class ExtraRetrainTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("retrain").FullName;
    readonly CaptureOutput output = new();
    readonly Dictionary<string, string> env = new();
    readonly Platform platform;

    public ExtraRetrainTests()
    {
        platform = new Platform
        {
            Clock = SystemClock.Instance,
            Random = new PyRandom(),
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = output,
            Env = new Env(env),
        };
    }

    public void Dispose() => Directory.Delete(tmp, true);

    sealed class Llm : ILlmClient, IModelService
    {
        public int Unloaded;
        public string? Held { get; set; }
        public string Model => "m";
        public string Name => "llm";
        public System.Text.Json.Nodes.JsonObject? LastStats => null;
        public Task<System.Text.Json.Nodes.JsonObject> Chat(IReadOnlyList<System.Text.Json.Nodes.JsonObject> messages, System.Text.Json.Nodes.JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default) =>
            Held != null ? throw new RuntimeError(Held) : Task.FromResult(new System.Text.Json.Nodes.JsonObject { ["role"] = "assistant", ["content"] = "hi" });
        public Task Load(CancellationToken ct = default) => Task.CompletedTask;
        public Task Unload(CancellationToken ct = default)
        {
            Unloaded++;
            return Task.CompletedTask;
        }
        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    sealed class Gpu : IGpu
    {
        public readonly Llm Model = new();
        public int Released;
        public string? Held { get; set; }
        public IReadOnlyDictionary<string, IModelService> Clients => new Dictionary<string, IModelService> { ["llm"] = Model };
        public bool Locked => false;
        public bool AnyLoading => false;
        public Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default) => Held != null ? throw new RuntimeError(Held) : Task.FromResult(new List<string>());
        public Task Release(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReleaseAll(CancellationToken ct = default)
        {
            Released++;
            return Task.CompletedTask;
        }
        public System.Text.Json.Nodes.JsonObject Status() => new();
    }

    sealed class Bot(IGpu? gpu = null) : IBot
    {
        public Config Config => new();
        public Memory Memory => null!;
        public IToolbox? Tools => null;
        public IVoice? Voice => null;
        public ITtsClient? Tts => null;
        public IMessageHandler? Core => null;
        public IGpu? Gpu => gpu;
        public IReflector? Reflector => null;
        public ILive? Live => null;
        public bool IsReady => true;
        public long? SelfId => null;
        public long OwnerId => 0;
    }

    Dash Build(IGpu? gpu = null) => new(new Bot(gpu), new Config(), "k", "", platform, data: Path.Join(tmp, "data"));

    [Fact]
    public void Block_unload_and_let_go()
    {
        var gpu = new Gpu();
        var d = Build(gpu);
        d.BlockGpu();
        Assert.True(d.Blocked is { Count: 2 } && gpu.Held == Dash.Busy && gpu.Model.Held == Dash.Busy);
        var err = Assert.Throws<RuntimeError>(() => gpu.Ensure("llm").GetAwaiter().GetResult());
        Assert.Equal("the gpu is busy with training, she's offline until it ends", err.PyStr);
        Assert.Throws<RuntimeError>(() => gpu.Model.Chat([]).GetAwaiter().GetResult());
        Task.Run(d.UnloadAll).GetAwaiter().GetResult();
        Assert.True(gpu.Released == 1 && gpu.Model.Unloaded == 1);
        d.UnblockGpu();
        Assert.True(d.Blocked == null && gpu.Held == null && gpu.Model.Held == null);
    }

    [Fact]
    public void Import_check_reports_a_missing_python()
    {
        var broken = Task.Run(() => Build().CheckImports("/nonexistent/py")).GetAwaiter().GetResult();
        Assert.Equal("can't run /nonexistent/py: [Errno 2] No such file or directory: '/nonexistent/py'", broken["python"]);
    }

    [Fact]
    public void Settings_fall_back_like_python()
    {
        env["TRAIN_MIN_VRAM_MB"] = "lots";
        env["TRAIN_MIN_DISK_GB"] = " 3.5 ";
        env["TRAIN_BASE_PATH"] = "  ";
        var s = Build().TrainSettings();
        Assert.Equal(9000.0, s["min_vram_mb"]);
        Assert.Equal(3.5, s["min_disk_gb"]);
        Assert.Equal("", s["base_path"]);
        Assert.Equal("/srv/cinder", s["disk_path"]);
    }

    [Fact]
    public void Adapter_list_and_state()
    {
        var d = Build();
        var adapters = Path.Join(tmp, "data", "adapters");
        Directory.CreateDirectory(Path.Join(adapters, "2026-12-01-010101"));
        Directory.CreateDirectory(Path.Join(adapters, "junk"));
        File.WriteAllText(Path.Join(adapters, "2026-12-01-010101", "examples.json"), "{\"count\": 40}");
        File.WriteAllText(Path.Join(adapters, "state.json"), "{\"active\": [\"cinder-2026-12-01-010101\"]}");
        var list = d.AdapterList("cinder-2026-12-01-010101");
        var only = Assert.Single(list);
        Assert.Equal(["name", "folder", "ts", "bytes", "examples", "active"], only.Keys);
        Assert.True((string?)only["name"] == "cinder-2026-12-01-010101" && Equals(only["examples"], 40L) && (bool)only["active"]! && Equals(only["bytes"], 13L));
        Assert.True(Py.Truthy(d.TrainState().Get("active")));
    }
}
