using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;
using Cinder.Web;
using static Cinder.Tests.TabsKit;

namespace Cinder.Tests;

public sealed class KitReflector : IReflector
{
    public bool Forced;

    public string Request()
    {
        Forced = true;
        return "queued";
    }

    public JsonObject Status() => new() { ["on"] = true, ["queued"] = Forced, ["running"] = false, ["last"] = null, ["new_messages"] = 1, ["need"] = 15, ["waiting"] = "ready" };

    public Task<string> Tick() => Task.FromResult("");
}

[Collection("core")]
public class DashMiscTests : IDisposable
{
    readonly Memory memory = new(":memory:");
    readonly List<Tabs> made = new();

    public void Dispose()
    {
        foreach (var t in made) t.Dispose();
        memory.Dispose();
    }

    Tabs Make()
    {
        var t = Build(memory);
        made.Add(t);
        return t;
    }

    [Fact]
    public void Dashboard_memory_tab()
    {
        var t = Make();
        var d = t.D;
        memory.LogMessage(General, 1, "mia", "hi");
        memory.SetOptin(1, true);
        var r = new KitReflector();
        t.Bot.Reflector = r;
        var o = Run(d, async c =>
        {
            var o = new Dictionary<string, (int Status, JsonNode? Json, byte[] Raw)>();
            o["add"] = await Post(c, d, "/api/facts/add", new Row { ["text"] = "likes cats", ["about"] = "mia", ["kind"] = "preference", ["weight"] = 4 });
            o["self"] = await Post(c, d, "/api/facts/add", new Row { ["text"] = "I owe bo a drawing", ["about"] = "self" });
            o["secret"] = await Post(c, d, "/api/facts/add", new Row { ["text"] = "my password is hunter2" });
            o["badkind"] = await Post(c, d, "/api/facts/add", new Row { ["text"] = "fine", ["kind"] = "orders" });
            o["nobody"] = await Post(c, d, "/api/facts/add", new Row { ["text"] = "fine", ["about"] = "zed" });
            o["edit"] = await Post(c, d, "/api/facts/edit", new Row { ["id"] = PyJson.ToPlain(o["add"].Json!["id"]), ["text"] = "likes cats a lot", ["weight"] = 5 });
            memory.SetSummary(General, "old summary", 1);
            o["sedit"] = await Post(c, d, "/api/memory/summary/edit", new Row { ["channel"] = General.ToString(), ["text"] = "they planned a movie night" });
            o["tab"] = (200, await GetJson(c, "/api/memory?about=mia&weight=4"), []);
            o["kind"] = (200, await GetJson(c, "/api/memory?kind=fact"), []);
            o["sclear"] = await Post(c, d, "/api/memory/summary/clear", new Row { ["channel"] = General.ToString() });
            o["sclear2"] = await Post(c, d, "/api/memory/summary/clear", new Row { ["channel"] = General.ToString() });
            o["reflect"] = await Post(c, d, "/api/memory/reflect");
            return o;
        });
        Assert.True(o["add"].Status == 200 && o["self"].Status == 200);
        Assert.True(o["secret"].Status == 400 && o["badkind"].Status == 400 && o["nobody"].Status == 400);
        Assert.True(o["edit"].Status == 200 && o["sedit"].Status == 200);
        var tab = o["tab"].Json!;
        Assert.Equal([("likes cats a lot", "mia", "preference", 5L)], tab["facts"]!.AsArray().Select(f => ((string?)f!["text"], (string?)f["about"], (string?)f["kind"], (long)f["weight"]!)));
        Assert.Equal(new Dictionary<string, long> { ["mia"] = 1, ["self"] = 1 }, tab["people"]!.AsArray().ToDictionary(p => (string)p!["name"]!, p => (long)p!["count"]!));
        Assert.All(tab["people"]!.AsArray(), p => Assert.Equal(new HashSet<string> { "name", "count" }, p!.AsObject().Select(kv => kv.Key).ToHashSet()));
        Assert.All(tab["facts"]!.AsArray(), f => Assert.Contains((string?)f!["about"], new[] { "mia", "self", "server" }));
        Assert.True((string?)tab["summaries"]![0]!["text"] == "they planned a movie night" && (string?)tab["summaries"]![0]!["name"] == "general");
        Assert.Equal(new HashSet<string?> { "dashboard" }, tab["log"]!.AsArray().Select(x => (string?)x!["source"]).ToHashSet());
        Assert.True((long)tab["reflect"]!["need"]! == 15);
        Assert.Equal(["I owe bo a drawing"], o["kind"].Json!["facts"]!.AsArray().Select(f => (string?)f!["text"]));
        Assert.True(o["sclear"].Status == 200 && o["sclear2"].Status == 404);
        Assert.True(o["reflect"].Status == 200 && r.Forced);
    }

    const long Owner = 5;
    const long Me = 99;
    const long Ch = 10;

    void Seed()
    {
        memory.SetOptin(7, true);
        memory.LogMessage(Ch, 7, "mia", "what game should we play", messageId: 1, ts: 1);
        memory.LogMessage(Ch, 8, "joe", "joe secret thoughts here", messageId: 2, ts: 2);
        memory.LogMessage(Ch, Me, "Cinder", "hades, and joe has to carry", messageId: 3, ts: 3, isBot: true);
        memory.LogMessage(Ch, 7, "mia", "cinder pizza or dumplings", messageId: 4, ts: 4);
        memory.LogMessage(Ch, Me, "Cinder", "dumplings, not even close", messageId: 5, ts: 5, isBot: true);
    }

    List<Row> FeedbackRows() => memory.Sql.Rows("SELECT * FROM feedback ORDER BY id");

    [Fact]
    public void Dashboard_lists_and_removes()
    {
        Seed();
        Feedback.React(memory, 5, Ch, Owner, "👍", true, ownerId: Owner, selfId: Me);
        var t = Make();
        var d = t.D;
        var fid = FeedbackRows()[0].Long("id");
        Run(d, async c =>
        {
            Assert.Equal(401, (await c.Get("/cinder/api/training")).Status);
            var data = (await c.Get("/cinder/api/training", DashKit.K)).Json!;
            Assert.True((long)data["feedback"]!["liked"]! == 1 && (string?)data["rated"]![0]!["reply"] == "dumplings, not even close");
            Assert.Equal("owner", (string?)data["rated"]![0]!["rater"]);
            var r = await c.Post("/cinder/api/training/unrate", new Row { ["id"] = fid }, new Dictionary<string, string> { ["X-Cinder-Key"] = Key, ["X-Cinder-Ask"] = "1" });
            Assert.Equal(403, r.Status);
            Assert.Single(FeedbackRows());
            Assert.Equal(400, (await Post(c, d, "/api/training/unrate", new Row { ["id"] = "x" })).Status);
            Assert.Equal(200, (await Post(c, d, "/api/training/unrate", new Row { ["id"] = fid })).Status);
            Assert.Equal(404, (await Post(c, d, "/api/training/unrate", new Row { ["id"] = fid })).Status);
            return 0;
        });
        Assert.Empty(FeedbackRows());
        Assert.Contains("/api/training/unrate", memory.AuditRows().Select(a => (string?)a.Get("action")));
    }
}
