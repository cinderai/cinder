using System.Runtime.InteropServices;
using Cinder.Core;
using Cinder.Core.Bridge;
using Cinder.Discord;
using Cinder.Web;

namespace Cinder.Host;

public static class Program
{
    public static int Main(string[] args)
    {
        var settings = Settings.Boot();
        if (Cli.Tool(args) is { } code) return code;
        var dry = args.Contains("--dry-run");
        var check = new ConfigCheck(settings, dry, Config.Root);
        if (check.Problems.Count > 0) Console.Error.WriteLine(check.Summary());
        if (!check.Ok) return ConfigCheck.ExitCode;
        var config = Config.Load();
        var loop = new EventLoop();
        var platform = new Platform
        {
            Clock = SystemClock.Instance,
            Random = Rng.Global,
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = settings.Values.GetValueOrDefault("LOG_FILE") is { Length: > 0 } log ? new CopiedOutput(ConsoleOutput.Instance, Path.GetFullPath(log, Config.Root), SystemClock.Instance) : ConsoleOutput.Instance,
            Env = new Env(settings.Values),
        };
        return Live(() => loop.Run(() => Run(config, platform, loop, dry)), Console.Error);
    }

    public static int Live(Action run, TextWriter errors)
    {
        try
        {
            run();
            return 0;
        }
        catch (LoginRefused err)
        {
            errors.WriteLine(err.Message);
            return ConfigCheck.ExitCode;
        }
    }

    public static void Stop(CinderClient client, PosixSignal sig, Platform platform, EventLoop loop)
    {
        _ = loop.Invoke(() =>
        {
            platform.Out.Print(Py.F("got %s, shutting down", sig == PosixSignal.SIGTERM ? "SIGTERM" : sig == PosixSignal.SIGINT ? "SIGINT" : sig.ToString()));
            client.Closing = Aio.Spawn(async () =>
            {
                await client.Close();
            });
            return Task.CompletedTask;
        });
    }

    public static BridgeBus? MakeBridge(Memory memory, Platform platform, Tools tools, GpuManager gpu)
    {
        var options = BridgeOptions.From(MediaProviders.Env(platform));
        if (!options.Enabled) return null;
        if (options.Problem() is { } bad)
        {
            platform.Out.Print("bridge: off, " + bad);
            return null;
        }
        return new BridgeBus(options, platform, memory)
        {
            Taken = tools.Handlers.ContainsKey,
            Blocked = () => platform.Files.Exists(CinderCore.MaintenanceFile) ? "she's in maintenance"
                : gpu.Busy("image") || gpu.AnyLoading ? "pictures are being made, they come first" : null,
        };
    }

