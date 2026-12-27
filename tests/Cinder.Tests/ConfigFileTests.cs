using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Host;
using static Cinder.Tests.ToolKit;

namespace Cinder.Tests;

public sealed class ConfigFileTests : IDisposable
{
    const string Filled = "DISCORD_TOKEN=fakefakefake.abcdef.fakefakefakefake\nALLOWED_GUILD_ID=100000000000000001\nOWNER_ID=100000000000000002\nCINDER_DESKTOP=off\n";

    static readonly string Repo = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "../../../../.."));

    readonly string folder = Directory.CreateTempSubdirectory("cinder-toml-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    Settings Read(string toml, string env = "", IReadOnlyDictionary<string, string>? process = null)
    {
        File.WriteAllText(Path.Join(folder, "cinder.toml"), toml);
        File.WriteAllText(Path.Join(folder, "cinder.env"), Filled + env);
        return Settings.Read(Path.Join(folder, "cinder.env"), process);
    }

    ConfigCheck Check(string toml, string env = "") => new(Read(toml, env), displayUp: _ => true);

    [Fact]
    public void Defaults_then_config_file_then_env_file_then_environment()
    {
        var toml = "[model]\nchat_temperature = 0.5\ntool_rounds = 3\nllm_timeout = 200\n[talking]\nreply_cooldown = 10\n";
        var s = Read(toml, "TOOL_ROUNDS=4\nLLM_TIMEOUT=300\n", new Dictionary<string, string> { ["LLM_TIMEOUT"] = "400" });
        var c = Config.From(s.Values);
        Assert.Equal((0.5, 4, 10, 100), (c.Temperature, c.MaxRounds, c.CooldownSeconds, c.ContextMessages));
        Assert.Equal("400", s.Values["LLM_TIMEOUT"]);
        var from = s.Effective().ToDictionary(e => e.Setting.Name, e => e.From);
        Assert.Equal(("cinder.toml", "cinder.env", "environment", "default"), (from["CHAT_TEMPERATURE"], from["TOOL_ROUNDS"], from["LLM_TIMEOUT"], from["CONTEXT_MESSAGES"]));
        Assert.Contains(s.Notes, n => n.StartsWith("TOOL_ROUNDS is set in"));
    }

    [Fact]
    public void An_empty_line_in_the_env_file_does_not_hide_the_config_file()
    {
        var s = Read("chat_temperature = 0.4\nvision_model = \"seen\"\n", "CHAT_TEMPERATURE=\nVISION_MODEL=\n");
        Assert.Equal(0.4, Config.From(s.Values).Temperature);
        Assert.Equal("", Config.From(s.Values).VisionModel);
    }

    [Fact]
    public void Any_setting_works_in_lowercase_and_lists_and_switches_are_natural()
    {
        var c = Config.From(Read("cinder_avatar = false\ncinder_memory = \"off\"\ntools_off = [\"web\", \"dm_user\"]\nlocal_model = \"small:1b\"\n").Values);
        Assert.False(c.AvatarOn || c.MemoryOn);
        Assert.Equal("small:1b", c.LocalModel);
        Assert.Superset(new HashSet<string> { "web_search", "dm_user", "remember" }, c.ToolsOff.ToHashSet());
        Assert.DoesNotContain("find_user", c.ToolsOff);
    }

    [Theory]
    [InlineData("discord_token = \"x\"", "belongs in cinder.env")]
    [InlineData("llm_api_key = \"x\"", "belongs in cinder.env")]
    [InlineData("cinder_root = \"/srv\"", "belongs in cinder.env")]
    [InlineData("tool_offs = [\"web\"]", "did you mean tools_off?")]
    [InlineData("tools_off = [\"wbe\"]", "that's not a tool or a group")]
    [InlineData("tools_only = [\"send_mesage\"]", "that's not a tool or a group")]
    [InlineData("cinder_shell = \"nope\"", "CINDER_SHELL should be on or off")]
    [InlineData("chat_temperature = 9", "CHAT_TEMPERATURE should be between 0 and 2")]
    [InlineData("tool_rounds = 2.5", "TOOL_ROUNDS should be a whole number")]
    [InlineData("chat_keep_alive = \"soon\"", "should be a time like 30m")]
    [InlineData("[a]\ntool_rounds = 2\n[b]\ntool_rounds = 3", "in there twice")]
    [InlineData("bot name = Luna", "isn't written right")]
    [InlineData("tools_off = [[\"web\"]]", "should be text, a number, true or false")]
    public void Mistakes_stop_her_and_say_what_to_do(string toml, string text)
    {
        var check = Check(toml);
        Assert.False(check.Ok);
        Assert.Contains(text, check.Summary());
    }

    [Fact]
    public void A_missing_config_file_only_matters_when_you_named_it()
    {
        File.WriteAllText(Path.Join(folder, "cinder.env"), Filled);
        Assert.True(new ConfigCheck(Settings.Read(Path.Join(folder, "cinder.env"))).Ok);
        File.WriteAllText(Path.Join(folder, "cinder.env"), Filled + "CINDER_CONFIG=mine.toml\n");
        Assert.Contains("mine.toml, but that file isn't there", new ConfigCheck(Settings.Read(Path.Join(folder, "cinder.env"))).Summary());
        File.WriteAllText(Path.Join(folder, "mine.toml"), "tool_rounds = 2");
        Assert.Equal(2, Config.From(Settings.Read(Path.Join(folder, "cinder.env")).Values).MaxRounds);
    }

    [Fact]
    public void Show_says_where_values_come_from_and_hides_secrets()
    {
        var check = Check("tool_rounds = 2\n", "LLM_API_KEY=sk-fake-hidden\nWHISPER_URL=http://me:pass-hidden@gpu-box:7871\nLOCAL_MODEL=qwen3:1.7b\n");
        var all = check.Show();
        Assert.Contains("TOOL_ROUNDS = 2   (cinder.toml)", all);
        Assert.Contains("LOCAL_MODEL = qwen3:1.7b   (cinder.env)", all);
        Assert.Contains("CHAT_TOP_P = 0.9   (default)", all);
        Assert.Contains("CINDER_AVATAR = on   (default)", all);
        Assert.Contains("CINDER_SHELL = on   (default)", all);
        Assert.Contains("LLM_API_KEY = [hidden]   (cinder.env)", all);
        Assert.Contains("http://gpu-box:7871", all);
        Assert.DoesNotContain("-hidden", all);
        Assert.DoesNotContain("fakefakefake", all);
        Assert.Contains("the dashboard can change it", all);
        Assert.DoesNotContain("(default)", check.Show(changed: true));
    }

    [Fact]
    public void Init_writes_a_starter_once()
    {
        var env = Path.Join(folder, "cinder.env");
        File.WriteAllText(env, Filled);
        Assert.Equal(0, Cli.Tool(["config", "init", "--env", env]));
        var path = Path.Join(folder, "cinder.toml");
        Assert.Equal(ConfigFile.Starter(), File.ReadAllText(path));
        Assert.Empty(Settings.Read(env).InConfig);
        File.WriteAllText(path, "tool_rounds = 2");
        Assert.Equal(1, Cli.Tool(["config", "init", "--env", env]));
        Assert.Equal("tool_rounds = 2", File.ReadAllText(path));
        Assert.Equal(2, Cli.Tool(["config", "nope"]));
    }

    [Fact]
    public void The_starter_switched_on_is_the_same_as_the_defaults()
    {
        var on = string.Join('\n', ConfigFile.Starter().Split('\n').Select(l => l.StartsWith('#') && !l.StartsWith("# ") ? l[1..] : l));
        var check = Check(on);
        Assert.True(check.Ok, check.Summary());
        Assert.Equal(ConfigFile.Listed.Count, check.Config == null ? 0 : Read(on).InConfig.Count);
        var plain = Config.From(Read("").Values);
        foreach (var p in typeof(Config).GetProperties().Where(p => p.GetMethod is { IsStatic: false } && p.PropertyType.IsValueType && p.Name != nameof(Config.AboutChance) || p.PropertyType == typeof(string)))
            Assert.Equal(p.GetValue(plain), p.GetValue(check.Config));
        Assert.Equal(plain.ToolsOff, check.Config!.ToolsOff);
    }

    [Fact]
    public void Both_repos_ship_the_same_rules_and_starter()
    {
        foreach (var name in new[] { "settings.json", "cinder.toml.example" })
            Assert.Equal(File.ReadAllText(Path.Join(Repo, "../cinder-ui", name)), File.ReadAllText(Path.Join(Repo, name)));
    }

    [Fact]
    public void The_shipped_starter_and_rules_are_current()
    {
        Assert.Equal(ConfigFile.Starter(), File.ReadAllText(Path.Join(Repo, "cinder.toml.example")));
        Assert.All(Rule.All.Value.Keys, k => Assert.Contains(k, Settings.All.Keys));
    }

    [Fact]
    public void The_docs_list_every_setting()
    {
        Assert.Contains(ConfigFile.Table(), File.ReadAllText(Path.Join(Repo, "docs/CONFIG.md")));
        Assert.All(Settings.All.Values, s => Assert.DoesNotContain("\n", s.Help));
    }

    [Theory]
    [InlineData("docs/CONFIG.md")]
    [InlineData("docs/CUSTOMIZE.md")]
    public void Examples_in_the_docs_are_valid(string doc)
    {
        File.WriteAllText(Path.Join(folder, "luna.md"), "You are Luna.");
        File.WriteAllText(Path.Join(folder, "tone.txt"), "them: hi\nyou: good evening\n");
        var blocks = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Join(Repo, doc)), "```\n(\\[.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.NotEmpty(blocks);
        foreach (System.Text.RegularExpressions.Match m in blocks)
        {
            Read(m.Groups[1].Value);
            var check = new ConfigCheck(Settings.Read(Path.Join(folder, "cinder.env")), root: Fill(folder), displayUp: _ => true);
            Assert.True(check.Ok, m.Value + check.Summary());
        }
    }

    static string Fill(string folder)
    {
        foreach (var name in new[] { "persona.md", "appearance.md" }) File.WriteAllText(Path.Join(folder, name), "x");
        return folder;
    }

    [Fact]
    public void Model_settings_reach_ollama()
    {
        var c = Config.From(Read("chat_temperature = 0.3\nchat_top_p = 0.8\nchat_repeat_penalty = 1.0\nollama_num_ctx = 4096\nchat_keep_alive = \"-1\"\n").Values);
        var llm = Assert.IsType<OllamaClient>(Providers.Chat(c, "m", true));
        Assert.Equal((0.3, 0.8, 1.0, 4096, "-1m"), (llm.Temperature, llm.TopP, llm.RepeatPenalty, llm.NumCtx, llm.KeepAlive));
        var old = Assert.IsType<OllamaClient>(Providers.Chat(new Config(), "m", true));
        Assert.Equal((0.9, 0.9, 1.15, 8192, "24h"), (old.Temperature, old.TopP, old.RepeatPenalty, old.NumCtx, old.KeepAlive));
        Assert.Contains("OLLAMA_NUM_CTX is 4096", Check("ollama_num_ctx = 4096").Summary());
    }

    [Fact]
    public async Task A_tool_that_is_off_stays_off()
    {
        var rig = new ToolRig();
        using var memory = rig.Memory;
        rig.Memory.SetState("web_on", "1");
        rig.Tools.TurnOff(Tools.Without(["web", "react"], []));
        Assert.DoesNotContain("react", rig.Tools.SchemasFor("hi").Select(s => (string)s!["function"]!["name"]!));
        Assert.Contains("turned off here", await rig.Tools.Dispatch("web_search", new JsonObject { ["query"] = "x" }, rig.Ctx));
        rig.Tools.TurnOff(Tools.Without(["context"], []));
        Assert.DoesNotContain("keep_messages", rig.Tools.Kept(Tools.WithCurate(rig.Tools.SchemasFor("hi"))).Select(s => (string)s!["function"]!["name"]!));
    }

    [Fact]
    public void Only_some_tools()
    {
        var gone = Tools.Without([], ["pictures", "react"]);
        var left = Tools.Schemas().Select(s => (string)s!["function"]!["name"]!).Except(gone).Order(StringComparer.Ordinal);
        Assert.Equal(["generate_image", "react", "reply_to", "send_message", "set_avatar", "start_typing", "think"], left);
        Assert.Empty(Tools.Without(["send_message", "reply_to"], []));
    }

    [Fact]
    public void The_log_can_go_to_a_file_too()
    {
        var path = Path.Join(folder, "logs", "her.log");
        var screen = new CaptureOutput();
        var output = new CopiedOutput(screen, path, ToolKit.Platform().Clock);
        output.Print("one");
        output.Print("two");
        Assert.Equal(["one", "two"], screen.Lines);
        Assert.Matches("^\\d{4}-\\d\\d-\\d\\d \\d\\d:\\d\\d:\\d\\d one\n.* two\n$", File.ReadAllText(path));
        var broken = new CopiedOutput(screen, "/proc/nope/her.log", ToolKit.Platform().Clock);
        broken.Print("three");
        broken.Print("four");
        Assert.Single(screen.Lines, l => l.StartsWith("can't write LOG_FILE"));
    }

    [Fact]
    public void Every_tool_is_in_a_group()
    {
        var names = Tools.Schemas().Select(s => (string)s!["function"]!["name"]!).ToHashSet();
        Assert.Empty(names.Except(Tools.Groups.Values.SelectMany(g => g)).Except(Tools.Core));
        Assert.Empty(Tools.Groups.Values.SelectMany(g => g).Except(names));
        foreach (var key in new[] { "TOOLS_OFF" })
            Assert.Contains(string.Join(", ", Tools.Groups.Keys), Settings.All[key].Help);
    }
}
