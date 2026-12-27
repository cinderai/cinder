using System.Text.Json;
using Cinder.Core;
using Cinder.Discord;
using Cinder.Fakes;
using Xunit;

namespace Cinder.Tests;

public sealed class OldEnvTests : IDisposable
{
    const string Old = """
        DISCORD_TOKEN=fakefakefake.abcdef.fakefakefakefake
        ALLOWED_GUILD_ID=100000000000000001
        OWNER_ID=100000000000000002
        DEEPSEEK_API_KEY=sk-fake-old-key
        OLLAMA_URL=http://127.0.0.1:11434/
        LOCAL_MODEL=qwen3-old:8b
        VISION_MODEL=qwen2.5vl:3b
        FILTER_MODEL=qwen3:0.6b
        LLM_TIMEOUT=120
        CONTEXT_TOKENS=6000
        KEEP_WARM=1
        WHISPER_HOTWORDS=Cinder,ned
        TTS_PITCH=1.15
        BARGE_MS=700
        VOICE_SILENCE_MS=600
        IMAGE_IDLE_SECONDS=240
        DESKTOP_DISPLAY=:2
        SCREEN_DISPLAY=:2
        DESKTOP_XAUTH=/home/ned/.Xauthority
        WEB_KEY=old-web-key
        WEB_PORT=8089
        WEB_BIND=127.0.0.1
        BASE_PATH=/cinder
        WEB_OWNER_USER=ned
        SITE_HOST=cinder.example.com
        DISCORD_CLIENT_ID=100000000000000003
        DISCORD_CLIENT_SECRET=old-secret
        PING_HOURS=3
        TALK_REACT=0.25
        INITIATIVE_GAP=30
        INITIATIVE_SKIP=100000000000000004,100000000000000005
        MEMORY_PER_PERSON=80
        TRAIN_BASE_PATH=/srv/cinder/train/base
        TRAIN_PYTHON=/srv/cinder/venv-train/bin/python
        ACTIVITY_TZ=America/Chicago
        HF_TOKEN=unknown-to-her
        """;

    static readonly string Snapshot = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "../../../data/old_env.json"));

    readonly string folder = Directory.CreateTempSubdirectory("cinder-old-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    static string Plain(object? value) => value switch
    {
        null => "null",
        Hidden h => h.Value,
        LlmSettings l => $"{l.Name} {l.Kind} {l.BaseUrl} {l.Model} {l.ApiKey.Value}",
        string s => s.Replace(Config.Root, "ROOT"),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
    };

    SortedDictionary<string, string> Now()
    {
        var path = Path.Join(folder, "cinder.env");
        File.WriteAllText(path, Old);
        var settings = Settings.Read(path);
        var config = Config.From(settings.Values);
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in settings.Values) found["value " + key] = value;
        foreach (var p in typeof(Config).GetProperties().Where(p => p.GetMethod is { IsStatic: false } && p.Name != "EqualityContract")) found["config " + p.Name] = Plain(p.GetValue(config));
        var check = new ConfigCheck(settings, displayUp: _ => true);
        found["problems"] = string.Join('\n', check.Problems.Select(p => p.Text));
        found["features"] = string.Join('\n', check.Features.Select(f => $"{f.Name} {f.On} {f.Why}"));
        using var rig = new Hold();
        var agent = new Agent(new FakeLLM([]), rig.Rig.Tools, "You are Cinder, ned made you.", rig.Rig.Platform);
        found["prompt"] = agent.SystemPrompt("a note");
        found["decide"] = Decider.Prompt + string.Join('\n', Decider.Shots);
        found["follow"] = Convo.AskSet + string.Join('\n', Convo.AskShots);
        found["voice"] = CinderCore.VoicePrompt + string.Join('\n', CinderCore.VoiceShots);
        found["examples"] = string.Join('\n', CinderCore.Shots);
        found["clock"] = CinderCore.ClockNote(1798000000);
        found["tools"] = rig.Rig.Tools.SchemasFor(null).ToJsonString();
        found["tools for draw"] = rig.Rig.Tools.SchemasFor("cinder draw a cat and look it up").ToJsonString();
        found["commands"] = Bot.Tree().ToJsonString() + Bot.PlayTree().ToJsonString();
        found["gate"] = string.Join('\n', Gate.RoleName, Gate.StartName, Gate.StartPost, Gate.ConsentText, Gate.PingText, Gate.YesReply, Gate.NoReply, Gate.DmClosed);
        return found;
    }

    sealed class Hold : IDisposable
    {
        public ToolRig Rig { get; } = new();

        public void Dispose() => Rig.Memory.Dispose();
    }

    [Fact]
    public void An_old_env_file_alone_changes_nothing()
    {
        var now = Now();
        var before = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Snapshot))!;
        Assert.All(before.Where(kv => kv.Key != "features"), kv => Assert.Equal(kv.Value, now[kv.Key]));
        Assert.Subset(now["features"].Split('\n').ToHashSet(), before["features"].Split('\n').ToHashSet());
        Assert.Empty(now.Keys.Where(k => k.StartsWith("value ")).Except(before.Keys));
    }
}