    public static async Task Run(Config config, Platform platform, EventLoop loop, bool dry = false)
    {
        var media = MediaProviders.Env(platform);
        if (config.WebKey.Length > 0) WebMod.Capture([config.DiscordToken, config.DeepseekApiKey, config.WebKey, config.DiscordClientSecret.Value, .. config.Keys(), .. MediaProviders.Keys(media)]);
        var memory = new Memory(config.DbPath, platform.Clock, platform.Random);
        platform.Out.Print(Py.F("purged %d bad old lines", memory.PurgeBadOwn()));
        var persona = Agent.Personality(config, platform.Files);
        var trained = config.Llm.Remote ? config.Llm.Label : new TrainState(Path.Join(Path.GetDirectoryName(config.DbPath)!, "adapters")).Active(config.LocalModel);
        platform.Out.Print(Py.F("chat model: %s", trained));
        IChatModel llm = Providers.Chat(config, trained, platform.Env.Or("KEEP_WARM", "1") != "0");
        var deepseek = Providers.Helper(config);
        var image = MediaProviders.Image(media, config.ImageUrl, platform);
        var whisper = MediaProviders.Whisper(media, config.WhisperUrl, platform);
        var tts = MediaProviders.Tts(media, config.TtsUrl, platform);
        foreach (var part in new[] { "WHISPER", "TTS", "IMAGE" }.Select(p => MediaProviders.Read(p, media)).Where(p => p.Remote)) platform.Out.Print("hosted " + part.ToString());
        var clients = new Dictionary<string, IModelService> { ["llm"] = llm, ["image"] = image, ["whisper"] = whisper, ["tts"] = tts };
        Vision? vision = null;
        if (config.VisionModel.Length > 0)
        {
            vision = config.VisionLlm.Remote ? new Vision(Providers.Remote(config.VisionLlm, "vision")) : new Vision(config.VisionLlm.BaseUrl, config.VisionModel);
            clients["vision"] = vision;
        }
        var sizes = new Dictionary<string, int>(GpuManager.SizesMb) { ["vision"] = Sharing.VisionMb };
        if (config.Llm.Remote) sizes["llm"] = 0;
        if (config.VisionLlm.Remote) sizes["vision"] = 0;
        var gpu = new GpuManager(clients, budgetMb: config.VramBudgetMb, sizes: sizes);
        var fetcher = new Fetcher();
        var voice = new VoiceManager(platform, tts: tts, whisper: whisper, gpu: gpu, bargeMs: config.BargeMs, stubborn: config.VoiceStubborn, maxReplies: config.VoiceMaxReplies) { Refuse = config.NoCall };
        string[] keys = [config.DiscordToken, config.DeepseekApiKey, config.WebKey, config.DiscordClientSecret.Value, .. config.Keys(), .. MediaProviders.Keys(media)];
        var shell = new Shell(memory, platform, secrets: keys);
        var desktop = new Desktop(memory, platform, new DesktopRunner(config.DesktopDisplay, config.DesktopXauth), config.DesktopApps, secrets: keys, launch: shell.OpenApp) { Human = true };
        var steam = new Steam(memory, platform, desktop, new SandboxHost(platform), new SteamStore(), SteamPaths.Default(Path.GetDirectoryName(config.DbPath) ?? Path.Join(Config.Root, "data"), CinderCore.MaintenanceFile));
        steam.ArmGuard();
        var launchers = new Launchers(steam, platform, new DesktopUi(desktop));
        launchers.ExpiryTimer = true;
        var control = new RemoteControl(desktop, memory);
        if (config.DesktopOn) control.Screen = ScreenStream.Probing(platform, memory);
        launchers.Packs = new PackStore(Environment.GetEnvironmentVariable("MC_PACKS_DIR") is { Length: > 0 } packs ? packs : "/srv/cinder/minecraft/packs");
        launchers.Fetcher = new ModrinthFetcher();
        steam.Describe = async (frame, before) =>
        {
            if (vision == null) throw new ValueError("no vision model");
            await gpu.Ensure("vision");
            if (Eyes.Current?.Fresh() is { } cached) return cached;
            return Steam.SceneOf(await vision.Look(frame, "screen", before));
        };
        var dataFolder = Path.GetDirectoryName(config.DbPath) ?? Path.Join(Config.Root, "data");
        steam.Notes = new GameNotes(Path.Join(dataFolder, "game_notes"));
        desktop.Locate = async (jpeg, ask) =>
        {
            if (vision == null) throw new ValueError("no vision model");
            await gpu.Ensure("vision");
            return await vision.Ask(jpeg, ask);
        };
        steam.Fast = FastKit.Make(platform, desktop, async (jpeg, before, ct) =>
        {
            if (vision == null) throw new ValueError("no vision model");
            await gpu.Ensure("vision");
            return Steam.SceneOf(await vision.Look(jpeg, "screen", before, ct));
        }, Path.GetDirectoryName(config.DbPath) ?? Path.Join(Config.Root, "data"));
        steam.Decide = async messages => Py.Str(PyJson.ToPlain((await llm.Chat(messages, think: false, maxTokens: 220, temperature: 0.7))["content"]) ?? "");
        steam.Gpu = new GameLease(gpu, platform, CinderCore.MaintenanceFile);
        steam.Needs = () => gpu.Busy("image") || gpu.AnyLoading ? "an image job needs the gpu" : null;
        var tools = new Tools(null, memory, platform, name: config.BotName, image: image, deepseek: deepseek, voice: voice, gpu: gpu, screen: config.DesktopOn ? new X11Grabber(platform, config.ScreenDisplay, config.ScreenXauth) : null,
            web: new WebTools(memory, platform, fetcher), profile: new Profile(memory, platform, fetcher), desktop: config.DesktopOn ? desktop : null, shell: shell, messaging: new Messaging(memory, platform, config.AllowedGuildId));
        steam.Tools = tools;
        foreach (var spec in steam.Handlers()) tools.Handlers[spec.Name] = spec;
        launchers.Tools = tools;
        foreach (var spec in launchers.Handlers()) tools.Handlers[spec.Name] = spec;
        Sharing.Live = new Watch(platform.Clock.Time, platform.Clock, platform.Secrets, platform.Out).Attach(memory, vision: vision, gpu: gpu);
        if (!config.DesktopOn) tools.Hide(Tools.DesktopTools);
        if (!config.AvatarOn) tools.Hide(Tools.AvatarTools);
        Sharing.Live.Tools = tools;
        foreach (var spec in Sharing.Live.Handlers()) tools.Handlers[spec.Name] = spec;
        tools.Rules = config;
        tools.TurnOff(config.ToolsOff);
        var sources = EyeSources.Parse(platform.Env.Or("EYES_SOURCES", "desktop"), tools.Screen, platform);
        if (vision != null && sources.Count > 0)
        {
            var eyes = new Eyes(platform.Clock.Time, async (frame, ask, ct) =>
            {
                await gpu.Ensure("vision", ct: ct);
                return await vision.Ask(frame, ask, ct, 160);
            }, sources, EyesOptions.FromEnv(k => platform.Env.Get(k)), platform.Clock, platform.Out.Print);
            eyes.Target = () => Steam.Playing ? "game" : ScreenShare.Stage is { HerOn: true, Viewers: > 0 } ? "screen share" : null;
            eyes.Blocked = () => Task.FromResult<string?>("no window check");
            eyes.Skip = () =>
                gpu.Held != null ? "gpu held"
                : gpu.Busy("image") || gpu.AnyLoading ? "gpu busy"
                : platform.Files.Exists(CinderCore.MaintenanceFile) ? "training"
                : !gpu.Resident.Contains("vision") && gpu.UsedMb() + gpu.Sizes["vision"] > gpu.RoomMb() ? "no room for vision"
                : null;
            Eyes.Current = eyes;
        }
        var agent = Profiles.AddPronouns(new Agent(llm, tools, persona, platform, maxRounds: config.MaxRounds, gpu: gpu), memory);
        tools.LoadInstructions(Py.SplitLines(persona).Append(Agent.Rules).Concat(tools.SchemasFor(null).OfType<System.Text.Json.Nodes.JsonObject>().Select(sp => Py.Str(PyJson.ToPlain(sp["function"]?["description"]) ?? ""))));
        var decider = new Decider(llm, platform, cooldown: config.CooldownSeconds);

        var sight = new Sight(vision: vision == null ? null : (jpeg, ask) => vision.Ask(jpeg, ask))
        {
            Log = platform.Out.Print,
            Ready = async () =>
            {
                for (var wait = 0; wait < 30 && gpu.AnyLoading; wait++) await platform.Clock.Sleep(0.5);
                if (vision == null || gpu.Busy("image") || gpu.AnyLoading || gpu.Leased) return false;
                await gpu.Ensure("vision");
                return true;
            },
        };

        var bridge = MakeBridge(memory, platform, tools, gpu);

        CinderCore MakeCore(ISurface surface)
        {
            tools.Surface = surface;
            var core = new CinderCore(config, memory, agent, decider, surface, platform);
            core.Sight = sight;
            core.Plain = !config.Moods;
            if (config.Examples.Length > 0) core.Examples = CinderCore.ReadShots(platform.Files.ReadText(config.Examples)) ?? [];
            core.Bridge = bridge;
            if (bridge != null)
            {
                bridge.Runner = core.GameTurn;
                bridge.Speak = core.GameSay;
                bridge.Talking = () => core.AnyLocked || Agent.Active > 0 || voice.Talking ? "she's busy talking to someone" : null;
            }
            return core;
        }

        var client = new CinderClient(config, memory, tools, gpu, voice, MakeCore, platform, loop);
        var filter = new OutputFilter(Path.GetDirectoryName(config.DbPath) ?? Path.Join(Config.Root, "data"), platform.Clock.Time, k => platform.Env.Get(k), Providers.Filter(config), platform.Out.Print)
        {
            EnvModel = config.FilterModel,
            Busy = config.FilterLlm.Remote ? null : () => gpu.Busy("image") || gpu.AnyLoading || gpu.Leased,
        };
        if (config.FilterLlm.Remote) filter.AiTimeout = TimeSpan.FromSeconds(8);
        client.Surface.Filter = filter;
        tools.Filter = filter;
        var warm = WarmKeeper.ForEnv(gpu, platform, () => gpu.Busy("image") ? "image job running" : null, () => client.Core?.AnyLocked ?? false);
        var reflector = new Reflector(memory, llm, platform, gpu: gpu, client: client);
        client.Reflector = reflector;
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
        {
            c.Cancel = true;
            Stop(client, PosixSignal.SIGTERM, platform, loop);
        });
        using var inter = PosixSignalRegistration.Create(PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            Stop(client, PosixSignal.SIGINT, platform, loop);
        });
        try
        {
            if (config.MemoryOn) reflector.Start();
            warm.Start();
            Sharing.Live.StartLoop();
            Eyes.Current?.Start();
            Avatar.Mood(memory.GetState("mood"));
            Scenes.Keeper.Memory = memory;
            Touches.Memory = memory;
            Outfits.Keeper.Memory = memory;
            if (config.AvatarOn)
            {
                Avatar.Bus.Director.Start();
                Scenes.Keeper.Start();
                Outfits.Keeper.Start();
            }
            if (config.DesktopOn) steam.Start();
            var rpcHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var rpc = new RpcPresence(memory, () => ((Profile)tools.Profile!).Account, () => client.IsReady, config.RpcFile, platform.Clock, rpcHttp, log: platform.Out.Print);
            var selfStatus = new SelfStatus(memory, (Profile)tools.Profile!, () => client.IsReady, log: platform.Out.Print, hold: () => rpc.Active);
            if (config.StatusText.Length == 0)
            {
                selfStatus.Start();
                rpc.Start();
            }
            var pfp = new PfpSync(memory, config.DiscordToken, platform.Processes, platform.Files, () => client.IsReady, PfpSync.DefaultPath(), log: platform.Out.Print);
            pfp.Start();
            var live = new DiscordLive(client, config);
            client.Live = live;
            var site = config.WebKey.Length > 0 ? await WebApp.StartWeb(client, config, platform, loop, live, bridge) : null;
            BridgeServer? bridgeServer = null;
            if (bridge != null)
            {
                try
                {
                    bridgeServer = await BridgeServer.Start(bridge, loop);
                    platform.Out.Print(Py.F("bridge: Cinder API on %s", bridgeServer.Address));
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    platform.Out.Print(Py.F("bridge: couldn't start: %s", err.Message));
                }
            }
            try
            {
                if (dry)
                {
                    platform.Out.Print("dry run, discord stays off");
                    while (!client.IsClosed) await platform.Clock.Sleep(0.5);
                }
                else await client.Start(config.DiscordToken);
            }
            finally
            {
                await warm.Stop();
                await Sharing.Live.StopLoop();
                if (Eyes.Current != null) await Eyes.Current.Stop();
                await Avatar.Bus.Director.Stop();
                await Scenes.Keeper.Stop();
                await Outfits.Keeper.Stop();
                steam.StopLoop();
                await selfStatus.Stop();
                await rpc.Stop();
                rpcHttp.Dispose();
                await pfp.Stop();
                if (site is IAsyncDisposable d) await d.DisposeAsync();
                if (bridgeServer != null) await bridgeServer.DisposeAsync();
                if (!client.IsClosed) await client.Close();
            }
        }
        finally
        {
            foreach (var c in new Func<Task>[] { llm.Close, deepseek.Close, image.Close, whisper.Close, tts.Close, fetcher.Close }) await c();
            if (vision != null) await vision.Close();
        }
    }
}
