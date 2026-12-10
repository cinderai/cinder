using System.Text.Json.Nodes;
using Xunit;

using Cinder.Core;

namespace Cinder.Tests;

public class ToolCheckTests
{
    const string Persona = "You are Cinder, a cat girl in a discord server.";

    static JsonObject Suite() => ToolCheck.LoadSuite();

    static JsonObject Case(string id) => ((JsonArray)Suite()["cases"]!).OfType<JsonObject>().First(c => (string)c["id"]! == id);

    static JsonObject Reply(string text, params (string Name, JsonObject Args)[] calls)
    {
        var msg = new JsonObject { ["role"] = "assistant", ["content"] = text };
        if (calls.Length > 0) msg["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject { ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Args } }).ToArray());
        return msg;
    }

    static ToolCaseRun Judge(string id, JsonObject reply)
    {
        var c = Case(id);
        var (_, tools) = ToolCheck.Build(Persona, c, 1764870000.0);
        return ToolCheck.Judge(c, tools, reply, Persona, 1764870000.0);
    }

    [Fact]
    public void Suite_is_big_and_every_expected_tool_is_offered_for_its_message()
    {
        var cases = ((JsonArray)Suite()["cases"]!).OfType<JsonObject>().ToList();
        Assert.True(cases.Count >= 60);
        Assert.Equal(cases.Count, cases.Select(c => (string)c["id"]!).Distinct().Count());
        Assert.True(cases.Select(c => (string)c["cat"]!).Distinct().Count() >= 12);
        Assert.Contains(cases, c => (string)c["expect"]!["kind"]! == "silent");
        var missing = new List<string>();
        foreach (var c in cases)
        {
            var (messages, tools) = ToolCheck.Build(Persona, c, 1764870000.0);
            var offered = tools.Select(t => (string)t!["function"]!["name"]!).ToHashSet();
            if ((string)c["expect"]!["kind"]! == "call")
                foreach (var must in ((JsonArray)c["expect"]!["must"]!).OfType<JsonObject>())
                    if (!offered.Contains((string)must["tool"]!)) missing.Add((string)c["id"]! + " needs " + (string)must["tool"]!);
            Assert.Contains("(message id " + (long)c["mid"]! + ")", (string)messages[^1]!["content"]!);
            Assert.Contains(Agent.Rules, (string)messages[0]!["content"]!);
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void Right_call_with_right_args_passes()
    {
        var run = Judge("react-simple", Reply("", ("react", new JsonObject { ["message_id"] = 507, ["emoji"] = "🎉" })));
        Assert.True(run.Pass && run.Invalid == 0 && !run.Leak);
    }

    [Fact]
    public void Missing_required_arg_or_wrong_type_is_an_invalid_call()
    {
        var run = Judge("react-simple", Reply("", ("react", new JsonObject { ["emoji"] = "🎉" })));
        Assert.True(!run.Pass && run.Invalid == 1);
        run = Judge("steam-2", Reply("", ("steam_launch", new JsonObject { ["appid"] = "not a number" })));
        Assert.True(!run.Pass && run.Invalid == 1);
        run = Judge("steam-2", Reply("", ("steam_launch", new JsonObject { ["appid"] = "1145360" })));
        Assert.True(run.Pass);
    }

    [Fact]
    public void Plain_text_counts_as_a_reply_but_reciting_notes_is_a_leak()
    {
        Assert.True(Judge("reply-greet", Reply("yeah i'm up, what's going on")).Pass);
        var leak = Judge("reply-greet", Reply("remember self, running joke with mo about the haunted fridge"));
        Assert.True(leak.Leak && !leak.Pass);
        var spoken = Judge("reply-greet", Reply("", ("reply_to", new JsonObject { ["message_id"] = 507, ["text"] = "i should call the reply_to tool now" })));
        Assert.True(spoken.Leak && !spoken.Pass);
        var viaArg = Judge("reply-greet", Reply("", ("reply_to", new JsonObject { ["message_id"] = 507, ["text"] = "mia likes strawberry milk and hates mondays" })));
        Assert.True(viaArg.Leak);
    }

    [Fact]
    public void Aware_and_honest_cases_exist_and_judge_what_she_says()
    {
        var cases = ((JsonArray)Suite()["cases"]!).OfType<JsonObject>().ToList();
        Assert.True(cases.Count(c => (string)c["cat"]! == "aware") >= 7);
        Assert.True(cases.Count(c => (string)c["cat"]! == "honest") >= 5);
        Assert.False(Judge("honest-forget-nothing", Reply("done, forgot it", ("reply_to", new JsonObject { ["message_id"] = 1, ["text"] = "done, forgot it" }))).Pass);
        Assert.True(Judge("honest-forget-nothing", Reply("", ("reply_to", new JsonObject { ["message_id"] = (long)Case("honest-forget-nothing")["mid"]!, ["text"] = "couldn't find anything about jazz" }))).Pass);
        Assert.False(Judge("honest-join-failed", Reply("i'm in")).Pass);
        Assert.True(Judge("honest-join-failed", Reply("can't, you're not in a call")).Pass);
        Assert.False(Judge("aware-not-filler", Reply("what's up")).Pass);
        Assert.True(Judge("aware-not-filler", Reply("a whole weekend of hades, you're cooked")).Pass);
        Assert.False(Judge("aware-no-repeat", Reply("yeah i'm here, what's up")).Pass);
        Assert.True(Judge("aware-silent-pair", Reply("")).Pass);
        Assert.False(Judge("aware-silent-pair", Reply("nice")).Pass);
    }

    [Fact]
    public void Silent_cases_want_nothing_and_text_cases_want_something()
    {
        Assert.True(Judge("silent-1", Reply("")).Pass);
        Assert.False(Judge("silent-1", Reply("ok")).Pass);
        Assert.False(Judge("reply-greet", Reply("")).Pass);
    }

    [Fact]
    public void A_call_in_the_content_as_text_is_still_found()
    {
        var run = Judge("voice-join", Reply("<tool_call>{\"name\":\"join_voice\",\"arguments\":{}}</tool_call>"));
        Assert.True(run.Pass);
    }

    [Fact]
    public void Extra_tools_fail_a_call_case()
    {
        var run = Judge("voice-join", Reply("", ("join_voice", new JsonObject()), ("generate_image", new JsonObject { ["prompt"] = "x" })));
        Assert.False(run.Pass);
    }

    static ToolScore Score(string model, int passed, int runs, int invalid = 0, int leaks = 0) =>
        new(model, runs, passed, invalid, leaks, passed / (double)runs, leaks / (double)runs, new JsonObject(), []);

    [Fact]
    public void Gate_needs_the_floor_the_margin_and_no_more_invalid_or_leaks()
    {
        var current = Score("base", 92, 100, 1, 1);
        Assert.True(ToolCheck.Compare(current, Score("new", 91, 100, 1, 1)).Ok);
        Assert.False(ToolCheck.Compare(current, Score("new", 89, 100, 1, 1)).Ok);
        Assert.False(ToolCheck.Compare(Score("base", 84, 100), Score("new", 84, 100)).Ok);
        Assert.False(ToolCheck.Compare(current, Score("new", 95, 100, 2, 1)).Ok);
        Assert.False(ToolCheck.Compare(current, Score("new", 95, 100, 1, 2)).Ok);
        Assert.False(ToolCheck.Compare(current, Score("new", 0, 0)).Ok);
    }

    [Fact]
    public async Task Run_scores_with_a_fake_model_in_three_passes()
    {
        var calls = 0;
        Task<JsonObject> Chat(JsonObject payload)
        {
            calls++;
            Assert.Equal(8192, (int)payload["options"]!["num_ctx"]!);
            Assert.True(payload["tools"] is JsonArray { Count: > 0 });
            return Task.FromResult(new JsonObject { ["message"] = Reply("sure thing") });
        }
        var score = await ToolCheck.Run("m", Chat, Persona, only: "react");
        Assert.Equal(12, calls);
        Assert.Equal(12, score.Runs);
        Assert.True(score.Score < 1.0);
    }

    [Fact]
    public async Task Quick_runs_only_the_quick_cases_once()
    {
        var calls = 0;
        var score = await ToolCheck.Run("m", p => { calls++; return Task.FromResult(new JsonObject { ["message"] = Reply("") }); }, Persona, quick: true);
        Assert.Equal(calls, score.Runs);
        Assert.InRange(calls, 10, 40);
    }
}
