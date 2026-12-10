using System.Text.Json;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class FakeAccount(params string[] names) : IAccount
{
    public readonly List<object?[]> Calls = new();
    public HashSet<string> MemberNames = names.Length > 0 ? names.ToHashSet() : ["mia", "neddy", "toast"];

    public Task Presence(string kind, string text)
    {
        Calls.Add(["presence", kind, text]);
        return Task.CompletedTask;
    }

    public Task Edit(string field, byte[] data)
    {
        Calls.Add(["edit", field, data]);
        return Task.CompletedTask;
    }

    public Task Bio(string text)
    {
        Calls.Add(["bio", text]);
        return Task.CompletedTask;
    }

    public Task Username(string name)
    {
        Calls.Add(["edit", "username", name]);
        return Task.CompletedTask;
    }

    public IReadOnlyList<string> Names() => MemberNames.ToList();
}

public class RouteSession(Dictionary<string, (int Status, Dictionary<string, string> Headers, byte[] Data)> routes) : IWebSession
{
    public static readonly Dictionary<string, string[]> Hosts = new()
    {
        ["example.com"] = ["93.184.216.34"],
        ["pics.example"] = ["93.184.216.35"],
        ["evil.example"] = ["10.0.0.5"],
        ["sneaky.example"] = ["93.184.216.36", "127.0.0.1"],
        ["meta.example"] = ["169.254.169.254"],
        ["mapped.example"] = ["::ffff:192.168.1.1"],
    };

    public static Task<IReadOnlyCollection<string>> Resolve(string host) =>
        Hosts.TryGetValue(host, out var ips) ? Task.FromResult<IReadOnlyCollection<string>>(ips) : throw new PyError("OSError", "nxdomain");

    public readonly List<string> Hits = new();

    public Task<WebResponse> Get(string url, double timeout, CancellationToken ct = default)
    {
        Hits.Add(url);
        var (status, headers, data) = routes[url];
        return Task.FromResult(new WebResponse(status, headers, Chunks(data)));
    }

    static async IAsyncEnumerable<byte[]> Chunks(byte[] data)
    {
        await Task.CompletedTask;
        for (var i = 0; i < data.Length; i += 65536) yield return data[i..Math.Min(data.Length, i + 65536)];
    }

    public static (int, Dictionary<string, string>, byte[]) Image(byte[] data, string kind = "image/png") => (200, new() { ["Content-Type"] = kind }, data);
}

