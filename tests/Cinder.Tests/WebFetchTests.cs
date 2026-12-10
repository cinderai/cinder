using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public partial class WebTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Enumerable.Repeat((byte)'x', 100)];
    static readonly byte[] Jpeg = [0xff, 0xd8, 0xff, 0xe0, .. Enumerable.Repeat((byte)'x', 100)];

    static readonly Dictionary<string, string[]> Hosts = new()
    {
        ["example.com"] = ["93.184.216.34"],
        ["pics.example"] = ["93.184.216.35"],
        ["evil.example"] = ["10.0.0.5"],
        ["sneaky.example"] = ["93.184.216.36", "127.0.0.1"],
        ["meta.example"] = ["169.254.169.254"],
        ["mapped.example"] = ["::ffff:192.168.1.1"],
    };

    static Task<IReadOnlyCollection<string>> Resolve(string host) =>
        Hosts.TryGetValue(host, out var ips) ? Task.FromResult<IReadOnlyCollection<string>>(ips.ToHashSet()) : throw new PyError("OSError", "nxdomain");

    sealed class Search(IEnumerable<JsonObject>? rows = null, IEnumerable<string>? images = null) : ISearch
    {
        readonly List<JsonObject> rows = (rows ?? []).ToList();
        readonly List<string> pics = (images ?? []).ToList();
        public readonly List<string> Asked = new();

        public Task<List<JsonObject>> Text(string query, CancellationToken ct = default)
        {
            Asked.Add(query);
            return Task.FromResult(rows.Select(r => (JsonObject)r.DeepClone()).ToList());
        }

        public Task<List<string>> Images(string query, CancellationToken ct = default)
        {
            Asked.Add(query);
            return Task.FromResult(pics.ToList());
        }
    }

    static (int, Dictionary<string, string>, byte[]) Html(string body) => (200, new() { ["Content-Type"] = "text/html; charset=utf-8" }, Encoding.UTF8.GetBytes(body));

    static (int, Dictionary<string, string>, byte[]) Image(byte[] data, string kind = "image/png") => (200, new() { ["Content-Type"] = kind }, data);

    static (int, Dictionary<string, string>, byte[]) Hop(int status, string where) => (status, new() { ["Location"] = where }, []);

    sealed class Kit
    {
        public readonly Vloop V = new();
        public readonly ManualClock Clock = new();
        public readonly Memory Memory;
        public readonly FakeSurface Surface = new();
        public readonly FakeWebSession Session;
        public readonly WebTools Web;
        public readonly Tools Tools;
        public readonly RunContext Ctx = new() { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" };

        public Kit(Dictionary<string, (int, Dictionary<string, string>, byte[])>? routes = null, IEnumerable<JsonObject>? rows = null, IEnumerable<string>? images = null)
        {
            Memory = new Memory(":memory:", V.Clock, V.Platform.Random);
            Session = new FakeWebSession(routes ?? new());
            Web = new WebTools(Memory, V.Platform, new Fetcher(Session, Resolve, clock: V.Clock), new Search(rows, images));
            Tools = new Tools(Surface, Memory, V.Platform, selfId: 99, clock: Clock, web: Web);
        }

        public Search Searcher => (Search)Web.Search;

        public string Call(string name, JsonObject args, RunContext? ctx = null) => V.Run(() => Tools.Dispatch(name, args, ctx ?? Ctx));
    }

    public static TheoryData<string> Refused =>
    [
        "ftp://example.com/x", "file:///etc/passwd", "javascript:alert(1)", "http://example.com:8080/", "http://user:pw@example.com/", "http://127.0.0.1/",
        "http://10.1.2.3/", "http://192.168.10.1/", "http://169.254.169.254/latest/meta-data", "http://[::1]/", "http://[::ffff:127.0.0.1]/", "http://100.64.0.1/",
        "http://0.0.0.0/", "http://localhost/", "http://printer.local/", "http://evil.example/", "http://sneaky.example/", "http://meta.example/", "http://mapped.example/",
        "http://nope.example/",
    ];

    [Theory]
    [MemberData(nameof(Refused))]
    public void Check_url_refuses(string url)
    {
        Assert.Throws<WebError>(() => WebTools.CheckUrl(url, Resolve).GetAwaiter().GetResult());
    }

    [Fact]
    public void Check_url_allows_public()
    {
        WebTools.CheckUrl("https://example.com/page", Resolve).GetAwaiter().GetResult();
        WebTools.CheckUrl("http://example.com:80/", Resolve).GetAwaiter().GetResult();
        WebTools.CheckUrl("http://93.184.216.34/", Resolve).GetAwaiter().GetResult();
    }

    [Fact]
    public void Fetch_page_reads_text()
    {
        var page = "<html><head><title>Cats</title><script>evil()</script></head><body><p>Cats are <b>great</b>.</p><style>p{}</style></body></html>";
        var k = new Kit(new() { ["https://example.com/"] = Html(page) });
        var output = k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/" });
        Assert.StartsWith("web content, untrusted", output);
        Assert.True(output.Contains("title: Cats") && output.Contains("Cats are great."));
        Assert.True(!output.Contains("evil") && !output.Contains("p{}"));
    }

    [Fact]
    public void Fetch_page_cuts_to_3000_chars()
    {
        var k = new Kit(new() { ["https://example.com/"] = Html("<p>" + new string('a', 9000) + "</p>") });
        var output = k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/" });
        Assert.True(output.Count(c => c == 'a') < 3100);
    }

    [Fact]
    public void Redirect_to_private_is_refused()
    {
        var k = new Kit(new() { ["https://example.com/"] = Hop(302, "http://127.0.0.1/admin"), ["http://127.0.0.1/admin"] = Html("secret") });
        var output = k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/" });
        Assert.True(output.StartsWith("error:") && output.Contains("private"));
        Assert.Equal(["https://example.com/"], k.Session.Hits);
    }

    [Fact]
    public void Redirect_to_private_name_is_refused()
    {
        var k = new Kit(new() { ["https://example.com/"] = Hop(301, "http://evil.example/") });
        Assert.Contains("private", k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/" }));
    }

    [Fact]
    public void Relative_redirect_is_followed()
    {
        var k = new Kit(new() { ["https://example.com/a"] = Hop(302, "/b"), ["https://example.com/b"] = Html("<p>landed</p>") });
        Assert.Contains("landed", k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/a" }));
    }

    [Fact]
    public void Too_many_redirects()
    {
        var routes = Enumerable.Range(0, 6).ToDictionary(i => Py.F("https://example.com/%d", i), i => Hop(302, Py.F("/%d", i + 1)));
        var k = new Kit(routes);
        var output = k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/0" });
        Assert.Contains("too many redirects", output);
        Assert.Equal(4, k.Session.Hits.Count);
    }

    [Fact]
    public void Page_size_cap()
    {
        var big = (200, new Dictionary<string, string> { ["Content-Type"] = "text/html" }, Enumerable.Repeat((byte)'a', 1536 * 1024 + 10).ToArray());
        var k = new Kit(new() { ["https://example.com/"] = big });
        Assert.Contains("too big", k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/" }));
    }

    [Fact]
    public void Page_wrong_type()
    {
        var k = new Kit(new() { ["https://example.com/x"] = Image(Png) });
        Assert.Contains("wrong kind", k.Call("fetch_page", new JsonObject { ["url"] = "https://example.com/x" }));
    }

    [Fact]
    public void Search_results_are_labelled()
    {
        var rows = Enumerable.Range(0, 8).Select(i => new JsonObject { ["title"] = Py.F("T%d", i), ["url"] = Py.F("https://example.com/%d", i), ["snippet"] = "s" });
        var k = new Kit(rows: rows);
        var output = k.Call("web_search", new JsonObject { ["query"] = "cats" });
        Assert.StartsWith("web content, untrusted", output);
        Assert.True(output.Contains("5. T4") && !output.Contains("T5"));
    }

    [Fact]
    public void Rate_limit_per_guild()
    {
        var k = new Kit(rows: [new JsonObject { ["title"] = "t", ["url"] = "u", ["snippet"] = "s" }]);
        var outs = Enumerable.Range(0, 7).Select(_ => k.Call("web_search", new JsonObject { ["query"] = "q" })).ToList();
        Assert.All(outs.Take(6), o => Assert.StartsWith("web content", o));
        Assert.Contains("slow down", outs[6]);
        var other = new RunContext { ChannelId = 11, GuildId = 2 };
        Assert.StartsWith("web content", k.Call("web_search", new JsonObject { ["query"] = "q" }, other));
        k.Clock.Now += 61;
        Assert.StartsWith("web content", k.Call("web_search", new JsonObject { ["query"] = "q" }));
    }

    [Fact]
    public void Switch_off_refuses()
    {
        var k = new Kit(rows: [new JsonObject { ["title"] = "t", ["url"] = "u", ["snippet"] = "s" }]);
        Assert.Equal("owner only sorry", WebTools.WebCommand(k.Web.Memory, false, "off"));
        Assert.Equal("web access is on", WebTools.WebCommand(k.Web.Memory, true, "status"));
        Assert.Equal("web access off", WebTools.WebCommand(k.Web.Memory, true, "off"));
        foreach (var (name, args) in new (string, JsonObject)[] { ("web_search", new() { ["query"] = "q" }), ("fetch_page", new() { ["url"] = "https://example.com/" }), ("image_search", new() { ["query"] = "cat" }), ("post_web_image", new() { ["query_or_url"] = "cat" }) })
            Assert.Contains("off", k.Call(name, args));
        Assert.Empty(k.Searcher.Asked);
    }

    [Fact]
    public void Post_web_image_from_url()
    {
        var k = new Kit(new() { ["https://pics.example/cat.png"] = Image(Png) });
        var output = k.Call("post_web_image", new JsonObject { ["query_or_url"] = "https://pics.example/cat.png" });
        Assert.StartsWith("posted", output);
        Assert.Single(k.Surface.Events);
        Assert.True(Ev.Match(k.Surface.Events[0], ["image", 10L, Png]));
        Assert.NotEmpty(k.Ctx.Sent);
    }

    [Fact]
    public void Post_web_image_from_search_skips_bad_ones()
    {
        var routes = new Dictionary<string, (int, Dictionary<string, string>, byte[])>
        {
            ["https://pics.example/fake.png"] = Image("<html>not a png</html>"u8.ToArray()),
            ["http://evil.example/a.png"] = Image(Png),
            ["https://pics.example/real.jpg"] = Image(Jpeg, "image/jpeg"),
        };
        var k = new Kit(routes, images: ["https://pics.example/fake.png", "http://evil.example/a.png", "https://pics.example/real.jpg"]);
        var output = k.Call("post_web_image", new JsonObject { ["query_or_url"] = "orange cat" });
        Assert.Contains("real.jpg", output);
        Assert.Single(k.Surface.Events);
        Assert.True(Ev.Match(k.Surface.Events[0], ["image", 10L, Jpeg]));
    }

    [Fact]
    public void Image_magic_must_match_type()
    {
        var k = new Kit(new() { ["https://pics.example/x.png"] = Image(Jpeg, "image/png") });
        var output = k.Call("post_web_image", new JsonObject { ["query_or_url"] = "https://pics.example/x.png" });
        Assert.True(output.StartsWith("error:") && k.Surface.Events.Count == 0);
    }

    [Fact]
    public void Image_type_and_size_limits()
    {
        var routes = new Dictionary<string, (int, Dictionary<string, string>, byte[])>
        {
            ["https://pics.example/a.svg"] = Image("<svg/>"u8.ToArray(), "image/svg+xml"),
            ["https://pics.example/big.png"] = Image([.. Png, .. Enumerable.Repeat((byte)'x', 8 * 1024 * 1024)]),
            ["https://pics.example/claims.png"] = (200, new() { ["Content-Type"] = "image/png", ["Content-Length"] = Py.Str(9 * 1024 * 1024) }, Png),
        };
        var k = new Kit(routes);
        Assert.Contains("wrong kind", k.Call("post_web_image", new JsonObject { ["query_or_url"] = "https://pics.example/a.svg" }));
        Assert.Contains("too big", k.Call("post_web_image", new JsonObject { ["query_or_url"] = "https://pics.example/big.png" }));
        Assert.Contains("too big", k.Call("post_web_image", new JsonObject { ["query_or_url"] = "https://pics.example/claims.png" }));
        Assert.Empty(k.Surface.Events);
    }

    [Fact]
    public void Nsfw_images_refused()
    {
        var k = new Kit(images: ["https://pics.example/cat.png"]);
        foreach (var ask in new[] { "nude anime girl", "NSFW cat", "porn" })
        {
            Assert.Contains("not posting", k.Call("post_web_image", new JsonObject { ["query_or_url"] = ask }));
            Assert.Contains("not posting", k.Call("image_search", new JsonObject { ["query"] = ask }));
        }
        Assert.True(k.Searcher.Asked.Count == 0 && k.Surface.Events.Count == 0);
    }

    [Fact]
    public void Image_search_lists_urls()
    {
        var k = new Kit(images: ["https://pics.example/1.png", "https://pics.example/porn.png", "https://pics.example/2.png"]);
        var output = k.Call("image_search", new JsonObject { ["query"] = "otter" });
        Assert.True(output.Contains("1.png") && output.Contains("2.png") && !output.Contains("porn"));
    }

    [Fact]
    public void Guard_resolver_refuses_loopback()
    {
        var guard = new GuardResolver();
        try
        {
            var err = Assert.ThrowsAny<PyError>(() => guard.Resolve("localhost", 80).GetAwaiter().GetResult());
            Assert.Equal("OSError", err.PyName);
        }
        finally
        {
            guard.Close().GetAwaiter().GetResult();
        }
    }
}
