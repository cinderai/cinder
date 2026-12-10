using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class TrainToolsTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    [Fact]
    public void Her_replies_become_reply_to_calls_with_the_trigger_message_id()
    {
        memory.SetOptin(7, true);
        memory.LogMessage(1, 7, "mia", "what should we do tonight", messageId: 1400000000000000001, ts: 10);
        memory.LogMessage(1, 99, "Cinder", "movie night obviously", messageId: 1400000000000000002, ts: 11, isBot: true);
        memory.LogMessage(1, 8, "stranger", "ignored person here", messageId: 1400000000000000003, ts: 12);
        memory.LogMessage(1, 99, "Cinder", "not for opted out people", messageId: 1400000000000000004, ts: 13, isBot: true);
        var real = TrainTools.Real(memory, "you are cinder");
        Assert.Single(real);
        var ex = real[0];
        Assert.Equal("real_tool", (string)ex["kind"]!);
        Assert.Equal(7L, (long)ex["user"]!);
        var msgs = (JsonArray)ex["messages"]!;
        Assert.Contains(Agent.Rules, (string)msgs[0]!["content"]!);
        Assert.EndsWith("(message id 1400000000000000001)", (string)msgs[^2]!["content"]!);
        var call = msgs[^1]!["tool_calls"]![0]!["function"]!;
        Assert.Equal("reply_to", (string)call["name"]!);
        Assert.Equal(1400000000000000001L, (long)call["arguments"]!["message_id"]!);
        Assert.Equal("movie night obviously", (string)call["arguments"]!["text"]!);
    }

    [Fact]
    public void Tagged_marks_plain_examples_as_text()
    {
        var plain = new JsonObject { ["messages"] = new JsonArray() };
        var all = TrainTools.Tagged([plain], [new JsonObject { ["kind"] = "real_tool" }]);
        Assert.Equal(["text", "real_tool"], all.Select(e => (string)e["kind"]!).ToArray());
        Assert.False(plain.ContainsKey("kind"));
    }
}