public partial class ProfilesTests
{
    static readonly byte[] BigPng = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, .. Enumerable.Repeat((byte)'x', Profiles.AvatarMin)];
    static readonly byte[] BigWebp = [.. "RIFF"u8.ToArray(), 0, 0, 0, 0, .. "WEBP"u8.ToArray(), .. Enumerable.Repeat((byte)'x', Profiles.AvatarMin)];

    sealed record Kit(ToolRig Rig, Profile Profile, FakeAccount Account)
    {
        public Tools Tools => Rig.Tools;
        public FakeSurface Surface => Rig.Surface;
        public RunContext Ctx => Rig.Ctx;
        public string Call(string tool, object args) => Rig.Call(tool, JsonSerializer.Serialize(args));
    }

    static Kit Make(Dictionary<string, (int, Dictionary<string, string>, byte[])>? routes = null)
    {
        var platform = ToolKit.Platform();
        var memory = new Memory(":memory:", platform.Clock, platform.Random);
        var account = new FakeAccount();
        var profile = new Profile(memory, platform, new Fetcher(new RouteSession(routes ?? new()), RouteSession.Resolve), account);
        var rig = new ToolRig(memory, platform, profile);
        return new Kit(rig, profile, account);
    }


    [Fact]
    public void Status_changes_and_announces()
    {
        var k = Make();
        var output = k.Call("set_status", new { text = "eating toast", kind = "custom" });
        Assert.Contains("changed my status to eating toast", output);
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["presence", "custom", "eating toast"]));
        Assert.Equal("changed my status to eating toast", k.Surface.Events[^1][2]);
        var log = k.Profile.History();
        Assert.True(log[0].Str("kind") == "status" && log[0].Str("user_name") == "mia");
    }

    [Fact]
    public void Status_kinds_and_length()
    {
        var k = Make();
        Assert.StartsWith("error:", k.Call("set_status", new { text = "x", kind = "streaming" }));
        Assert.StartsWith("error:", k.Call("set_status", new { text = new string('x', 129) }));
        Assert.Empty(k.Account.Calls);
        Assert.Contains("changed", k.Call("set_status", new { text = "lofi", kind = "Listening" }));
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["presence", "listening", "lofi"]));
    }

    [Fact]
    public void Status_restored_after_reconnect()
    {
        var k = Make();
        k.Call("set_status", new { text = "minecraft", kind = "playing" });
        k.Account.Calls.Clear();
        ToolKit.Run(k.Profile.Restore());
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["presence", "playing", "minecraft"]));
    }

    [Fact]
    public void Profile_rate_limit_per_kind()
    {
        var k = Make();
        k.Call("set_status", new { text = "one" });
        Assert.Contains("too recently", k.Call("set_status", new { text = "two" }));
        Assert.Contains("changed", k.Call("set_bio", new { text = "hi im cinder" }));
        k.Rig.Clock.Now += 601;
        Assert.Contains("changed", k.Call("set_status", new { text = "three" }));
    }

    [Fact]
    public void Switch_off()
    {
        var k = Make();
        Assert.Equal("owner only sorry", Profiles.ProfileCommand(k.Profile.Memory, false, "off"));
        Assert.Equal("profile changes off", Profiles.ProfileCommand(k.Profile.Memory, true, "off"));
        Assert.Equal("profile changes is off", Profiles.ProfileCommand(k.Profile.Memory, true, "status"));
        foreach (var (name, args) in new (string, object)[] { ("set_bio", new { text = "a" }), ("set_username", new { name = "ember" }), ("set_pronouns", new { text = "she/her" }), ("set_avatar_from_url", new { url = "https://pics.example/a.png" }) })
            Assert.Contains("off right now", k.Call(name, args));
        Assert.Empty(k.Account.Calls);
    }

    [Theory]
    [InlineData("hey @everyone look")]
    [InlineData("@ here hi")]
    [InlineData("join discord.gg/abc123")]
    [InlineData("discord.com/invite/abc")]
    [InlineData("you n1gger")]
    [InlineData("what a fag")]
    [InlineData("@​everyone")]
    public void Bad_text_rejected(string text)
    {
        var k = Make();
        Assert.StartsWith("error:", k.Call("set_bio", new { text }));
        Assert.StartsWith("error:", k.Call("set_status", new { text }));
        Assert.True(k.Account.Calls.Count == 0 && k.Surface.Events.Count == 0);
    }

    [Fact]
    public void Bio_length_and_pronouns_line()
    {
        var k = Make();
        Assert.StartsWith("error:", k.Call("set_bio", new { text = new string('x', 401) }));
        k.Call("set_pronouns", new { text = "she/her" });
        k.Call("set_bio", new { text = "gray cat girl" });
        Assert.True(Cinder.Fakes.Ev.Match(k.Account.Calls[^1], ["bio", "gray cat girl\npronouns: she/her"]));
        Assert.StartsWith("error:", k.Call("set_bio", new { text = new string('y', 395) }));
    }

    [Fact]
    public void Pronouns_stored_in_notes_and_bio()
    {
        var k = Make();
        k.Call("set_bio", new { text = "gray cat girl" });
        k.Rig.Clock.Now += 601;
        var output = k.Call("set_pronouns", new { text = "she/they" });
        Assert.Contains("she/they", output);
        Assert.Equal("she/they", k.Profile.Memory.GetState("pronouns"));
        Assert.Equal(["my pronouns are she/they"], k.Profile.Memory.LatestFacts().Select(f => f.Str("text")));
        Assert.True(Cinder.Fakes.Ev.Match(k.Account.Calls[^1], ["bio", "gray cat girl\npronouns: she/they"]));
        k.Rig.Clock.Now += 601;
        k.Profile.Memory.AddFact("mia's pronouns are they/them");
        k.Call("set_pronouns", new { text = "she/her" });
        Assert.Equal(["mia's pronouns are they/them", "my pronouns are she/her"], Py.Sorted(k.Profile.Memory.LatestFacts().Select(f => f.Str("text"))));
    }

    [Fact]
    public void Pronouns_validation()
    {
        var k = Make();
        Assert.StartsWith("error:", k.Call("set_pronouns", new { text = new string('x', 41) }));
        Assert.StartsWith("error:", k.Call("set_pronouns", new { text = "<script>" }));
    }

    [Fact]
    public void Username_rules()
    {
        var k = Make();
        foreach (var bad in new[] { "x", new string('y', 33), "discordbot", "everyone", "over here", "neddy", "Neddy_", "mia", "toast2", "admin cat", "a@b", "n1gger" })
            Assert.True(k.Call("set_username", new { name = bad }).StartsWith("error:"), bad);
        Assert.Empty(k.Account.Calls);
        Assert.Contains("changed my name to ember", k.Call("set_username", new { name = "ember" }));
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["edit", "username", "ember"]));
    }

    [Fact]
    public void Username_two_per_hour()
    {
        var k = Make();
        Assert.Contains("changed", k.Call("set_username", new { name = "ember" }));
        Assert.Contains("too recently", k.Call("set_username", new { name = "ash" }));
        k.Rig.Clock.Now += 601;
        Assert.Contains("changed", k.Call("set_username", new { name = "ash" }));
        k.Rig.Clock.Now += 601;
        Assert.Contains("twice an hour", k.Call("set_username", new { name = "soot" }));
        k.Rig.Clock.Now += 3600;
        Assert.Contains("changed", k.Call("set_username", new { name = "soot" }));
    }

    [Fact]
    public void Avatar_from_url()
    {
        var k = Make(new() { ["https://pics.example/cat.png"] = RouteSession.Image(BigPng) });
        var output = k.Call("set_avatar_from_url", new { url = "https://pics.example/cat.png" });
        Assert.Contains("changed my pfp", output);
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["edit", "avatar", BigPng]));
        Assert.Equal("https://pics.example/cat.png", k.Profile.History()[0].Str("value"));
    }

    [Fact]
    public void Banner_from_url()
    {
        var k = Make(new() { ["https://pics.example/b.png"] = RouteSession.Image(BigPng) });
        Assert.Contains("changed my banner", k.Call("set_banner_from_url", new { url = "https://pics.example/b.png" }));
        Assert.True(k.Account.Calls.Count == 1 && Cinder.Fakes.Ev.Match(k.Account.Calls[0], ["edit", "banner", BigPng]));
    }

    [Fact]
    public void Avatar_limits()
    {
        var k = Make(new()
        {
            ["https://pics.example/small.png"] = RouteSession.Image(BigPng[..1000]),
            ["https://pics.example/a.webp"] = RouteSession.Image(BigWebp, "image/webp"),
            ["https://pics.example/huge.png"] = RouteSession.Image([.. BigPng, .. Enumerable.Repeat((byte)'x', 8 * 1024 * 1024)]),
            ["https://pics.example/lie.png"] = RouteSession.Image([.. "GIF89a"u8.ToArray(), .. Enumerable.Repeat((byte)'x', Profiles.AvatarMin)]),
            ["https://example.com/r"] = (302, new() { ["Location"] = "http://10.0.0.1/a.png" }, []),
        });
        foreach (var url in new[] { "https://pics.example/small.png", "https://pics.example/a.webp", "https://pics.example/huge.png", "https://pics.example/lie.png", "https://example.com/r", "http://127.0.0.1/a.png", "file:///etc/passwd", "cat pic" })
            Assert.True(k.Call("set_avatar_from_url", new { url }).StartsWith("error:"), url);
        Assert.Empty(k.Account.Calls);
    }

    [Fact]
    public void Avatar_needs_web_on()
    {
        var k = Make(new() { ["https://pics.example/cat.png"] = RouteSession.Image(BigPng) });
        WebTools.WebCommand(k.Profile.Memory, true, "off");
        Assert.Contains("web access is off", k.Call("set_avatar_from_url", new { url = "https://pics.example/cat.png" }));
        Assert.Empty(k.Account.Calls);
    }

    [Fact]
    public void Pronouns_stay_in_prompt_after_wipe()
    {
        var k = Make();
        k.Call("set_pronouns", new { text = "she/her" });
        k.Profile.Memory.WipeFacts();
        var llm = new FakeLLM([Llm.Say("")]);
        var agent = Profiles.AddPronouns(new Agent(llm, k.Tools, "i am a cat", k.Rig.Platform), k.Profile.Memory);
        ToolKit.Run(agent.Run(k.Ctx, [new System.Text.Json.Nodes.JsonObject { ["role"] = "user", ["content"] = "x" }], notes: "some notes"));
        var system = (string)llm.Calls[0].Messages[0]["content"]!;
        Assert.True(system.Contains("Your pronouns are she/her.") && system.Contains("some notes") && system.Contains("i am a cat"));
    }

    [Fact]
    public void Long_bio_announced_short()
    {
        var k = Make();
        k.Call("set_bio", new { text = new string('z', 300) });
        Assert.True(((string)k.Surface.Events[^1][2]!).Length < 110);
        Assert.True(Cinder.Fakes.Ev.Match(k.Account.Calls[^1], ["bio", new string('z', 300)]));
    }

    [Fact]
    public void Profile_text_must_be_clean()
    {
        foreach (var bad in new[] { "watching penis", "sexy cat", "nsfw girl" })
            Assert.Throws<ValueError>(() => Profiles.CheckText(bad));
        Assert.Equal("playing minecraft", Profiles.CheckText("playing minecraft"));
    }
}
