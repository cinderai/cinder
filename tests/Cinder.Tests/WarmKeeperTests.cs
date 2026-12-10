using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public class WarmKeeperTests
{
    readonly List<string> log = [];
    readonly VirtualClock clock = new();
    readonly CaptureOutput output = new();
    readonly FakeOllama llm;
    readonly GpuManager gpu;
    string? job;
    bool replying;

    sealed class Model(List<string> log, string name) : IModelService
    {
        public string Name { get; } = name;

        public Task Load(CancellationToken ct = default)
        {
            log.Add("load " + Name);
            return Task.CompletedTask;
        }

        public Task Unload(CancellationToken ct = default)
        {
            log.Add("unload " + Name);
            return Task.CompletedTask;
        }

        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    sealed class FakeOllama(List<string> log) : IOllama
    {
        public string Name => "llm";
        public string Model { get; set; } = "cinder-v1";
        public JsonObject? LastStats => null;
        public string? Held { get; set; }
        public List<string> Loaded { get; } = [];

        public Task Load(CancellationToken ct = default)
        {
            log.Add("load llm " + Model);
            if (!Loaded.Contains(Model)) Loaded.Add(Model);
            return Task.CompletedTask;
        }

        public Task Unload(CancellationToken ct = default)
        {
            log.Add("unload llm");
            Loaded.Clear();
            return Task.CompletedTask;
        }

        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);

        public Task<JsonNode?> Running(CancellationToken ct = default) =>
            Task.FromResult<JsonNode?>(new JsonObject { ["models"] = new JsonArray(Loaded.Select(n => (JsonNode)new JsonObject { ["name"] = n + ":latest" }).ToArray()) });

        public Task<JsonObject> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools = null, bool? think = null, int? maxTokens = null, double? temperature = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    public WarmKeeperTests()
    {
        llm = new FakeOllama(log);
        var clients = new Dictionary<string, IModelService> { ["llm"] = llm, ["image"] = new Model(log, "image"), ["whisper"] = new Model(log, "whisper"), ["tts"] = new Model(log, "tts"), ["vision"] = new Model(log, "vision") };
        gpu = new GpuManager(clients, sizes: new Dictionary<string, int>(GpuManager.SizesMb) { ["vision"] = 4000 });
    }

    WarmKeeper Make(bool enabled = true) => new(gpu, clock, output, () => job, () => replying, enabled);

    [Fact]
    public async Task Loads_llm_whisper_tts_in_that_order()
    {
        var keeper = Make();
        await keeper.Tick();
        Assert.Equal(["load llm cinder-v1", "load whisper", "load tts"], log);
        Assert.Equal(["llm", "whisper", "tts"], gpu.Resident);
        Assert.Contains(output.Lines, l => l.StartsWith("warm: loaded llm after idle"));
    }

    [Fact]
    public async Task Does_nothing_while_training_a_game_an_image_job_or_a_load_is_going()
    {
        var keeper = Make();
        gpu.Held = "training";
        Assert.Equal("training", await keeper.Tick());
        gpu.Held = null;
        gpu.Leases["game"] = 5000;
        Assert.Equal("game running", await keeper.Tick());
        gpu.Leases.Clear();
        job = "image job running";
        Assert.Equal("image job running", await keeper.Tick());
        job = null;
        replying = true;
        Assert.Equal("mid-reply", await keeper.Tick());
        replying = false;
        var busy = new AsyncLock();
        gpu.Loading["tts"] = busy;
        using (await busy.Hold()) Assert.Equal("a model is loading", await keeper.Tick());
        Assert.Empty(log);
        Assert.Equal("a model is loading", keeper.Status()["waiting"]!.ToString());
    }

    [Fact]
    public async Task Reloads_on_the_next_tick_after_training_clears_and_after_release_all()
    {
        var keeper = Make();
        await keeper.Tick();
        log.Clear();
        gpu.Held = "training";
        await gpu.ReleaseAll();
        log.Clear();
        await keeper.Tick();
        Assert.Empty(log);
        gpu.Held = null;
        keeper.Kick("training ended");
        await keeper.Tick();
        Assert.Equal(["load llm cinder-v1", "load whisper", "load tts"], log);
        Assert.Contains(output.Lines, l => l.StartsWith("warm: loaded llm after training ended"));
    }

    [Fact]
    public async Task Never_evicts_a_busy_model_and_skips_when_there_is_no_room()
    {
        var keeper = Make();
        gpu.Resident.Add("image");
        var busy = new AsyncLock();
        gpu.Loading["image"] = busy;
        using (await busy.Hold()) Assert.Equal("a model is loading", await keeper.Tick());
        Assert.Empty(log);
        gpu.Leases["x"] = 9000;
        gpu.Leases.Clear();
        Assert.Equal("image model still resident", await keeper.Tick());
        Assert.Empty(log);
    }

    [Fact]
    public async Task Frees_an_idle_image_model_after_the_grace_and_restores_the_three()
    {
        var keeper = Make();
        await gpu.Ensure("llm");
        await gpu.Ensure("image");
        log.Clear();
        Assert.Equal("image model still resident", await keeper.Tick());
        clock.Advance(61);
        await keeper.Tick();
        Assert.Equal(["unload image", "load whisper", "load tts"], log);
    }

    [Fact]
    public async Task Vision_does_not_evict_the_pinned_three_and_image_takes_the_small_ones_first()
    {
        var keeper = Make();
        await keeper.Tick();
        log.Clear();
        await gpu.Ensure("vision");
        Assert.Equal(["load vision"], log);
        Assert.Equal(["llm", "whisper", "tts", "vision"], gpu.Resident);
        log.Clear();
        await gpu.Ensure("image");
        Assert.Contains("unload vision", log);
        Assert.Contains("unload tts", log);
        Assert.DoesNotContain("unload llm", log);
    }

    [Fact]
    public async Task Warms_the_new_chat_model_after_it_changes_and_not_the_old_one()
    {
        var keeper = Make();
        await keeper.Tick();
        log.Clear();
        Assert.Equal("", await keeper.Tick());
        Assert.Empty(log);
        llm.Model = "cinder-v2";
        await keeper.Tick();
        Assert.Equal(["load llm cinder-v2"], log);
        log.Clear();
        await keeper.Tick();
        Assert.Empty(log);
    }

    [Fact]
    public async Task Rewarms_when_ollama_dropped_the_model_on_its_own()
    {
        var keeper = Make();
        await keeper.Tick();
        llm.Loaded.Clear();
        log.Clear();
        await keeper.Tick();
        Assert.Equal(["load llm cinder-v1"], log);
    }

    [Fact]
    public async Task Disabled_keeper_does_nothing_and_pins_nothing()
    {
        var keeper = Make(false);
        Assert.Equal("off", await keeper.Tick());
        Assert.Empty(log);
        Assert.DoesNotContain("tts", gpu.Pinned);
        var env = new Env(new Dictionary<string, string> { ["KEEP_WARM"] = "0" });
        Assert.False(WarmKeeper.ForEnv(gpu, new Platform { Clock = clock, Random = new PyRandom(), Secrets = SystemSecrets.Instance, Files = RealFileSystem.Instance, Processes = ProcessRunner.Instance, Out = output, Env = env }).Enabled);
    }

    [Fact]
    public async Task Status_shows_what_is_resident_and_why_it_waits()
    {
        var keeper = Make();
        job = "image job running";
        await keeper.Tick();
        var status = gpu.Status()["warm"]!.AsObject();
        Assert.Equal("image job running", status["waiting"]!.ToString());
        Assert.False(status["resident"]!["llm"]!.GetValue<bool>());
        job = null;
        await keeper.Tick();
        status = keeper.Status();
        Assert.True(status["resident"]!["tts"]!.GetValue<bool>());
        Assert.Equal("ready", status["waiting"]!.ToString());
        Assert.Contains("loaded llm", status["last"]!.ToString());
    }

    [Fact]
    public async Task Skip_lines_are_rate_limited()
    {
        var keeper = Make();
        job = "image job running";
        for (var i = 0; i < 5; i++) await keeper.Tick();
        Assert.Single(output.Lines);
        clock.Advance(700);
        await keeper.Tick();
        Assert.Equal(2, output.Lines.Count);
    }
}
