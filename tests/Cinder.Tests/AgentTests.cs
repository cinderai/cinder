using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class AgentTests
{
    static JsonObject A(object args) => (JsonObject)PyJson.FromPlain(System.Text.Json.JsonSerializer.SerializeToNode(args))!;

    [Fact]
    public void Tool_round()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Call("send_message", A(new { text = "yo" })), Llm.Say("")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "mia: hi");
        Assert.Equal(1, result.ToolCalls);
        Assert.NotEmpty(result.Sent);
        Assert.True(b.Surface.Has("send", 10L, "yo", null));
        Assert.Single(llm.Calls);
    }

    [Fact]
    public void Plain_fallback()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Say("hello there")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "mia: hi");
        Assert.True(result.FellBack);
        Assert.True(b.Surface.Has("send", 10L, "hello there", 500L));
    }

    [Fact]
    public void No_double_send()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Call("send_message", A(new { text = "one" })), Llm.Say("two")]);
        b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "x");
        Assert.Single(b.Surface.Kind("send"));
    }

    [Fact]
    public void Tool_error_continues()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Call("set_avatar"), Llm.Call("send_message", A(new { text = "no avatar yet" })), Llm.Say("")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "x");
        Assert.Equal(1, result.Errors);
        Assert.StartsWith("error:", (string)llm.Calls[1].Messages[^1]["content"]!);
        Assert.True(b.Surface.Has("send", 10L, "no avatar yet", null));
    }

    [Fact]
    public void Bad_tool_calls()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Call("nope"), Llm.Call("react", A(new { emoji = "x" })), Llm.Say("")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "x");
        Assert.Equal(2, result.Errors);
        Assert.Equal("", result.Failed);
    }

    [Fact]
    public void Max_rounds()
    {
        var b = new Bench();
        var llm = new FakeLLM(Enumerable.Range(0, 10).Select(_ => (object)Llm.Call("start_typing")));
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform, maxRounds: 3), "x");
        Assert.Equal(3, result.Rounds);
        Assert.Equal(3, llm.Calls.Count);
    }

    [Fact]
    public void Llm_failure()
    {
        var b = new Bench();
        var llm = new FakeLLM([new RuntimeError("ollama down")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "x");
        Assert.Contains("ollama down", result.Failed);
    }

    [Fact]
    public void System_prompt()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Say("")]);
        b.Ask(new Agent(llm, b.Tools, "i am a cat", b.Platform), "x", notes: "Things you remember:\n- mia likes tea");
        var system = (string)llm.Calls[0].Messages[0]["content"]!;
        Assert.True(system.Contains("i am a cat") && system.Contains("mia likes tea"));
        Assert.Equal(79, llm.Calls[0].Tools!.Count);
    }

    [Fact]
    public void Tool_call_written_as_text_still_runs()
    {
        var names = new HashSet<string> { "reply_to", "send_message" };
        var raw = "reply_to\n{\"name\": \"reply_to\", \"arguments\": {\"message_id\": 5, \"text\": \"hey\"}}";
        Assert.Equal("{\"function\": {\"name\": \"reply_to\", \"arguments\": {\"message_id\": 5, \"text\": \"hey\"}}}", Py.JsonDumps(Agent.TextCall(raw, names)));
        Assert.Null(Agent.TextCall("just chatting {not json}", names));
        Assert.Null(Agent.TextCall("{\"name\": \"wipe\", \"arguments\": {}}", names));
    }

    [Fact]
    public void She_does_not_repeat_herself()
    {
        var b = new Bench();
        var llm = new FakeLLM([Llm.Call("send_message", A(new { text = "same old line" })), Llm.Call("send_message", A(new { text = "same old line!" })), Llm.Say("")]);
        var agent = new Agent(llm, b.Tools, "persona", b.Platform);
        b.Ask(agent, "mia: hi");
        b.Ctx.Sent.Clear();
        var result = b.Ask(agent, "mia: hi again");
        Assert.Equal(0, result.Errors);
        Assert.Single(b.Surface.Kind("send"));
    }

    [Fact]
    public void Broken_tool_call_text_runs_instead_of_being_posted()
    {
        var b = new Bench();
        b.Ctx.Offered = null;
        var raw = "react\n</tool_call>\n{\"name\": \"react\", \"arguments\": {\"message_id\": 500, \"emoji\": \"\U0001f62d\"}}\n</tool_call>";
        var llm = new FakeLLM([Llm.Say(raw), Llm.Say("lmao what")]);
        b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "mia: \U0001f62d cinder");
        Assert.True(b.Surface.Has("react", 500L, "\U0001f62d"));
        Assert.DoesNotContain(b.Surface.Events, e => (string?)e[0] == "send" && ((string)e[2]!).Contains("tool_call"));
    }

    [Fact]
    public void Blocked_plain_reply_gets_the_reason_and_one_more_go()
    {
        var b = new Bench();
        b.Memory.LogMessage(10, 99, "Cinder", "lol no", messageId: 1, isBot: true);
        var llm = new FakeLLM([Llm.Say("lol no"), Llm.Say("ok fine, one more time then")]);
        var result = b.Ask(new Agent(llm, b.Tools, "persona", b.Platform), "mia: hi");
        Assert.NotEmpty(result.Sent);
        Assert.Contains("wasn't sent", (string)llm.Calls[1].Messages[^1]["content"]!);
    }
}
