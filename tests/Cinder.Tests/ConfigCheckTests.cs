using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Cinder.Core;
using Xunit;

namespace Cinder.Tests;

public sealed partial class ConfigCheckTests : IDisposable
{
    const string Token = "fakefakefake.abcdef.fakefakefakefake";
    static readonly string Repo = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "../../../../.."));
    static readonly string Ui = Path.GetFullPath(Path.Join(Repo, "../cinder-ui"));

    readonly string folder = Directory.CreateTempSubdirectory("cinder-config-").FullName;

    [GeneratedRegex("\"([A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+)\"")]
    private static partial Regex Named();

    public void Dispose() => Directory.Delete(folder, true);

    string Write(string text)
    {
        var path = Path.Join(folder, "cinder.env");
        File.WriteAllText(path, text);
        return path;
    }

    static string Filled(string more = "") => $"DISCORD_TOKEN={Token}\nALLOWED_GUILD_ID=100000000000000001\nOWNER_ID=100000000000000002\nCINDER_DESKTOP=off\n{more}";

    ConfigCheck Check(string text, bool display = true) => new(Settings.Read(Write(text)), displayUp: _ => display);

    static bool On(ConfigCheck check, string name) => check.Features.Single(f => f.Name == name).On;

    [Fact]
    public void Empty_file_lists_every_missing_key_at_once()
    {
        var check = Check("");
        Assert.False(check.Ok);
        Assert.Equal(2, check.Problems.Count(p => p.Fatal));
        var text = check.Summary();
        Assert.Contains("DISCORD_TOKEN is empty", text);
        Assert.Contains("discord.com/developers", text);
        Assert.Contains("ALLOWED_GUILD_ID is empty", text);
        Assert.Contains("OWNER_ID is empty", text);
    }

    [Fact]
    public void Three_values_are_enough()
    {
        var check = Check(Filled());
        Assert.True(check.Ok, check.Summary());
        Assert.Empty(check.Problems);
        Assert.Contains("no problems found", check.Report());
    }

    [Fact]
    public void The_example_works_once_the_first_block_is_filled_in()
    {
        var text = File.ReadAllText(Path.Join(Repo, "cinder.env.example"))
            .Replace("\nDISCORD_TOKEN=\n", $"\nDISCORD_TOKEN={Token}\n").Replace("\nALLOWED_GUILD_ID=\n", "\nALLOWED_GUILD_ID=100000000000000001\n").Replace("\nOWNER_ID=\n", "\nOWNER_ID=100000000000000002\n");
        var check = Check(text, display: false);
        Assert.True(check.Ok, check.Summary());
        Assert.Empty(check.Problems);
        Assert.False(check.Config.DesktopOn);
    }

    [Fact]
    public void Every_default_in_the_example_passes_when_switched_on()
    {
        var lines = Settings.All.Values.Where(s => s.Section != "Required" && s.Default.Length > 0 && s.Name != "CINDER_DESKTOP" && !s.Name.StartsWith("HELPER_")).Select(s => s.Name + "=" + s.Default);
        var check = Check(Filled(string.Join('\n', lines)));
        Assert.True(check.Ok, check.Summary());
        Assert.Empty(check.Problems);
        var plain = Check(Filled()).Config;
        Assert.Equal((plain.OllamaUrl, plain.LocalModel, plain.VisionModel, plain.WhisperUrl, plain.TtsUrl, plain.ImageUrl, plain.WebPort, plain.WebBind, plain.BasePath),
            (check.Config.OllamaUrl, check.Config.LocalModel, check.Config.VisionModel, check.Config.WhisperUrl, check.Config.TtsUrl, check.Config.ImageUrl, check.Config.WebPort, check.Config.WebBind, check.Config.BasePath));
        Assert.Equal((plain.ContextTokens, plain.BargeMs, plain.PingHours, plain.DesktopDisplay, plain.RpcFile), (check.Config.ContextTokens, check.Config.BargeMs, check.Config.PingHours, check.Config.DesktopDisplay, check.Config.RpcFile));
    }

    [Fact]
    public void Wrong_values_are_all_reported_in_one_go()
    {
        var check = Check("DISCORD_TOKEN=nope\nALLOWED_GUILD_ID=My Server\nOWNER_ID=ned\nOLLAMA_URL=127.0.0.1:11434\nLLM_PROVIDER=openai\nWHISPER_PROVIDER=siri\nTTS_PROVIDER=custom\nWEB_KEY=k\nWEB_PORT=99999\nCINDER_DESKTOP=off");
        var text = check.Summary();
        foreach (var part in new[] { "three parts", "ALLOWED_GUILD_ID has to be a number", "OWNER_ID has to be a number", "OLLAMA_URL has to be a full address", "set LLM_MODEL", "set LLM_API_KEY", "WHISPER_PROVIDER=siri", "TTS_BASE_URL and TTS_MODEL", "WEB_PORT" })
            Assert.Contains(part, text);
        Assert.Equal(9, check.Problems.Count(p => p.Fatal));
        Assert.False(On(check, "chat"));
    }

    [Fact]
    public void A_bad_optional_value_falls_back_with_a_note()
    {
        var settings = Settings.Read(Write(Filled("VOICE_SILENCE_MS=fast\nKEEP_WARM=maybe\nWHISPER_DEVICE=tpu\nCONVO_SECS=90 # short\n")));
        var check = new ConfigCheck(settings);
        Assert.True(check.Ok);
        Assert.Equal(4, check.Problems.Count);
        foreach (var key in new[] { "VOICE_SILENCE_MS", "KEEP_WARM", "WHISPER_DEVICE", "CONVO_SECS" }) Assert.False(settings.Values.ContainsKey(key));
    }

    [Fact]
    public void Misspelled_keys_get_a_hint()
    {
        var text = Check(Filled("WEB_PRT=80\nexport WEB_BIND=127.0.0.1\nHF_TOKEN=x\n")).Summary();
        Assert.Contains("WEB_PRT isn't a setting, did you mean WEB_PORT?", text);
        Assert.Contains("take the word export off the WEB_BIND line", text);
        Assert.DoesNotContain("HF_TOKEN", text);
    }

    [Fact]
    public void Secrets_never_show_up()
    {
        var check = Check($"DISCORD_TOKEN={Token}\nALLOWED_GUILD_ID={Token}\nLLM_PROVIDER=openai\nLLM_API_KEY=sk-fake-hidden-1\nLLM_MODEL=sk-fake-hidden-1\nWEB_KEY=dash-hidden-2\nDISCORD_CLIENT_SECRET=client-hidden-3\nIMAGE_URL=http://me:pass-hidden-4@gpu-box:7870\nCINDER_BRIDGE_TOKEN=bridge-hidden-5\nWEB_KEYS=typo-hidden-6\n");
        var text = check.Report();
        Assert.DoesNotContain(Token, text);
        Assert.DoesNotContain("-hidden-", text);
        Assert.Contains("http://gpu-box:7870", text);
    }

    [Fact]
    public void Features_say_why_they_are_off()
    {
        var bare = Check(Filled());
        foreach (var name in new[] { "desktop and games", "dashboard", "avatar", "training", "public site and Activity", "hard questions" }) Assert.False(On(bare, name), name);
        Assert.True(On(bare, "chat"));
        Assert.Contains("CINDER_DESKTOP is off", bare.Report());
        var full = Check(Filled("WEB_KEY=k\nWEB_OWNER_USER=ned\nCINDER_BRIDGE=off\nVISION_MODEL=\nTRAIN_BASE_PATH=/models/base\nIMAGE_PROVIDER=openai\n"));
        Assert.True(On(full, "dashboard") && On(full, "avatar") && On(full, "training"));
        Assert.False(On(full, "browser and game bridge") || On(full, "vision") || On(full, "pictures"));
        Assert.Contains("nothing runs on display :2", Check(Filled("CINDER_DESKTOP=on\n"), display: false).Summary());
    }

    [Fact]
    public void Empty_values_mean_the_default()
    {
        var empties = string.Join('\n', Settings.All.Keys.Where(k => k is not ("DISCORD_TOKEN" or "ALLOWED_GUILD_ID" or "OWNER_ID" or "CINDER_DESKTOP" or "VISION_MODEL" or "BASE_PATH")).Select(k => k + "="));
        var check = Check(Filled(empties));
        Assert.Empty(check.Problems);
        Assert.Equal("http://127.0.0.1:11434", check.Config.OllamaUrl);
        Assert.Equal("qwen3:8b", check.Config.LocalModel);
        var off = Settings.Read(Write("VISION_MODEL=\nBASE_PATH=\n"));
        Assert.Equal("", Config.From(off.Values).VisionModel);
        Assert.Equal("", Config.From(off.Values).BasePath);
    }

    [Fact]
    public void The_file_reaches_the_process_without_the_secrets()
    {
        var process = new Dictionary<string, string> { ["LLM_TIMEOUT"] = "20", ["VOICE_SILENCE_MS"] = "", ["PATH"] = "/bin" };
        var settings = Settings.Read(Write(Filled("INITIATIVE_GAP=55\nLLM_TIMEOUT=300\nMEMORY_REFLECT=off\nWEB_KEY=k\nVOICE_SILENCE_MS=700\n")), process);
        var set = new Dictionary<string, string?>();
        settings.Apply(process, (k, v) => set[k] = v);
        Assert.Equal("55", set["INITIATIVE_GAP"]);
        Assert.Equal("0", set["MEMORY_REFLECT"]);
        Assert.False(set.ContainsKey("LLM_TIMEOUT"));
        Assert.Equal("20", settings.Values["LLM_TIMEOUT"]);
        Assert.Null(set["VOICE_SILENCE_MS"]);
        Assert.False(set.ContainsKey("DISCORD_TOKEN") || set.ContainsKey("WEB_KEY") || set.ContainsKey("PATH"));
        Assert.Equal(Token, settings.Values["DISCORD_TOKEN"]);
    }

    [Fact]
    public void Every_setting_the_code_reads_is_in_the_example()
    {
        string[] other = ["CONNECTIONS_CALLBACK", "DEEP_LINK", "GUILD_TEMPLATE_BROWSER", "INVITE_BROWSER", "SET_ACTIVITY", "SDL_VIDEO_X11_XRANDR", "VK_ICD_FILENAMES", "XDG_RUNTIME_DIR", "Q4_K_M", "T_T"];
        var read = new SortedSet<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Join(Repo, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/")))
            foreach (Match m in Named().Matches(File.ReadAllText(file))) read.Add(m.Groups[1].Value);
        Assert.Empty(read.Except(Settings.All.Keys).Except(other).Where(k => !k.StartsWith('_')));
        Assert.All(Settings.All.Values, s => Assert.True(s.Help.Length > 0 && s.Section.Length > 0, s.Name));
    }

    [Fact]
    public void Both_repos_ship_the_same_example()
    {
        Assert.Equal(File.ReadAllText(Path.Join(Ui, "cinder.env.example")), File.ReadAllText(Path.Join(Repo, "cinder.env.example")));
    }

    [Fact]
    public void Hidden_tools_are_not_offered_or_run()
    {
        using var rig = new ToolRigHold();
        var tools = rig.Rig.Tools;
        var before = tools.SchemasFor(null).Count;
        tools.Hide(Tools.DesktopTools);
        tools.Hide(Tools.AvatarTools);
        var names = tools.SchemasFor(null).Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        Assert.Equal(before - Tools.DesktopTools.Length - Tools.AvatarTools.Length, names.Count);
        Assert.DoesNotContain(names, n => n.StartsWith("desktop_") || n.StartsWith("steam_") || n is "screenshot" or "set_outfit");
        Assert.Contains("reply_to", names);
        Assert.False(tools.Handlers.ContainsKey("screenshot"));
    }

    [Fact]
    public void Eyes_have_no_desktop_without_a_screen()
    {
        using var rig = new ToolRigHold();
        Assert.Empty(EyeSources.Parse("desktop", null, rig.Rig.Platform));
        Assert.Single(EyeSources.Parse("desktop,cam:/dev/video0", null, rig.Rig.Platform));
    }

    sealed class ToolRigHold : IDisposable
    {
        public ToolRig Rig { get; } = new();

        public void Dispose() => Rig.Memory.Dispose();
    }

    static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    Process Cinder(params string[] args)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Join(AppContext.BaseDirectory, "cinder.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var key in Settings.All.Keys) info.Environment.Remove(key);
        info.Environment.Remove("DISPLAY");
        info.Environment["CINDER_ROOT"] = folder;
        info.Environment["HOME"] = folder;
        return Process.Start(info)!;
    }

    [Fact]
    public async Task Command_and_startup_share_the_exit_code()
    {
        Write("OWNER_ID=1");
        foreach (var args in new[] { new[] { "config", "check" }, [] })
        {
            using var run = Cinder(args);
            var output = run.StandardOutput.ReadToEndAsync();
            var errors = run.StandardError.ReadToEndAsync();
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(78, run.ExitCode);
            var text = await output + await errors;
            Assert.Contains("DISCORD_TOKEN is empty", text);
            Assert.Contains("ALLOWED_GUILD_ID is empty", text);
            Assert.Contains("persona.md and appearance.md missing", text);
        }
    }

    [Fact]
    public async Task Starts_without_desktop_avatar_and_browser()
    {
        foreach (var name in new[] { "persona.md", "appearance.md" }) File.WriteAllText(Path.Join(folder, name), "You are Cinder.");
        Write(Filled($"CINDER_AVATAR=off\nCINDER_BRIDGE=off\nWEB_KEY=k\nWEB_PORT={FreePort()}\nOLLAMA_URL=http://127.0.0.1:{FreePort()}\nCINDER_UI={folder}\n"));
        using var run = Cinder("--dry-run");
        var lines = new List<string>();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (await run.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                lines.Add(line);
                if (line.Contains("dry run, discord stays off")) break;
            }
            await Task.Delay(3000);
            Assert.False(run.HasExited, string.Join('\n', lines));
        }
        finally
        {
            if (!run.HasExited) run.Kill(true);
        }
        Assert.Contains(lines, l => l.Contains("dry run, discord stays off"));
        Assert.Contains(lines, l => l.Contains("web: dashboard on"));
        Assert.DoesNotContain(lines, l => l.Contains("bridge:"));
    }
}
