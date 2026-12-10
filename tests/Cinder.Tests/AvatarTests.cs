using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

[Collection("core")]
public sealed class AvatarTests : IDisposable
{
    const int W = 360, H = 480;
    readonly string tmp = Directory.CreateTempSubdirectory("cinder-avatar-").FullName;
    readonly AvatarBus bus = new();
    readonly CaptureOutput output = new();
    readonly AvatarBus oldBus = Avatar.Bus;
    readonly IOutput oldOut = Avatar.Out;

    public AvatarTests()
    {
        Avatar.Bus = bus;
        Avatar.Out = output;
    }

    public void Dispose()
    {
        Avatar.Bus = oldBus;
        Avatar.Out = oldOut;
        Avatar.EnvelopeHook = w => Avatar.Envelope(w);
        Directory.Delete(tmp, true);
    }

    static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFF;
    }

    static void Chunk(Stream s, string type, byte[] body)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, body.Length);
        s.Write(len);
        var tb = System.Text.Encoding.ASCII.GetBytes(type).Concat(body).ToArray();
        s.Write(tb);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(tb));
        s.Write(crc);
    }

    public static void Png(string path, int w, int h, bool alpha = true, bool gray = false)
    {
        using var f = File.Create(path);
        f.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1a, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, w);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 8;
        head[9] = (byte)(gray ? 0 : alpha ? 6 : 2);
        Chunk(f, "IHDR", head);
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
        {
            var row = new byte[1 + w * (gray ? 1 : alpha ? 4 : 3)];
            for (var y = 0; y < h; y++) z.Write(row);
        }
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    static void Mask(string folder, string name, int w, int h) => Png(Path.Combine(folder, name), w, h, gray: true);

    static void Box(string folder, string name, long[] size) => Png(Path.Combine(folder, name), (int)size[0], (int)size[1]);

    static JsonArray Arr(params object[] xs) => new(xs.Select(x => PyJson.FromPlain(x)).ToArray());

    public static JsonObject BuildAtlas(string folder)
    {
        Directory.CreateDirectory(folder);
        Png(Path.Combine(folder, "base.png"), W, H);
        long[] mouth = [155, 230, 50, 28];
        long[] left = [120, 170, 44, 26], right = [196, 170, 44, 26];
        string[] colors = ["closed", "a", "i", "o", "e", "smile", "sad", "laugh"];
        foreach (var k in colors) Box(folder, Py.F("mouth_%s.png", k), mouth[2..]);
        string[] eye = ["open", "half", "closed", "wide", "happy", "sad"];
        foreach (var k in eye)
        {
            Box(folder, Py.F("eye_%s_l.png", k), left[2..]);
            Box(folder, Py.F("eye_%s_r.png", k), right[2..]);
        }
        Box(folder, "blush.png", [140, 24]);
        var vis = new JsonObject();
        foreach (var k in colors) vis[k] = Py.F("mouth_%s.png", k);
        var states = new JsonObject();
        foreach (var k in eye) states[k] = new JsonObject { ["left"] = Py.F("eye_%s_l.png", k), ["right"] = Py.F("eye_%s_r.png", k) };
        var atlas = new JsonObject
        {
            ["version"] = 1, ["size"] = Arr(W, H), ["base"] = "base.png", ["anchor"] = Arr(180, 290),
            ["mouth"] = new JsonObject { ["rect"] = Arr(155, 230, 50, 28), ["feather"] = 4, ["visemes"] = vis },
            ["eyes"] = new JsonObject { ["rects"] = new JsonObject { ["left"] = Arr(120, 170, 44, 26), ["right"] = Arr(196, 170, 44, 26) }, ["feather"] = 3, ["split"] = true, ["states"] = states },
            ["blush"] = new JsonObject { ["rect"] = Arr(110, 200, 140, 24), ["file"] = "blush.png" },
            ["ears"] = new JsonObject
            {
                ["left"] = new JsonObject { ["poly"] = new JsonArray(Arr(100, 130), Arr(110, 40), Arr(160, 100)), ["pivot"] = Arr(130, 115) },
                ["right"] = new JsonObject { ["poly"] = new JsonArray(Arr(200, 100), Arr(250, 40), Arr(260, 130)), ["pivot"] = Arr(230, 115) },
            },
            ["tail"] = new JsonObject { ["poly"] = new JsonArray(Arr(250, 330), Arr(330, 250), Arr(345, 160), Arr(320, 150), Arr(300, 240), Arr(240, 310)), ["pivot"] = Arr(245, 320), ["segments"] = 4 },
            ["hair"] = new JsonObject { ["poly"] = new JsonArray(Arr(85, 140), Arr(275, 140), Arr(275, 80), Arr(85, 80)), ["pivot"] = Arr(180, 90) },
        };
        Mask(folder, "eyes_mask.png", 44, 26);
        Mask(folder, "mouth_mask.png", 50, 28);
        atlas["eyes"]!["mask"] = "eyes_mask.png";
        atlas["mouth"]!["mask"] = "mouth_mask.png";
        File.WriteAllText(Path.Combine(folder, "atlas.json"), PyJson.Dumps(atlas, JsonStyle.Default with { Indent = 1 }));
        return atlas;
    }

    public static byte[] Tone(double seconds, int rate = 48000, int amp = 12000, int freq = 440, int channels = 2)
    {
        var n = (int)(seconds * rate);
        var output = new byte[n * 2 * channels];
        for (var i = 0; i < n; i++)
        {
            var v = (short)(int)(amp * Math.Sin(2 * Math.PI * freq * i / rate));
            for (var c = 0; c < channels; c++) BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan((i * channels + c) * 2), v);
        }
        return output;
    }

    public static byte[] Silence(double seconds, int rate = 48000, int channels = 2) => new byte[(int)(seconds * rate) * 2 * channels];

    public static byte[] Wav(byte[][] parts, int rate = 48000, int channels = 2)
    {
        var data = parts.SelectMany(p => p).ToArray();
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + data.Length);
        w.Write("WAVEfmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(data.Length);
        w.Write(data);
        return s.ToArray();
    }

    static List<JsonObject?> Drain(AvatarSub sub)
    {
        var output = new List<JsonObject?>();
        while (!sub.Q.Empty()) output.Add(sub.Q.GetNowait());
        return output;
    }

    [Fact]
    public void Envelope_follows_the_audio()
    {
        var env = Avatar.Envelope(Wav([Silence(0.5), Tone(1.0), Silence(0.5)]));
        Assert.InRange(env.Count, 98, 102);
        Assert.All(env, x => Assert.InRange(x, 0, 1));
        Assert.Equal(0, env.Take(24).Max());
        Assert.True(env.Skip(30).Take(40).Min() > 0.9);
        Assert.True(env.TakeLast(10).Max() < 0.05);
    }

    [Fact]
    public void Envelope_smooths_and_handles_junk()
    {
        var env = Avatar.Envelope(Wav([Tone(0.2)]));
        Assert.True(env[0] < env[3]);
        Assert.Empty(Avatar.Envelope("not a wav"u8.ToArray()));
        Assert.Equal(Enumerable.Repeat(0.0, 10), Avatar.Envelope(Wav([Silence(0.2)])));
        Assert.Equal(25, Avatar.Envelope(Wav([Tone(0.5, rate: 16000, channels: 1)], rate: 16000, channels: 1)).Count);
    }

    [Fact]
    public void Guess_is_bounded()
    {
        var env = Avatar.Guess(40);
        Assert.True(env.Count == 136 && env.All(x => 0 <= x && x <= 1));
        Assert.Equal(25, Avatar.Guess(0).Count);
        Assert.Equal(Avatar.MaxEnv, Avatar.Guess(1000000).Count);
    }

    [Fact]
    public void Emotion_from_tags_then_mood()
    {
        Assert.Equal(("laugh", "laugh"), Avatar.Feel("haha [laugh] ok"));
        Assert.Equal(("happy", "giggle"), Avatar.Feel("[giggle] hi"));
        Assert.Equal(("sad", "sigh"), Avatar.Feel("[sigh] fine"));
        Assert.Equal(("surprised", "gasp"), Avatar.Feel("[gasp] no way"));
        Assert.Equal(("smug", "hmm"), Avatar.Feel("[hmm] maybe"));
        Assert.Equal(("happy", "aww"), Avatar.Feel("[aww] cute"));
        Assert.Equal(("sleepy", (string?)null), Avatar.Feel("plain", "sleepy"));
        Assert.Equal(("neutral", (string?)null), Avatar.Feel("plain", "curious"));
        Assert.Equal(("neutral", (string?)null), Avatar.Feel("plain"));
        Assert.Equal(8, Avatar.PlainLen("[laugh] hi  there"));
    }

    static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Clean_whitelists_everything()
    {
        Assert.Equal("neutral", (string)Avatar.Clean(J("""{"type": "speak", "emotion": "evil", "env": [2, -1, 0.5]}"""))!["emotion"]!);
        Assert.Equal("[1.0,0.0,0.5]", PyJson.Dumps(Avatar.Clean(J("""{"type": "speak", "env": [2, -1, 0.5]}"""))!["env"], JsonStyle.Compact));
        var many = new JsonObject { ["type"] = "speak", ["env"] = new JsonArray(Enumerable.Repeat(0.1, 99999).Select(x => (JsonNode?)x).ToArray()) };
        Assert.Equal(Avatar.MaxEnv, ((JsonArray)Avatar.Clean(many)!["env"]!).Count);
        Assert.Null(Avatar.Clean(J("""{"type": "mood", "mood": "evil"}""")));
        Assert.Null(Avatar.Clean(J("""{"type": "nope"}""")));
        Assert.Null(Avatar.Clean("x"));
        Assert.Equal("bmia" + new string('x', 28), (string)Avatar.Clean(new JsonObject { ["type"] = "listening", ["who"] = "<b>mia\n" + new string('x', 99) })!["who"]!);
        Assert.Equal(16, Py.Len((string)Avatar.Clean(new JsonObject { ["type"] = "react", ["emoji"] = string.Concat(Enumerable.Repeat("\U0001F525", 40)) })!["emoji"]!));
        Assert.Null(Avatar.Clean(J("""{"type": "react", "emoji": ""}""")));
        Assert.Equal(15000L, (long)Avatar.Clean(J("""{"type": "emotion", "emotion": "happy", "ms": 1000000000}"""))!["ms"]!);
        Assert.Equal(new HashSet<string> { "t", "type", "text_len", "env", "emotion", "start_ms" }, Avatar.Clean(J("""{"type": "speak", "text_len": 3, "secret": "x"}"""))!.Select(kv => kv.Key).ToHashSet());
    }

    [Fact]
    public void Sse_format()
    {
        var raw = Avatar.Sse(J("""{"type": "idle", "t": 5}"""));
        var text = System.Text.Encoding.UTF8.GetString(raw);
        Assert.True(text.StartsWith("data: ") && text.EndsWith("\n\n") && !text[..^2].Contains('\n'));
        Assert.True(JsonNode.DeepEquals(J("""{"type": "idle", "t": 5}"""), JsonNode.Parse(text[6..])));
    }

    [Fact]
    public void Bus_is_a_noop_without_viewers()
    {
        Assert.False(bus.Publish(J("""{"type": "mood", "mood": "smug"}""")));
        Assert.Equal("smug", bus.Mood);
        Assert.Null(Avatar.Speaking("junk"u8.ToArray(), "hi"));
        Assert.Null(bus.Last);
    }

    [Fact]
    public void Bus_replays_and_drops_slow_clients()
    {
        var h = new AvatarBus(size: 3);
        h.Publish(J("""{"type": "mood", "mood": "hyper"}"""));
        h.Publish(J("""{"type": "thinking"}"""));
        var a = h.Subscribe();
        Assert.Equal(["mood", "thinking"], Enumerable.Range(0, 2).Select(_ => (string)a.Q.GetNowait()!["type"]!));
        var b = h.Subscribe();
        Assert.Equal(2, b.Q.QSize());
        for (var i = 0; i < 3; i++) h.Publish(J("""{"type": "idle"}"""));
        Assert.True(!h.Subs.Contains(b) && b.Dead);
        Assert.Null(b.Q.GetNowait());
        Assert.True(h.Subs.Contains(a) && a.Q.QSize() == 3);
        h.Close();
        Assert.Empty(h.Subs);
        while (a.Q.QSize() > 1) a.Q.GetNowait();
        Assert.Null(a.Q.GetNowait());
    }

    [Fact]
    public void Replay_skips_finished_speech()
    {
        var clock = new ManualClock();
        var h = new AvatarBus(clock: clock);
        h.Publish(new JsonObject { ["type"] = "speak", ["env"] = new JsonArray(Enumerable.Repeat(0.5, 50).Select(x => (JsonNode?)x).ToArray()), ["start_ms"] = 1000 * 1000, ["t"] = 1000 * 1000 });
        clock.Now = 1000.5;
        var again = h.Replay();
        Assert.Equal(["speak"], again.Select(e => (string)e["type"]!));
        Assert.True((long)again[0]["t"]! == 1000500 && 1000500 > (long)again[0]["start_ms"]!);
        Assert.Equal(1000000L, (long)h.Last!["t"]!);
        clock.Now = 1002;
        Assert.Empty(h.Replay());
    }

    [Fact]
    public void Hooks_skip_listening_without_viewers()
    {
        Assert.False(Avatar.Listening("mia"));
        Avatar.Mood("soft");
        Assert.Equal("soft", bus.Mood);
        Assert.False(Avatar.Mood("soft"));
    }

    string AtlasPath => Path.Combine(tmp, "atlas.json");

    [Fact]
    public void Atlas_check_passes_and_catches_problems()
    {
        BuildAtlas(tmp);
        Assert.Empty(Avatar.Check(tmp));
        Assert.Equal(0, Avatar.Main(["avatar.py", "check", tmp]));
        var atlas = (JsonObject)JsonNode.Parse(File.ReadAllText(AtlasPath))!;
        ((JsonObject)atlas["mouth"]!["visemes"]!).Remove("laugh");
        atlas["eyes"]!["states"]!["wide"] = new JsonObject { ["left"] = "eye_wide_l.png", ["right"] = "../x.png" };
        atlas["tail"]!["segments"] = 0;
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Box(tmp, "mouth_a.png", [10, 10]);
        Png(Path.Combine(tmp, "mouth_o.png"), 50, 28, alpha: false);
        File.Delete(Path.Combine(tmp, "mouth_e.png"));
        var bad = string.Join("\n", Avatar.Check(tmp));
        foreach (var part in new[] { "mouth.visemes.laugh missing", "mouth_a.png is 10x10", "mouth_o.png has no alpha", "mouth_e.png missing", "bad file name '../x.png'", "tail.segments" })
            Assert.Contains(part, bad);
        Assert.Equal(1, Avatar.Main(["avatar.py", "check", tmp]));
        Assert.StartsWith("atlas.json", Avatar.Check(Path.Combine(tmp, "nothing"))[0]);
        Assert.Equal(2, Avatar.Main(["avatar.py"]));
    }

    [Fact]
    public void Atlas_check_eye_layouts()
    {
        var atlas = BuildAtlas(tmp);
        atlas["eyes"]!["split"] = false;
        var states = new JsonObject();
        foreach (var k in Avatar.Eyes)
        {
            states[k] = Py.F("eyes_%s.png", k);
            Box(tmp, Py.F("eyes_%s.png", k), [120, 26]);
        }
        atlas["eyes"]!["states"] = states;
        foreach (var k in new[] { "blush", "ears", "tail", "hair" }) atlas.Remove(k);
        ((JsonObject)atlas["eyes"]!).Remove("mask");
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Assert.Empty(Avatar.Check(tmp));
        Mask(tmp, "eyes_mask.png", 120, 26);
        atlas["eyes"]!["mask"] = "eyes_mask.png";
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Assert.Empty(Avatar.Check(tmp));
        Assert.Contains("eyes_mask.png", Avatar.Files(PyJson.ToPlain(atlas)));
        Mask(tmp, "eyes_mask.png", 100, 26);
        Assert.Contains(Avatar.Check(tmp), p => p.StartsWith("eyes.mask", StringComparison.Ordinal));
        Mask(tmp, "eyes_mask.png", 120, 26);
        atlas["eyes"]!["split"] = true;
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Assert.Contains(Avatar.Check(tmp), p => p.Contains("44x26"));
    }

    [Fact]
    public void Masks_are_checked_and_served()
    {
        var atlas = BuildAtlas(tmp);
        Assert.Empty(Avatar.Check(tmp));
        Assert.Subset(Avatar.Files(PyJson.ToPlain(atlas)), new HashSet<string> { "eyes_mask.png", "mouth_mask.png" });
        Mask(tmp, "eyes_mask.png", 10, 10);
        atlas["mouth"]!["mask"] = "gone.png";
        atlas["eyes"]!["mask"] = new JsonObject { ["left"] = "eyes_mask.png", ["right"] = "mouth_mask.png" };
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        var bad = string.Join("\n", Avatar.Check(tmp));
        Assert.Contains("eyes_mask.png is 10x10, wanted 44x26", bad);
        Assert.Contains("mouth_mask.png is 50x28, wanted 44x26", bad);
        Assert.Contains("mouth.mask: gone.png missing", bad);
        ((JsonObject)atlas["eyes"]!).Remove("mask");
        ((JsonObject)atlas["mouth"]!).Remove("mask");
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Assert.Empty(Avatar.Check(tmp));
    }

    [Fact]
    public void Union_eye_mask_size()
    {
        var atlas = BuildAtlas(tmp);
        atlas["eyes"]!["split"] = false;
        var states = new JsonObject();
        foreach (var k in Avatar.Eyes)
        {
            states[k] = Py.F("eyes_%s.png", k);
            Box(tmp, Py.F("eyes_%s.png", k), [120, 26]);
        }
        atlas["eyes"]!["states"] = states;
        File.WriteAllText(AtlasPath, Py.JsonDumps(atlas));
        Assert.Contains(Avatar.Check(tmp), p => p.Contains("eyes_mask.png is 44x26, wanted 120x26"));
        Mask(tmp, "eyes_mask.png", 120, 26);
        Assert.Empty(Avatar.Check(tmp));
    }

    [Fact]
    public void Files_whitelist_only_named_pngs()
    {
        var atlas = PyJson.ToPlain(J("""{"base": "base.png", "mouth": {"visemes": {"a": "a.png", "b": "../c.png"}}, "eyes": {"states": {"open": {"left": "l.png", "right": "r.png"}}}, "blush": {"file": "b.txt"}}"""));
        Assert.Equal(new HashSet<string> { "base.png", "a.png", "l.png", "r.png" }, Avatar.Files(atlas));
    }

    [Fact]
    public void Cli_runs()
    {
        BuildAtlas(tmp);
        Assert.Equal(0, Avatar.Main(["avatar.py", "check", tmp]));
        Assert.EndsWith("ok", output.Lines[^1]);
    }

    [Fact]
    public void Fixture_folder_is_valid()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "../../../../../../cinder-ui/tests/fixtures/avatar");
        if (!Directory.Exists(fixture)) BuildAtlas(fixture = Path.Combine(tmp, "fixture"));
        Assert.Empty(Avatar.Check(fixture));
    }

    [Fact]
    public void Mood_hook_publishes_changes()
    {
        var memory = new Memory(":memory:");
        Vibe.CurrentMood(memory, 1000.0, new PyRandom(3));
        var name = memory.GetState("mood");
        Assert.Equal(name, bus.Mood);
        Vibe.CurrentMood(memory, 1001.0, new PyRandom(3));
        Assert.Equal(name, bus.Mood);
    }

    sealed class Wrap(IAgent inner, Action before) : IAgent
    {
        public ILlmClient Llm => inner.Llm;
        public IToolbox Tools => inner.Tools;
        public IGpu? Gpu => inner.Gpu;
        public Func<string, string>? PromptHook { get => inner.PromptHook; set => inner.PromptHook = value; }
        public string SystemPrompt(string notes = "") => inner.SystemPrompt(notes);

        public Task<RunResult> Run(RunContext ctx, IReadOnlyList<JsonObject> turns, string notes = "", CancellationToken ct = default)
        {
            before();
            return inner.Run(ctx, turns, notes, ct);
        }
    }

    CinderCore Core(CoreRig r, Action before)
    {
        var llm = new FakeLLM([Llm.Call("send_message", CoreRig.Args(("text", "sup"))), Llm.Say("")]);
        var agent = new Wrap(new Agent(llm, new Tools(r.Surface, r.Memory, r.Platform, selfId: 99), "persona", r.Platform), before);
        return new CinderCore(CoreRig.Config(), r.Memory, agent, new Decider(new FakeLLM([]), r.Platform, cooldown: 30), r.Surface, r.Platform);
    }

    [Fact]
    public void Core_thinks_before_the_llm()
    {
        var r = new CoreRig();
        Avatar.Bus = bus;
        var seen = new List<string>();
        var drained = new List<string>();
        var got = r.V.Run(async () =>
        {
            var sub = bus.Subscribe();
            var core = Core(r, () => seen.AddRange(Drain(sub).Select(e => (string)e!["type"]!)));
            var output = await core.OnMessage(CoreRig.Msg("hey cinder", mentioned: true));
            drained.AddRange(Drain(sub).Select(e => (string)e!["type"]!));
            return output;
        });
        Assert.Equal("answered", got);
        Assert.Equal(["thinking"], seen.TakeLast(1));
        Assert.Subset(new HashSet<string> { "mood", "listening", "emotion", "thinking" }, seen.ToHashSet());
        Assert.Contains("listening", seen);
        Assert.Equal(["idle"], drained);
    }

    [Fact]
    public void React_tool_sends_emote()
    {
        var t = new ToolRig();
        var sub = bus.Subscribe();
        t.CallRaw("react", CoreRig.Args(("message_id", 500L), ("emoji", "\U0001F525")));
        var output = Drain(sub);
        Assert.Equal([("react", "\U0001F525")], output.Select(e => ((string)e!["type"]!, (string)e["emoji"]!)));
    }

    [Fact]
    public void Hooks_never_raise()
    {
        bus.Subscribe();
        Avatar.EnvelopeHook = _ => throw new PyError("ZeroDivisionError", "division by zero");
        Assert.Null(Avatar.Speaking("x"u8.ToArray(), "hi"));
        bus.PublishHook = _ => throw new PyError("ZeroDivisionError", "division by zero");
        Assert.False(Avatar.Done());
        Assert.False(Avatar.React("x"));
    }

    [Fact]
    public void Core_does_not_idle_over_speech()
    {
        var r = new CoreRig();
        Avatar.Bus = bus;
        var types = r.V.Run(async () =>
        {
            var sub = bus.Subscribe();
            var core = Core(r, () => bus.Publish(new JsonObject { ["type"] = "speak", ["env"] = new JsonArray(Enumerable.Repeat(0.5, 100).Select(x => (JsonNode?)x).ToArray()) }));
            await core.OnMessage(CoreRig.Msg("hey cinder", mentioned: true));
            return Drain(sub).Select(e => (string)e!["type"]!).ToList();
        });
        Assert.True(types[^1] == "speak" && !types.Contains("idle"));
    }
}
