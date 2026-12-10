using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class RefsTests : IDisposable
{
    static readonly byte[] Png = [.. new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a }, .. Enumerable.Repeat((byte)'x', 20)];
    static readonly byte[] Jpg = [0xff, 0xd8, 0xff, 0xe0, .. Enumerable.Repeat((byte)'y', 20)];
    static readonly byte[] Webp = [.. "RIFF\x10\x00\x00\x00WEBPVP8 "u8.ToArray(), .. Enumerable.Repeat((byte)'z', 20)];

    readonly string tmp = Directory.CreateTempSubdirectory("cinder-refs-").FullName;
    readonly Memory memory = new(":memory:");

    public void Dispose()
    {
        memory.Dispose();
        Directory.Delete(tmp, true);
    }

    static void Touch(string path, double seconds) => File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(seconds));

    static byte[] With(byte[] data, params byte[] extra) => [.. data, .. extra];

    [Fact]
    public void Save_list_load_delete()
    {
        var names = new List<string>();
        var all = new[] { Png, Jpg, Webp };
        for (var i = 0; i < all.Length; i++)
        {
            names.Add(Refs.SaveRef(all[i], tmp));
            Touch(Path.Join(tmp, names[^1]), 1000 + i);
        }
        var listed = Refs.ListRefs(tmp).Select(r => (string)r["name"]!).ToList();
        Assert.Equal(Enumerable.Reverse(names).ToList(), listed);
        Assert.Equal(new[] { Webp, Jpg, Png }, Refs.LoadRefs(tmp).Select(Convert.FromBase64String).ToArray());
        Assert.Equal(Png, Refs.ReadRef(names[0], tmp));
        Assert.True(Refs.DeleteRef(names[0], tmp));
        Assert.False(Refs.DeleteRef(names[0], tmp));
        Assert.Equal(2, Refs.ListRefs(tmp).Count);
    }

    [Fact]
    public void Newest_four_only()
    {
        for (var i = 0; i < 6; i++)
        {
            var name = Refs.SaveRef(With(Png, (byte)i), tmp);
            Touch(Path.Join(tmp, name), 2000 + i);
        }
        var got = Refs.LoadRefs(tmp).Select(b => (int)Convert.FromBase64String(b)[^1]).ToList();
        Assert.Equal([5, 4, 3, 2], got);
    }

    [Fact]
    public void Limits()
    {
        Assert.Throws<ValueError>(() => Refs.SaveRef([.. "GIF89a"u8.ToArray(), .. Enumerable.Repeat((byte)'x', 10)], tmp));
        Assert.Throws<ValueError>(() => Refs.SaveRef([], tmp));
        Assert.Throws<ValueError>(() => Refs.SaveRef([.. Png, .. new byte[Refs.MaxBytes]], tmp));
        Assert.Throws<ValueError>(() => Refs.SaveRef("RIFF\x00\x00\x00\x00WAVE"u8.ToArray(), tmp));
        foreach (var bad in new string?[] { "../x.png", ".png", "a/b.png", "x.txt", "", null })
            Assert.Throws<ValueError>(() => Refs.DeleteRef(bad, tmp));
        File.WriteAllBytes(Path.Join(tmp, "fake.png"), "not a png"u8.ToArray());
        File.WriteAllBytes(Path.Join(tmp, "big.png"), [.. Png, .. new byte[Refs.MaxBytes]]);
        Assert.Empty(Refs.LoadRefs(tmp));
        Assert.Empty(Refs.LoadRefs(Path.Join(tmp, "missing")));
    }

    [Fact]
    public void Too_many_files()
    {
        var old = Refs.MaxFiles;
        Refs.MaxFiles = 2;
        try
        {
            Refs.SaveRef(Png, tmp);
            Refs.SaveRef(Png, tmp);
            Assert.Throws<ValueError>(() => Refs.SaveRef(Png, tmp));
        }
        finally
        {
            Refs.MaxFiles = old;
        }
    }

    [Fact]
    public void Settings()
    {
        Assert.Equal("{\"enabled\": true, \"scale\": 0.6}", Py.JsonDumps(Refs.Settings(tmp)));
        Assert.Equal("{\"enabled\": false, \"scale\": 1.0}", Py.JsonDumps(Refs.SaveSettings(enabled: false, scale: 3, folder: tmp)));
        Assert.Equal("{\"enabled\": false, \"scale\": 1.0}", Py.JsonDumps(Refs.Settings(tmp)));
        File.WriteAllText(Path.Join(tmp, "settings.json"), Py.JsonDumps(new JsonObject { ["enabled"] = "yes", ["scale"] = "x" }));
        Assert.Equal("{\"enabled\": true, \"scale\": 0.6}", Py.JsonDumps(Refs.Settings(tmp)));
        File.WriteAllText(Path.Join(tmp, "settings.json"), "{broken");
        Assert.Equal("{\"enabled\": true, \"scale\": 0.6}", Py.JsonDumps(Refs.Settings(tmp)));
    }

    (Tools Tools, FakeImage Image, ManualClock Clock, RunContext Ctx) Rig()
    {
        var clock = new ManualClock();
        var image = new FakeImage();
        var platform = new Platform
        {
            Clock = SystemClock.Instance,
            Random = Rng.Global,
            Secrets = SystemSecrets.Instance,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = new CaptureOutput(),
            Env = new Env(new Dictionary<string, string>()),
        };
        var tools = new Tools(new FakeSurface(), memory, platform, image: image, deepseek: new FakeDeepSeek(), voice: new FakeVoice(), selfId: 99, screen: new FakeScreen(), clock: clock);
        var ctx = new RunContext { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };
        return (tools, image, clock, ctx);
    }

    [Fact]
    public async Task Self_portrait_sends_refs()
    {
        var (tools, image, _, ctx) = Rig();
        tools.RefsDir = tmp;
        Refs.SaveRef(Png, tmp);
        Refs.SaveSettings(scale: 0.4, folder: tmp);
        ctx.TriggerText = "draw a selfie";
        ctx.Pictures = 0;
        await tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "me at the beach", ["of_myself"] = true }, ctx);
        var (sent, scale) = image.Refs[^1];
        Assert.Equal(new[] { Png }, sent!.Select(Convert.FromBase64String).ToArray());
        Assert.Equal(0.4, scale);
    }

    [Fact]
    public async Task Other_pictures_and_disabled_send_none()
    {
        var (tools, image, clock, ctx) = Rig();
        tools.RefsDir = tmp;
        Refs.SaveRef(Png, tmp);
        ctx.TriggerText = "draw a dog";
        ctx.Pictures = 0;
        await tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "a dog" }, ctx);
        Assert.Equal((null, null), image.Refs[^1]);
        Refs.SaveSettings(enabled: false, folder: tmp);
        clock.Now += 100;
        ctx.TriggerText = "draw a selfie";
        ctx.Pictures = 0;
        await tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "me waving", ["of_myself"] = true }, ctx);
        Assert.True(image.Portraits[^1]);
        Assert.Equal((null, null), image.Refs[^1]);
    }

    [Fact]
    public async Task No_refs_still_draws()
    {
        var (tools, image, _, ctx) = Rig();
        tools.RefsDir = Path.Join(tmp, "none");
        ctx.TriggerText = "draw a selfie";
        ctx.Pictures = 0;
        var output = await tools.Dispatch("generate_image", new JsonObject { ["prompt"] = "me reading", ["of_myself"] = true }, ctx);
        Assert.StartsWith("image posted", output);
        Assert.Equal((null, null), image.Refs[^1]);
    }
}
