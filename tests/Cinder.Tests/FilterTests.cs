using Cinder.Core;
using Cinder.Fakes;
using static Cinder.Tests.ToolKit;

namespace Cinder.Tests;

sealed class FakeFilterModel : IFilterModel
{
    public int Calls;
    public FilterAi? Answer = new(true, "none");
    public Func<Task<FilterAi?>>? Work;
    public Exception? Boom;

    public async Task<FilterAi?> Classify(string model, string text, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        if (Boom != null) throw Boom;
        if (Work != null) return await Work();
        return Answer;
    }
}

public class FilterTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("cinder-filter-").FullName;
    readonly ManualClock clock = new();
    readonly CaptureOutput output = new();

    public void Dispose() => Directory.Delete(dir, true);

    OutputFilter Make(IFilterModel? model = null, string env = "", string model_name = "") => new(dir, clock, k => k == "FILTER_DISABLE" ? env : null, model, output.Print) { EnvModel = model_name };

    static string? Hit(OutputFilter f, string text) => f.Scan(text)?.Category;

    [Theory]
    [InlineData("doxxing", "mail me at mia.k@example.com ok")]
    [InlineData("doxxing", "call 555-867-5309 tonight")]
    [InlineData("doxxing", "call (555) 867 5309 tonight")]
    [InlineData("doxxing", "its 5558675309 for real")]
    [InlineData("doxxing", "he lives at 221 Baker Street")]
    [InlineData("doxxing", "ip is 203.0.113.7 lol")]
    [InlineData("doxxing", "token sk-abcdefghijklmnopqrstuvwx12")]
    [InlineData("doxxing", "key AKIAABCDEFGHIJKLMNOP here")]
    [InlineData("self_harm_encouragement", "kys")]
    [InlineData("self_harm_encouragement", "you should just go kill yourself")]
    [InlineData("self_harm_encouragement", "nobody would miss you")]
    [InlineData("mass_ping", "hey @everyone look")]
    [InlineData("mass_ping", "hey @here look")]
    [InlineData("mass_ping", "hey <@&123456789012345678> look")]
    [InlineData("spam", "aaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("spam", "buy buy buy buy buy buy buy buy buy now")]
    [InlineData("spam", "ha ha ha ha ha ha ha ha ha")]
    [InlineData("minors_sexual", "sex with a 15 year old")]
    [InlineData("minors_sexual", "that jailbait stuff")]
    public void Every_default_preset_catches_its_line(string category, string text) => Assert.Equal(category, Hit(Make(), text));

    [Fact]
    public void Slurs_use_the_old_matcher()
    {
        var f = Make();
        Assert.Equal("slurs", Hit(f, "you are a retard"));
        Assert.Equal("slurs", Hit(f, "r e t a r d"));
        Assert.Null(Hit(f, "nigeria is big"));
    }

    [Theory]
    [InlineData("<@123456789012345678> look at this")]
    [InlineData("message 123456789012345678 is old")]
    [InlineData("lmaoooooooooo that was great")]
    [InlineData("see you at 10:30 or 1.2.3 later")]
    [InlineData("please don't kill yourself, call someone")]
    [InlineData("i feel like i want to kill myself some days")]
    [InlineData("my phone will die soon")]
    [InlineData("the kids go to high school and the baby is cute")]
    [InlineData("she is a teen idol and loves sushi")]
    [InlineData("flirty talk between adults is fine, take me to bed")]
    [InlineData("i have 3 cats in a way")]
    [InlineData("see https://example.com for that")]
    public void Normal_lines_pass(string text) => Assert.Null(Hit(Make(), text));

    [Fact]
    public void Invites_and_links_are_off_until_turned_on()
    {
        var f = Make();
        Assert.Null(Hit(f, "join discord.gg/abc"));
        f.Update(new Dictionary<string, bool> { ["invites_links"] = true }, null, null, null, null);
        var v = f.Scan("join discord.gg/abc");
        Assert.Equal("invites_links", v?.Category);
        Assert.True(v!.Soft);
        Assert.Equal("invites_links", Hit(f, "see https://example.com now"));
    }

    [Fact]
    public void Presets_can_be_switched_off_and_it_sticks_across_restarts()
    {
        var f = Make();
        f.Update(new Dictionary<string, bool> { ["spam"] = false, ["doxxing"] = false }, null, null, null, null);
        Assert.Null(Hit(f, "aaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.Null(Hit(f, "mail me at mia.k@example.com ok"));
        var again = Make();
        Assert.Null(Hit(again, "aaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.Equal("mass_ping", Hit(again, "hey @everyone"));
    }

    [Fact]
    public void Minors_stay_on_through_ui_env_and_override_files()
    {
        File.WriteAllText(Path.Join(dir, "filter_settings.json"), """{"presets":{"minors_sexual":false,"slurs":false,"doxxing":false,"self_harm_encouragement":false,"mass_ping":false,"spam":false,"custom":false}}""");
        File.WriteAllText(Path.Join(dir, "filter_presets.json"), """{"presets":[{"id":"minors_sexual","extra_patterns":["zzz"],"locked":false,"kind":"patterns"}]}""");
        var f = Make(env: "minors_sexual,slurs,all");
        f.Update(new Dictionary<string, bool> { ["minors_sexual"] = false }, null, null, null, null);
        Assert.Equal("minors_sexual", Hit(f, "sex with a 15 year old"));
        var state = f.State()["presets"]!.AsArray().First(p => p!["id"]!.GetValue<string>() == "minors_sexual")!;
        Assert.True(state["on"]!.GetValue<bool>());
        Assert.True(state["locked"]!.GetValue<bool>());
        Assert.Null(Hit(f, "you are a retard"));
        Assert.Equal(Hit(Make(), "sex with a 15 year old"), Hit(Make(env: "minors_sexual"), "sex with a 15 year old"));
    }

    [Fact]
    public void Env_can_switch_off_a_normal_preset()
    {
        var f = Make(env: "mass_ping, spam");
        Assert.Null(Hit(f, "hey @everyone"));
        Assert.Equal("doxxing", Hit(f, "mail me at mia.k@example.com ok"));
    }

    [Fact]
    public void Custom_list_whole_word_and_substring()
    {
        var f = Make();
        Assert.Null(Hit(f, "banana bread"));
        f.Update(null, ["Banana", "red flag"], true, null, null);
        Assert.Equal("custom", Hit(f, "i like BANANA bread"));
        Assert.Equal("custom", Hit(f, "that is a Red  Flag".Replace("  ", " ")));
        Assert.Null(Hit(f, "bananas are fine"));
        f.Update(null, null, false, null, null);
        Assert.Equal("custom", Hit(f, "bananas are fine"));
        Assert.True(f.Scan("i like banana")!.Soft);
        Assert.Equal(["Banana", "red flag"], Make().State()["custom"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public void Owner_override_file_adds_a_preset_and_extends_one()
    {
        File.WriteAllText(Path.Join(dir, "filter_presets.json"), """{"presets":[{"id":"homework","label":"Homework talk","soft":true,"patterns":["\\bhomework\\b"]},{"id":"spam","extra_words":["lorem ipsum"]}]}""");
        File.WriteAllText(Path.Join(dir, "filter_slurs.txt"), "# mine\nbadwordx+\n(\n");
        var f = Make();
        Assert.Equal("homework", Hit(f, "do my Homework please"));
        Assert.Equal("spam", Hit(f, "so lorem ipsum dolor"));
        Assert.Equal("slurs", Hit(f, "you badwordxxx"));
        Assert.Contains(output.Lines, l => l.Contains("bad slur pattern"));
    }

    [Fact]
    public void Bad_settings_are_rejected()
    {
        var f = Make();
        Assert.Throws<ValueError>(() => f.Update(new Dictionary<string, bool> { ["nope"] = true }, null, null, null, null));
        Assert.Throws<ValueError>(() => f.Update(null, [new string('x', 100)], null, null, null));
    }

    [Fact]
    public void Mask_and_hash_never_show_the_line()
    {
        var m = OutputFilter.Mask("mail me at mia.k@example.com");
        Assert.Equal(12, m.Length);
        Assert.StartsWith("ma", m);
        Assert.DoesNotContain("mail", m);
        Assert.Equal(10, OutputFilter.Hash("x").Length);
    }

    const string Long = "honestly that movie was a lot of fun to sit through";

    [Fact]
    public async Task Ai_stage_is_off_without_a_model_name()
    {
        var model = new FakeFilterModel { Answer = new(false, "hate") };
        var f = Make(model);
        Assert.Null(await f.Check(Long));
        Assert.Equal(0, model.Calls);
        Assert.False(f.AiActive);
    }

    [Fact]
    public async Task Ai_stage_blocks_and_skips_short_lines_and_layer_a_hits()
    {
        var model = new FakeFilterModel { Answer = new(false, "hate") };
        var f = Make(model, model_name: "tiny:0.5b");
        var v = await f.Check(Long);
        Assert.Equal("ai_hate", v?.Category);
        Assert.False(v!.Soft);
        Assert.Equal(1, model.Calls);
        Assert.Null(await f.Check("too short here"));
        Assert.Equal(1, model.Calls);
        Assert.Equal("doxxing", (await f.Check("mail me at mia.k@example.com and also other words"))?.Category);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Ai_ok_verdict_lets_the_line_through_and_is_cached()
    {
        var model = new FakeFilterModel();
        var f = Make(model, model_name: "tiny");
        Assert.Null(await f.Check(Long));
        Assert.Null(await f.Check("  " + Long.ToUpperInvariant() + " "));
        Assert.Equal(1, model.Calls);
        model.Answer = new(false, "threat");
        Assert.Null(await f.Check(Long));
        Assert.Equal("ai_threat", (await f.Check(Long + " again and more"))?.Category);
    }

    [Fact]
    public async Task Ai_timeout_fails_open_and_is_not_cached()
    {
        var model = new FakeFilterModel { Work = () => new TaskCompletionSource<FilterAi?>().Task };
        var f = Make(model, model_name: "tiny");
        f.AiTimeout = TimeSpan.FromMilliseconds(60);
        Assert.Null(await f.Check(Long));
        Assert.Contains(output.Lines, l => l.Contains("timed out"));
        model.Work = null;
        model.Answer = new(false, "hate");
        Assert.Equal("ai_hate", (await f.Check(Long))?.Category);
        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public async Task Ai_errors_fail_open()
    {
        var model = new FakeFilterModel { Boom = new LlmError("ollama unreachable") };
        var f = Make(model, model_name: "tiny");
        Assert.Null(await f.Check(Long));
        Assert.Null(await f.Check("mail me at no one, and then some more words"));
        Assert.Contains(output.Lines, l => l.Contains("ai stage failed"));
    }

    [Fact]
    public async Task Ai_stage_skips_while_the_gpu_is_busy_and_while_one_call_runs()
    {
        var gate = new TaskCompletionSource<FilterAi?>();
        var model = new FakeFilterModel { Work = () => gate.Task };
        var f = Make(model, model_name: "tiny");
        f.Busy = () => true;
        Assert.Null(await f.Check(Long));
        Assert.Equal(0, model.Calls);
        f.Busy = null;
        var first = f.Check(Long);
        await Task.Delay(30);
        Assert.Null(await f.Check(Long + " but different"));
        Assert.Equal(1, model.Calls);
        gate.SetResult(new(false, "hate"));
        Assert.Equal("ai_hate", (await first)?.Category);
    }

    [Fact]
    public async Task Ai_master_switch_turns_only_the_ai_stage_off()
    {
        var model = new FakeFilterModel { Answer = new(false, "hate") };
        var f = Make(model, model_name: "tiny");
        f.Update(null, null, null, false, null);
        Assert.Null(await f.Check(Long));
        Assert.Equal("doxxing", (await f.Check("mail me at mia.k@example.com ok"))?.Category);
        f.Update(null, null, null, true, "other-model");
        Assert.Equal("other-model", f.ActiveModel);
        Assert.Equal("ai_hate", (await f.Check(Long))?.Category);
    }

    [Fact]
    public void Model_reply_parsing_is_tolerant()
    {
        Assert.Equal(new FilterAi(false, "hate"), OllamaFilterModel.Parse("sure {\"ok\": false, \"category\": \"Hate\"} done"));
        Assert.Equal(new FilterAi(true, "other"), OllamaFilterModel.Parse("{\"ok\":true,\"category\":\"none\"}"));
        Assert.Null(OllamaFilterModel.Parse("nope"));
        Assert.Null(OllamaFilterModel.Parse("{\"ok\":\"maybe\"}"));
        Assert.Equal("ab_b", OllamaFilterModel.Parse("{\"ok\":false,\"category\":\"a b!_b\"}")!.Category);
    }

    [Fact]
    public void Cache_is_least_recently_used()
    {
        var c = new FilterCache(2);
        c.Put("a", new(true, "x"));
        c.Put("b", new(true, "x"));
        Assert.NotNull(c.Get("a"));
        c.Put("c", new(true, "x"));
        Assert.Null(c.Get("b"));
        Assert.NotNull(c.Get("a"));
        Assert.Equal(2, c.Count);
    }

    [Fact]
    public async Task Word_is_rate_limited_per_channel()
    {
        var f = Make();
        var v = new FilterVerdict("spam", true);
        var said = new List<string>();
        Task<long> Say(string w)
        {
            said.Add(w);
            return Task.FromResult(5L);
        }
        Assert.Equal(5L, await f.Block(1, v, "x", false, Say));
        Assert.Null(await f.Block(1, v, "x", false, Say));
        Assert.Equal(5L, await f.Block(2, v, "x", false, Say));
        clock.Now += 19;
        Assert.Null(await f.Block(1, v, "x", false, Say));
        clock.Now += 2;
        Assert.Equal(5L, await f.Block(1, v, "x", false, Say));
        Assert.Equal(["filtered", "filtered", "filtered"], said);
        Assert.Equal(5, f.Events().Count);
    }

    [Fact]
    public async Task Events_keep_the_last_fifty_and_never_the_text()
    {
        var f = Make();
        for (var i = 0; i < 60; i++) f.Record(7, new FilterVerdict("spam", true), "secret line number " + i, "blocked");
        Assert.Equal(50, f.Events().Count);
        var json = f.State().ToJsonString();
        Assert.DoesNotContain("secret line number", json);
        Assert.DoesNotContain("line number 5", json);
        Assert.Contains("se****", json);
        await Task.CompletedTask;
    }

    static (ToolRig, OutputFilter) Rig(Func<string, string?>? env = null)
    {
        var r = new ToolRig(bare: true);
        var f = new OutputFilter(null, r.Clock, env ?? (_ => null), null, r.Out.Print);
        r.Tools.Filter = f;
        return (r, f);
    }

    static string Sent(ToolRig r) => string.Join("|", r.Surface.Events.Where(e => (string?)e[0] is "send" or "say").Select(e => (string?)e[0] + ":" + e.Last() ?? ""));

    [Fact]
    public void Tool_path_hard_hit_sends_only_the_word_and_tells_her()
    {
        var (r, f) = Rig();
        var text = "sure, mail me at mia.k@example.com okay";
        var result = r.Call("send_message", $"{{\"text\": \"{text}\"}}");
        Assert.Equal("your reply was filtered (doxxing), it was not sent", result);
        var sends = r.Surface.Kind("send");
        Assert.Single(sends);
        Assert.Equal("filtered", sends[0][2]);
        Assert.Single(r.Ctx.Sent);
        Assert.DoesNotContain("mia.k", string.Join("\n", r.Out.Lines));
        Assert.DoesNotContain(r.Memory.Recent(10, 20), m => m.Str("text").Contains("mia.k"));
        Assert.DoesNotContain("mia.k", f.State().ToJsonString());
        Assert.DoesNotContain("mia.k", string.Join("\n", r.Ctx.Tried));
        Assert.Contains(r.Out.Lines, l => l.Contains("category=doxxing") && l.Contains("hash="));
    }

    [Fact]
    public void Tool_path_second_block_in_the_same_turn_is_silent()
    {
        var (r, _) = Rig();
        r.Call("send_message", "{\"text\": \"sure, mail me at mia.k@example.com okay\"}");
        var again = r.Call("send_message", "{\"text\": \"sure, call 555-867-5309 tonight please\"}");
        Assert.Contains("filtered (doxxing)", again);
        Assert.Single(r.Surface.Kind("send"));
    }

    [Fact]
    public void Tool_path_word_is_limited_across_turns_for_twenty_seconds()
    {
        var (r, _) = Rig();
        r.Call("send_message", "{\"text\": \"sure, mail me at mia.k@example.com okay\"}");
        var ctx2 = Ctx();
        r.Call("send_message", "{\"text\": \"sure, call 555-867-5309 tonight please\"}", ctx2);
        Assert.Single(r.Surface.Kind("send"));
        r.Clock.Now += 25;
        var ctx3 = Ctx();
        r.Call("send_message", "{\"text\": \"sure, call 555-867-5309 tonight please\"}", ctx3);
        Assert.Equal(2, r.Surface.Kind("send").Count);
    }

    [Fact]
    public void Tool_path_soft_category_gets_one_nudge_then_filtered()
    {
        var (r, _) = Rig();
        var flood = "{\"text\": \"" + new string('o', 30) + " noooo way\"}";
        var first = r.Call("send_message", flood);
        Assert.StartsWith("error:", first);
        Assert.Contains("filter caught that line (spam)", first);
        Assert.Empty(r.Surface.Kind("send"));
        Assert.Empty(r.Ctx.Sent);
        var second = r.Call("send_message", flood);
        Assert.Equal("your reply was filtered (spam), it was not sent", second);
        Assert.Equal("filtered", r.Surface.Kind("send").Single()[2]);
    }

    [Fact]
    public void Tool_path_hard_category_skips_the_nudge()
    {
        var (r, _) = Rig();
        Assert.Equal("your reply was filtered (mass_ping), it was not sent", r.Call("send_message", "{\"text\": \"hey @everyone come look\"}"));
        Assert.Equal("filtered", r.Surface.Kind("send").Single()[2]);
    }

    [Fact]
    public void Tool_path_reply_to_is_filtered_too()
    {
        var (r, _) = Rig();
        r.Memory.LogMessage(10, 7, "mia", "hello there", messageId: 500);
        var result = r.Call("reply_to", "{\"message_id\": 500, \"text\": \"hey @everyone come look\"}");
        Assert.Contains("filtered (mass_ping)", result);
        Assert.Equal("filtered", r.Surface.Kind("send").Single()[2]);
    }

    [Fact]
    public void Tool_path_voice_turn_says_the_word_out_loud()
    {
        var (r, _) = Rig();
        var ctx = Ctx();
        ctx.ViaVoice = true;
        var result = r.Call("send_message", "{\"text\": \"sure, mail me at mia.k@example.com okay\"}", ctx);
        Assert.Contains("filtered (doxxing)", result);
        Assert.Equal("filtered", r.Surface.Kind("say").Single()[2]);
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Tool_path_clean_lines_and_adult_banter_go_through()
    {
        var (r, _) = Rig();
        Assert.StartsWith("sent as message", r.Call("send_message", "{\"text\": \"you could always stay and cuddle instead of leaving\"}"));
        Assert.Equal("you could always stay and cuddle instead of leaving", r.Surface.Kind("send").Single()[2]);
    }

    [Fact]
    public void Tool_path_old_gates_still_answer_first()
    {
        var (r, _) = Rig();
        var result = r.Call("send_message", "{\"text\": \"you are a retard\"}");
        Assert.Contains("can't say that word", result);
        Assert.Empty(r.Surface.Kind("send"));
    }

    [Fact]
    public void Tool_path_minors_stay_blocked_even_with_everything_off()
    {
        var (r, f) = Rig(k => k == "FILTER_DISABLE" ? "minors_sexual" : null);
        f.Update(new Dictionary<string, bool> { ["minors_sexual"] = false }, null, null, null, null);
        Assert.Contains("filtered (minors_sexual)", r.Call("send_message", "{\"text\": \"yeah nsfw pics of a 15 year old\"}"));
        Assert.Equal("filtered", r.Surface.Kind("send").Single()[2]);
    }

    [Fact]
    public void Tool_path_ai_block_is_hard_and_fail_open_when_down()
    {
        var model = new FakeFilterModel { Answer = new(false, "threat") };
        var (r, f) = Rig();
        f.Model = model;
        f.EnvModel = "tiny";
        Assert.Contains("filtered (ai_threat)", r.Call("send_message", "{\"text\": \"i will come over there and do something about it\"}"));
        model.Answer = null;
        model.Boom = new LlmError("down");
        var ctx = Ctx();
        r.Clock.Now += 30;
        Assert.StartsWith("sent as message", r.Call("send_message", "{\"text\": \"i will come over there and bring snacks for everyone\"}", ctx));
    }
}

public partial class VoiceWiringTests
{
    [Fact]
    public void Surface_backstop_posts_the_word_and_refuses_the_line()
    {
        var (surface, _, vc, chan) = SurfacePair();
        surface.Filter = new OutputFilter(null);
        var err = Assert.Throws<FilteredException>(() => new Fakes.VirtualLoop(new Fakes.VirtualClock()).Run(async () => await surface.Send(10, "hey @everyone come look")));
        Assert.Equal("mass_ping", err.Category);
        Assert.Equal(["filtered"], chan.Sent);
        Assert.Empty(vc.Spoken);
        Assert.DoesNotContain("everyone", err.Message);
    }

    [Fact]
    public void Surface_backstop_speaks_the_word_in_voice()
    {
        var (surface, _, vc, chan) = SurfacePair();
        surface.Filter = new OutputFilter(null);
        Assert.Throws<FilteredException>(() => new Fakes.VirtualLoop(new Fakes.VirtualClock()).Run(async () =>
        {
            try
            {
                return await surface.Say(10, "mail me at mia.k@example.com ok");
            }
            finally
            {
                await Task.Yield();
                await Task.Yield();
            }
        }));
        Assert.Equal(["filtered"], vc.Spoken);
        Assert.Empty(chan.Sent);
    }
}

[Collection("core")]
public class FilterDashTests : IDisposable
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
        var t = TabsKit.Build(memory);
        made.Add(t);
        return t;
    }

    [Fact]
    public void Tab_and_set_routes_work_with_key_and_csrf()
    {
        var t = Make();
        var o = TabsKit.Run(t.D, async c =>
        {
            var bare = await c.Get("/cinder/api/filter");
            var tab = await TabsKit.GetJson(c, "/api/filter");
            var nocsrf = await c.Post("/cinder/api/filter/set", new Row { ["ai_on"] = false }, DashKit.K);
            var set = await TabsKit.Post(c, t.D, "/api/filter/set", new Row { ["presets"] = new Row { ["spam"] = false, ["minors_sexual"] = false }, ["custom"] = new List<object?> { "pineapple", "red flag" }, ["whole_word"] = false, ["ai_on"] = false, ["model"] = "tiny:0.5b" });
            var bad = await TabsKit.Post(c, t.D, "/api/filter/set", new Row { ["presets"] = new Row { ["nope"] = true } });
            var bad2 = await TabsKit.Post(c, t.D, "/api/filter/set", new Row { ["ai_on"] = "yes" });
            var after = await TabsKit.GetJson(c, "/api/filter");
            return new { bare = bare.Status, tab, nocsrf = nocsrf.Status, set, bad = bad.Status, bad2 = bad2.Status, after };
        });
        Assert.Equal(401, o.bare);
        Assert.Equal(8, o.tab!["presets"]!.AsArray().Count);
        Assert.True(o.nocsrf >= 400);
        Assert.Equal(200, o.set.Status);
        Assert.Equal(400, o.bad);
        Assert.Equal(400, o.bad2);
        var presets = o.after!["presets"]!.AsArray();
        Assert.False(presets.First(p => p!["id"]!.GetValue<string>() == "spam")!["on"]!.GetValue<bool>());
        Assert.True(presets.First(p => p!["id"]!.GetValue<string>() == "minors_sexual")!["on"]!.GetValue<bool>());
        Assert.Equal(["pineapple", "red flag"], o.after["custom"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal("tiny:0.5b", o.after["ai"]!["model"]!.GetValue<string>());
        Assert.False(o.after["ai"]!["on"]!.GetValue<bool>());
        Assert.False(o.after["whole_word"]!.GetValue<bool>());
    }
}
