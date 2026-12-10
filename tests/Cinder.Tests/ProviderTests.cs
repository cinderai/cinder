using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class ProviderTests
{
    const string Key = "sk-test-fakefakefakefake0001";
    const string AnthropicKey = "sk-ant-fakefakefakefake0002";

    sealed record Hit(string Url, string Body, Dictionary<string, string> Headers);

    sealed class Wire : HttpMessageHandler
    {
        public readonly List<Hit> Hits = new();
        public readonly Queue<(int Status, string Body, Dictionary<string, string> Headers)> Answers = new();
        public Exception? Fail;

        public Wire Answer(int status, string body, Dictionary<string, string>? headers = null)
        {
            Answers.Enqueue((status, body, headers ?? new()));
            return this;
        }

        public Wire Answer(int status, JsonNode body) => Answer(status, body.ToJsonString());

        public HttpClient Client() => new(this) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        public JsonObject Sent(int i) => (JsonObject)JsonNode.Parse(Hits[i].Body)!;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(", ", h.Value);
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Hits.Add(new Hit(request.RequestUri!.ToString(), body, headers));
            if (Fail != null) throw Fail;
            var (status, text, extra) = Answers.Dequeue();
            var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json"), RequestMessage = request };
            foreach (var kv in extra) res.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            return res;
        }
    }

    sealed class Clock : IClock
    {
        public double Now = 1000;
        public readonly List<double> Slept = new();

        public double Time() => Now;

        public double Monotonic() => Now;

        public Task Sleep(double seconds, CancellationToken ct = default)
        {
            Slept.Add(seconds);
            Now += seconds;
            return Task.CompletedTask;
        }

        public Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default) => work(ct);

        public Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) => work(ct);

        public Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default) => Task.FromResult(task.IsCompleted);
    }

    static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    static void Run(Task task) => task.GetAwaiter().GetResult();

    static JsonObject Msg(string role, string content) => new() { ["role"] = role, ["content"] = content };

    static JsonArray ToolList() => new(
        new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = "reply_to",
                ["description"] = "Reply to a message.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["message_id"] = new JsonObject { ["type"] = "integer" }, ["text"] = new JsonObject { ["type"] = "string" } },
                    ["required"] = new JsonArray("message_id", "text"),
                },
            },
        },
        new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = "recall",
                ["description"] = "Look up facts.",
                ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["about"] = new JsonObject { ["type"] = "string" } }, ["required"] = new JsonArray() },
            },
        });

    static JsonObject OpenAiReply(JsonObject message, long prompt = 10, long output = 5) => new()
    {
        ["id"] = "chatcmpl-1",
        ["model"] = "gpt-test",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = "stop" }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = prompt, ["completion_tokens"] = output },
    };

    static JsonObject AnthropicReply(JsonArray content, string stop = "end_turn") => new()
    {
        ["id"] = "msg_1",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = "claude-test",
        ["content"] = content,
        ["stop_reason"] = stop,
        ["usage"] = new JsonObject { ["input_tokens"] = 20, ["output_tokens"] = 7 },
    };

    static List<JsonObject> AddResults(List<JsonObject> messages, JsonObject reply, params string[] results)
    {
        messages.Add(reply);
        var calls = (JsonArray)reply["tool_calls"]!;
        for (var i = 0; i < calls.Count; i++)
            messages.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = calls[i]!["function"]!["name"]!.DeepClone(), ["content"] = results[i] });
        return messages;
    }

    [Fact]
    public void Openai_tool_calls_round_trip_over_several_rounds()
    {
        var wire = new Wire()
            .Answer(200, OpenAiReply(new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new JsonArray(
                    new JsonObject { ["id"] = "call_a", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = "{\"about\": \"mia\"}" } },
                    new JsonObject { ["id"] = "call_b", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = "" } }),
            }))
            .Answer(200, OpenAiReply(new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = "on it",
                ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "call_c", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "reply_to", ["arguments"] = "{\"message_id\": 12, \"text\": \"hi mia\"}" } }),
            }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "" }));
        var llm = new OpenAiClient("https://llm.example.com/v1/", Key, "gpt-test", wire.Client(), new Clock());
        var messages = new List<JsonObject> { Msg("system", "You are Cinder."), Msg("user", "[12] mia: hey") };

        var first = Run(llm.Chat(messages, ToolList()));
        Assert.Equal("", (string)first["content"]!);
        var calls = (JsonArray)first["tool_calls"]!;
        Assert.Equal("call_a", (string)calls[0]!["id"]!);
        Assert.Equal("recall", (string)calls[0]!["function"]!["name"]!);
        Assert.Equal("mia", (string)calls[0]!["function"]!["arguments"]!["about"]!);
        Assert.IsType<JsonObject>(calls[1]!["function"]!["arguments"]);

        var second = Run(llm.Chat(AddResults(messages, first, "mia likes pizza", "error: nothing found"), ToolList()));
        Assert.Equal(12, (long)second["tool_calls"]![0]!["function"]!["arguments"]!["message_id"]!);
        Assert.Equal("on it", (string)second["content"]!);

        var third = Run(llm.Chat(AddResults(messages, second, "sent"), ToolList()));
        Assert.Null(third["tool_calls"]);

        Assert.Equal("https://llm.example.com/v1/chat/completions", wire.Hits[0].Url);
        Assert.Equal("Bearer " + Key, wire.Hits[0].Headers["Authorization"]);
        var sent = wire.Sent(2);
        Assert.Equal("gpt-test", (string)sent["model"]!);
        Assert.False((bool)sent["stream"]!);
        Assert.Equal(ToolList().ToJsonString(), sent["tools"]!.ToJsonString());
        var wireMessages = (JsonArray)sent["messages"]!;
        Assert.Equal(7, wireMessages.Count);
        Assert.Equal("assistant", (string)wireMessages[2]!["role"]!);
        Assert.Null(wireMessages[2]!["content"]);
        Assert.Equal("call_a", (string)wireMessages[2]!["tool_calls"]![0]!["id"]!);
        Assert.Equal("function", (string)wireMessages[2]!["tool_calls"]![0]!["type"]!);
        Assert.Equal("{\"about\":\"mia\"}", (string)wireMessages[2]!["tool_calls"]![0]!["function"]!["arguments"]!);
        Assert.Equal("tool", (string)wireMessages[3]!["role"]!);
        Assert.Equal("call_a", (string)wireMessages[3]!["tool_call_id"]!);
        Assert.Equal("mia likes pizza", (string)wireMessages[3]!["content"]!);
        Assert.Equal("call_b", (string)wireMessages[4]!["tool_call_id"]!);
        Assert.Equal("on it", (string)wireMessages[5]!["content"]!);
        Assert.Equal("call_c", (string)wireMessages[6]!["tool_call_id"]!);
        Assert.All(wireMessages.OfType<JsonObject>(), m => Assert.False(m.ContainsKey("tool_name")));
        Assert.Equal("gpt-test", (string)llm.LastStats!["model"]!);
        Assert.Equal(5, (long)llm.LastStats["tokens"]!);
        Assert.Equal(10, (long)llm.LastStats["prompt_tokens"]!);
    }

    [Fact]
    public void Openai_sends_images_as_data_urls()
    {
        var png = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        var jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);
        var wire = new Wire().Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "{\"scene\": \"a cat\"}" }));
        var vision = new Vision(new OpenAiClient("https://llm.example.com/v1", Key, "vision-test", wire.Client(), new Clock(), "vision"));
        var seen = Run(vision.Ask(Convert.FromBase64String(png), "what is it"));
        Assert.Equal("{\"scene\": \"a cat\"}", seen);
        var content = (JsonArray)wire.Sent(0)["messages"]![0]!["content"]!;
        Assert.Equal("what is it", (string)content[0]!["text"]!);
        Assert.Equal("image_url", (string)content[1]!["type"]!);
        Assert.Equal("data:image/png;base64," + png, (string)content[1]!["image_url"]!["url"]!);
        Assert.Equal(512, (int)wire.Sent(0)["max_tokens"]!);
        Assert.Equal(0.1, (double)wire.Sent(0)["temperature"]!);
        var direct = OpenAiClient.Wire([new JsonObject { ["role"] = "user", ["content"] = "", ["images"] = new JsonArray(jpeg) }]);
        Assert.Equal("data:image/jpeg;base64," + jpeg, (string)direct[0]!["content"]![0]!["image_url"]!["url"]!);
        Assert.Equal("vision", vision.Name);
        Assert.Equal("vision-test", vision.Model);
    }

    [Fact]
    public void Openai_strips_thinking()
    {
        var wire = new Wire()
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "<think>hmm, pizza?</think>\n\npizza for sure", ["reasoning_content"] = "long thoughts" }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "plans</think>dumplings" }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "yes <think>never closed" }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "a" }, new JsonObject { ["type"] = "text", ["text"] = "b" }) }));
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "m", wire.Client(), new Clock());
        Assert.Equal("pizza for sure", (string)Run(llm.Chat([Msg("user", "q")]))["content"]!);
        Assert.Equal("dumplings", (string)Run(llm.Chat([Msg("user", "q")]))["content"]!);
        Assert.Equal("yes", (string)Run(llm.Chat([Msg("user", "q")]))["content"]!);
        var parts = Run(llm.Chat([Msg("user", "q")]));
        Assert.Equal("ab", (string)parts["content"]!);
        Assert.False(parts.ContainsKey("reasoning_content"));
        Assert.False(parts.ContainsKey("thinking"));
    }

    [Fact]
    public void Thinking_models_get_room_to_answer()
    {
        var cut = OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "<think>the user said hi, should I" });
        cut["choices"]![0]!["finish_reason"] = "length";
        var wire = new Wire()
            .Answer(200, cut)
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "<think>short</think>YES" }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "" }));
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "qwen-test", wire.Client(), new Clock());
        Assert.Equal("YES", (string)Run(llm.Chat([Msg("user", "q")], think: false, maxTokens: 4))["content"]!);
        Assert.Equal(512, (int)wire.Sent(0)["max_tokens"]!);
        Assert.Equal(2048, (int)wire.Sent(1)["max_tokens"]!);
        Assert.Equal("", (string)Run(llm.Chat([Msg("user", "q")], maxTokens: 900))["content"]!);
        Assert.Equal(900, (int)wire.Sent(2)["max_tokens"]!);
        Assert.Equal(3, wire.Hits.Count);

        var claude = new Wire()
            .Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "thinking", ["thinking"] = "hmm" }), "max_tokens"))
            .Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "{\"ok\": true}" })));
        var anthropic = new AnthropicClient("https://claude.example.com", AnthropicKey, "m", claude.Client(), new Clock());
        Assert.Equal("{\"ok\": true}", (string)Run(anthropic.Chat([Msg("user", "q")]))["content"]!);
        Assert.Equal(1024, (int)claude.Sent(0)["max_tokens"]!);
        Assert.Equal(4096, (int)claude.Sent(1)["max_tokens"]!);
    }

    [Fact]
    public void Openai_bad_arguments_reach_the_tool_as_text()
    {
        var wire = new Wire().Answer(200, OpenAiReply(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = "",
            ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c1", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = "{about: mia" } }),
        }));
        var reply = Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", wire.Client(), new Clock()).Chat([Msg("user", "q")]));
        Assert.Equal("{about: mia", (string)reply["tool_calls"]![0]!["function"]!["arguments"]!);
    }

    [Fact]
    public void Openai_orphans_and_missing_results_stay_valid()
    {
        var messages = new List<JsonObject>
        {
            Msg("system", "persona"),
            Msg("user", "hey"),
            new() { ["role"] = "assistant", ["content"] = "{\"name\": \"recall\", \"arguments\": {}}" },
            new() { ["role"] = "tool", ["tool_name"] = "recall", ["content"] = "nothing" },
            new() { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = new JsonArray(new JsonObject { ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = new JsonObject { ["about"] = "x" } } }) },
            new() { ["role"] = "tool", ["tool_name"] = "recall", ["content"] = "x is y" },
            new() { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = new JsonArray(
                new JsonObject { ["id"] = "k1", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = new JsonObject() } },
                new JsonObject { ["id"] = "k2", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = new JsonObject() } }) },
            new() { ["role"] = "tool", ["tool_name"] = "recall", ["content"] = "one" },
            Msg("user", "(that wasn't sent)"),
        };
        var wire = OpenAiClient.Wire(messages);
        Assert.Equal("user", (string)wire[3]!["role"]!);
        Assert.Equal("[recall result] nothing", (string)wire[3]!["content"]!);
        Assert.Equal("(called recall {\"about\":\"x\"})", (string)wire[4]!["content"]!);
        Assert.Null(wire[4]!["tool_calls"]);
        Assert.Equal("[recall result] x is y", (string)wire[5]!["content"]!);
        Assert.Equal("k1", (string)wire[7]!["tool_call_id"]!);
        Assert.Equal("k2", (string)wire[8]!["tool_call_id"]!);
        Assert.Equal("(no result)", (string)wire[8]!["content"]!);
        Assert.Equal("(that wasn't sent)", (string)wire[9]!["content"]!);
    }

    [Fact]
    public void Openai_retries_429_and_5xx_with_backoff()
    {
        var clock = new Clock();
        var ok = OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "hi" });
        var wire = new Wire()
            .Answer(429, "{\"error\": {\"message\": \"slow down\"}}", new() { ["Retry-After"] = "3" })
            .Answer(503, "<html>bad gateway</html>")
            .Answer(429, "{}", new() { ["retry-after-ms"] = "250" })
            .Answer(200, ok);
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "m", wire.Client(), clock);
        Assert.Equal("hi", (string)Run(llm.Chat([Msg("user", "q")]))["content"]!);
        Assert.Equal([3.0, 2.0, 0.25], clock.Slept);
        Assert.Equal(4, wire.Hits.Count);

        var tired = new Wire();
        for (var i = 0; i < 4; i++) tired.Answer(500, "{\"error\": {\"message\": \"oops\"}}");
        var err = Assert.Throws<LlmError>(() => Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", tired.Client(), new Clock()).Chat([Msg("user", "q")])));
        Assert.Equal("openai 500: oops", err.PyStr);
        Assert.Equal(4, tired.Hits.Count);

        var flat = new Wire().Answer(400, "{\"error\": {\"message\": \"bad request\"}}");
        Assert.Equal("groq 400: bad request", Assert.Throws<LlmError>(() => Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", flat.Client(), new Clock(), label: "groq").Chat([Msg("user", "q")]))).PyStr);
        Assert.Single(flat.Hits);

        var far = new Wire().Answer(429, "{\"error\": {\"message\": \"quota\"}}", new() { ["Retry-After"] = "600" });
        Assert.Equal("openai 429: quota", Assert.Throws<LlmError>(() => Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", far.Client(), new Clock()).Chat([Msg("user", "q")]))).PyStr);
        Assert.Single(far.Hits);
    }

    [Fact]
    public void Errors_never_show_the_key()
    {
        var wire = new Wire().Answer(401, "{\"error\": {\"message\": \"Incorrect API key provided: " + Key + ". Also sk-proj-****abcd\"}}");
        var err = Assert.Throws<LlmError>(() => Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", wire.Client(), new Clock()).Chat([Msg("user", "q")])));
        Assert.DoesNotContain(Key, err.PyStr);
        Assert.DoesNotContain("abcd", err.PyStr);
        Assert.StartsWith("openai 401: Incorrect API key provided: [hidden]", err.PyStr);

        var odd = new Wire().Answer(200, "not json " + Key);
        var bad = Assert.Throws<LlmError>(() => Run(new OpenAiClient("https://llm.example.com/v1", Key, "m", odd.Client(), new Clock()).Chat([Msg("user", "q")])));
        Assert.DoesNotContain(Key, bad.PyStr);

        var down = new Wire { Fail = new HttpRequestException("boom", new System.Net.Sockets.SocketException(111)) };
        var gone = Assert.Throws<LlmError>(() => Run(new AnthropicClient("https://claude.example.com", AnthropicKey, "m", down.Client(), new Clock()).Chat([Msg("user", "q")])));
        Assert.StartsWith("anthropic unreachable: Cannot connect to host claude.example.com:443", gone.PyStr);

        var cfg = Config.Load("/nonexistent/cinder.env", new Dictionary<string, string> { ["LLM_PROVIDER"] = "openai", ["LLM_API_KEY"] = Key, ["LLM_MODEL"] = "m" });
        Assert.DoesNotContain(Key, cfg.ToString());
        Assert.Contains(Key, cfg.Keys());
    }

    [Fact]
    public void Openai_adapts_to_reasoning_models()
    {
        var wire = new Wire()
            .Answer(400, "{\"error\": {\"message\": \"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.\"}}")
            .Answer(400, "{\"error\": {\"message\": \"Unsupported value: 'temperature' does not support 0.2 with this model. Only the default (1) value is supported.\"}}")
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "ok" }))
            .Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "again" }));
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "o-test", wire.Client(), new Clock());
        Assert.Equal("ok", (string)Run(llm.Chat([Msg("user", "q")], maxTokens: 50, temperature: 0.2))["content"]!);
        var last = wire.Sent(2);
        Assert.False(last.ContainsKey("max_tokens"));
        Assert.Equal(512, (int)last["max_completion_tokens"]!);
        Assert.False(last.ContainsKey("temperature"));
        Run(llm.Chat([Msg("user", "q")], maxTokens: 9, temperature: 0.5));
        Assert.Equal(4, wire.Hits.Count);
        Assert.Equal(512, (int)wire.Sent(3)["max_completion_tokens"]!);
        Assert.False(wire.Sent(3).ContainsKey("temperature"));
    }

    [Fact]
    public void Anthropic_payload_follows_the_messages_api()
    {
        var jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 9, 9]);
        var wire = new Wire().Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hey" })));
        var llm = new AnthropicClient("https://api.anthropic.example.com/", AnthropicKey, "claude-test", wire.Client(), new Clock());
        var messages = new List<JsonObject>
        {
            Msg("system", "You are Cinder."),
            Msg("system", "Rules."),
            Msg("user", "[1] joe: look"),
            new() { ["role"] = "user", ["content"] = "picture", ["images"] = new JsonArray(jpeg) },
            new() { ["role"] = "assistant", ["content"] = "hmm", ["tool_calls"] = new JsonArray(
                new JsonObject { ["id"] = "toolu_1", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = new JsonObject { ["about"] = "joe" } } },
                new JsonObject { ["id"] = "toolu_2", ["function"] = new JsonObject { ["name"] = "reply_to", ["arguments"] = "{\"message_id\": 1, \"text\": \"nice\"}" } }) },
            new() { ["role"] = "tool", ["tool_name"] = "recall", ["content"] = "joe likes cats" },
            new() { ["role"] = "tool", ["tool_name"] = "reply_to", ["content"] = "error: message_id is wrong" },
            Msg("user", "(try again)"),
            Msg("system", "late note"),
        };
        Assert.Equal("hey", (string)Run(llm.Chat(messages, ToolList(), maxTokens: null, temperature: 1.05))["content"]!);
        Assert.Equal("https://api.anthropic.example.com/v1/messages", wire.Hits[0].Url);
        Assert.Equal(AnthropicKey, wire.Hits[0].Headers["x-api-key"]);
        Assert.Equal("2023-06-01", wire.Hits[0].Headers["anthropic-version"]);
        Assert.False(wire.Hits[0].Headers.ContainsKey("Authorization"));
        var sent = wire.Sent(0);
        Assert.Equal("claude-test", (string)sent["model"]!);
        Assert.Equal(1024, (int)sent["max_tokens"]!);
        Assert.Equal(1.0, (double)sent["temperature"]!);
        Assert.Equal("You are Cinder.\n\nRules.", (string)sent["system"]!);
        var tools = (JsonArray)sent["tools"]!;
        Assert.Equal("reply_to", (string)tools[0]!["name"]!);
        Assert.Equal(ToolList()[0]!["function"]!["parameters"]!.ToJsonString(), tools[0]!["input_schema"]!.ToJsonString());
        Assert.Equal("Reply to a message.", (string)tools[0]!["description"]!);
        var wireMessages = (JsonArray)sent["messages"]!;
        Assert.Equal(3, wireMessages.Count);
        var first = (JsonArray)wireMessages[0]!["content"]!;
        Assert.Equal("[1] joe: look", (string)first[0]!["text"]!);
        Assert.Equal("image", (string)first[1]!["type"]!);
        Assert.Equal("image/jpeg", (string)first[1]!["source"]!["media_type"]!);
        Assert.Equal(jpeg, (string)first[1]!["source"]!["data"]!);
        Assert.Equal("picture", (string)first[2]!["text"]!);
        var assistant = (JsonArray)wireMessages[1]!["content"]!;
        Assert.Equal("hmm", (string)assistant[0]!["text"]!);
        Assert.Equal("tool_use", (string)assistant[1]!["type"]!);
        Assert.Equal("joe", (string)assistant[1]!["input"]!["about"]!);
        Assert.Equal(1, (long)assistant[2]!["input"]!["message_id"]!);
        var results = (JsonArray)wireMessages[2]!["content"]!;
        Assert.Equal("tool_result", (string)results[0]!["type"]!);
        Assert.Equal("toolu_1", (string)results[0]!["tool_use_id"]!);
        Assert.Null(results[0]!["is_error"]);
        Assert.Equal("toolu_2", (string)results[1]!["tool_use_id"]!);
        Assert.True((bool)results[1]!["is_error"]!);
        Assert.Equal("(try again)", (string)results[2]!["text"]!);
        Assert.Equal("(system note) late note", (string)results[3]!["text"]!);
        Assert.Equal("claude-test", (string)llm.LastStats!["model"]!);
        Assert.Equal(7, (long)llm.LastStats["tokens"]!);
        Assert.Equal(20, (long)llm.LastStats["prompt_tokens"]!);
    }

    [Fact]
    public void Anthropic_tool_use_round_trip()
    {
        var wire = new Wire()
            .Answer(200, AnthropicReply(new JsonArray(
                new JsonObject { ["type"] = "thinking", ["thinking"] = "secret plan" },
                new JsonObject { ["type"] = "text", ["text"] = "one sec" },
                new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_9", ["name"] = "recall", ["input"] = new JsonObject { ["about"] = "mia" } }), "tool_use"))
            .Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_10", ["name"] = "reply_to", ["input"] = new JsonObject { ["message_id"] = 4, ["text"] = "pizza" } }), "tool_use"))
            .Answer(200, AnthropicReply(new JsonArray()));
        var llm = new AnthropicClient("https://claude.example.com/v1", AnthropicKey, "claude-test", wire.Client(), new Clock());
        var messages = new List<JsonObject> { Msg("system", "persona"), Msg("user", "[4] mia: what do i like") };
        var first = Run(llm.Chat(messages, ToolList()));
        Assert.Equal("one sec", (string)first["content"]!);
        Assert.Equal("toolu_9", (string)first["tool_calls"]![0]!["id"]!);
        Assert.Equal("mia", (string)first["tool_calls"]![0]!["function"]!["arguments"]!["about"]!);
        var second = Run(llm.Chat(AddResults(messages, first, "mia likes pizza"), ToolList()));
        Assert.Equal(4, (long)second["tool_calls"]![0]!["function"]!["arguments"]!["message_id"]!);
        var third = Run(llm.Chat(AddResults(messages, second, "sent"), ToolList()));
        Assert.Equal("", (string)third["content"]!);
        Assert.Equal("https://claude.example.com/v1/messages", wire.Hits[0].Url);
        var sent = (JsonArray)wire.Sent(2)["messages"]!;
        Assert.Equal(["user", "assistant", "user", "assistant", "user"], sent.Select(m => (string)m!["role"]!).ToArray());
        Assert.Equal("toolu_9", (string)sent[2]!["content"]![0]!["tool_use_id"]!);
        Assert.Equal("mia likes pizza", (string)sent[2]!["content"]![0]!["content"]!);
        Assert.Equal("toolu_10", (string)sent[4]!["content"]![0]!["tool_use_id"]!);
        Assert.DoesNotContain("secret plan", wire.Hits[2].Body);
    }

    [Fact]
    public void Anthropic_edge_shapes()
    {
        var (system, wire) = AnthropicClient.Wire(
        [
            new() { ["role"] = "assistant", ["content"] = "hi there" },
            new() { ["role"] = "assistant", ["content"] = "" },
            Msg("user", ""),
            new() { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "t1", ["function"] = new JsonObject { ["name"] = "recall", ["arguments"] = new JsonObject() } }) },
            Msg("user", "next"),
        ]);
        Assert.Equal("", system);
        Assert.Equal(["user", "assistant", "user"], wire.Select(m => (string)m!["role"]!).ToArray());
        Assert.Equal("(start)", (string)wire[0]!["content"]![0]!["text"]!);
        Assert.Equal("hi there", (string)wire[1]!["content"]![0]!["text"]!);
        Assert.Equal("tool_use", (string)wire[1]!["content"]![1]!["type"]!);
        Assert.Equal("(no result)", (string)wire[2]!["content"]![0]!["content"]!);
        Assert.Equal("next", (string)wire[2]!["content"]![1]!["text"]!);
    }

    [Fact]
    public void Anthropic_retries_overload_and_needs_a_key()
    {
        var clock = new Clock();
        var wire = new Wire()
            .Answer(529, "{\"type\": \"error\", \"error\": {\"type\": \"overloaded_error\", \"message\": \"Overloaded\"}}")
            .Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "back" })));
        Assert.Equal("back", (string)Run(new AnthropicClient("https://claude.example.com", AnthropicKey, "m", wire.Client(), clock).Chat([Msg("user", "q")]))["content"]!);
        Assert.Equal([1.0], clock.Slept);

        var bad = new Wire().Answer(400, "{\"type\": \"error\", \"error\": {\"type\": \"invalid_request_error\", \"message\": \"messages: roles must alternate\"}}");
        Assert.Equal("anthropic 400: messages: roles must alternate", Assert.Throws<LlmError>(() => Run(new AnthropicClient("https://claude.example.com", AnthropicKey, "m", bad.Client(), new Clock()).Chat([Msg("user", "q")]))).PyStr);

        var none = new Wire();
        Assert.Equal("no anthropic key set", Assert.Throws<LlmError>(() => Run(new AnthropicClient("https://claude.example.com", "", "m", none.Client(), new Clock()).Chat([Msg("user", "q")]))).PyStr);
        Assert.Empty(none.Hits);
    }

    [Fact]
    public void Remote_timeout_and_held()
    {
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "m", new Hang().Client()) { Limit = 0.05 };
        Assert.Equal("openai took longer than 0s", Assert.Throws<LlmError>(() => Run(llm.Chat([Msg("user", "q")]))).PyStr);
        llm.Held = "training";
        Assert.Throws<RuntimeError>(() => Run(llm.Chat([Msg("user", "q")])));
    }

    sealed class Hang : HttpMessageHandler
    {
        public HttpClient Client() => new(this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await new TaskCompletionSource().Task.WaitAsync(ct);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public void Remote_models_never_touch_the_gpu()
    {
        var llm = new OpenAiClient("https://llm.example.com/v1", Key, "m", new Wire().Client(), new Clock());
        Assert.IsNotAssignableFrom<IOllama>(llm);
        var gpu = new GpuManager(new Dictionary<string, IModelService> { ["llm"] = llm }, sizes: new Dictionary<string, int>(GpuManager.SizesMb) { ["llm"] = 0 });
        Assert.Empty(Run(gpu.Ensure("llm")));
        Assert.Equal(0, gpu.UsedMb());
        Run(gpu.Release("llm"));
        Assert.True(Run(llm.Health()));
    }

    [Fact]
    public void Real_socket_round_trip()
    {
        using var listener = new HttpListener();
        var port = 0;
        for (var tries = 0; tries < 20 && !listener.IsListening; tries++)
        {
            port = Random.Shared.Next(40000, 60000);
            listener.Prefixes.Clear();
            listener.Prefixes.Add(Py.F("http://127.0.0.1:%d/", port));
            try { listener.Start(); } catch (HttpListenerException) { }
        }
        Assert.True(listener.IsListening);
        string? body = null;
        string? auth = null;
        var server = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            using (var reader = new StreamReader(ctx.Request.InputStream)) body = await reader.ReadToEndAsync();
            auth = ctx.Request.Headers["Authorization"];
            var data = Encoding.UTF8.GetBytes(OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "from a socket" }).ToJsonString());
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(data);
            ctx.Response.Close();
        });
        var llm = new OpenAiClient(Py.F("http://127.0.0.1:%d/v1", port), "", "local-model");
        Assert.Equal("from a socket", (string)Run(llm.Chat([Msg("user", "q")]))["content"]!);
        server.GetAwaiter().GetResult();
        Assert.Null(auth);
        Assert.Contains("\"local-model\"", body);
        Run(llm.Close());
    }

    [Fact]
    public void Real_tool_schemas_translate_without_changes()
    {
        var schemas = Tools.Schemas();
        var before = schemas.ToJsonString();
        var anthropic = AnthropicClient.Tools(schemas);
        Assert.Equal(before, schemas.ToJsonString());
        Assert.Equal(schemas.Count, anthropic.Count);
        for (var i = 0; i < schemas.Count; i++)
        {
            Assert.Equal(schemas[i]!["function"]!["name"]!.ToJsonString(), anthropic[i]!["name"]!.ToJsonString());
            Assert.Equal(schemas[i]!["function"]!["parameters"]!.ToJsonString(), anthropic[i]!["input_schema"]!.ToJsonString());
        }
    }

    [Fact]
    public void Helper_and_filter_use_providers()
    {
        var wire = new Wire().Answer(200, AnthropicReply(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "  forty two\n" })));
        var helper = new LlmHelper(new AnthropicClient("https://claude.example.com", AnthropicKey, "claude-test", wire.Client(), new Clock(), "helper"));
        Assert.Equal("forty two", Run(helper.Ask("6*7?")));
        Assert.Equal("Answer briefly. Plain text, no markdown headers.", (string)wire.Sent(0)["system"]!);

        var filterWire = new Wire().Answer(200, OpenAiReply(new JsonObject { ["role"] = "assistant", ["content"] = "{\"ok\": false, \"category\": \"threat\"}" }));
        var models = new List<string>();
        var filter = new LlmFilterModel(model =>
        {
            models.Add(model);
            return new OpenAiClient("https://llm.example.com/v1", Key, model, filterWire.Client(), new Clock(), "filter");
        });
        Assert.Equal(new FilterAi(false, "threat"), Run(filter.Classify("guard-model", "some line", CancellationToken.None)));
        Assert.Equal(["guard-model"], models);
        var sent = filterWire.Sent(0);
        Assert.Equal("guard-model", (string)sent["model"]!);
        Assert.Equal(0, (double)sent["temperature"]!);
        Assert.Equal(OllamaFilterModel.Rules, (string)sent["messages"]![0]!["content"]!);
    }

    static Config Load(Dictionary<string, string> env) => Config.Load("/nonexistent/cinder.env", env);

    [Fact]
    public void Config_defaults_stay_ollama()
    {
        var cfg = Load(new() { ["OLLAMA_URL"] = "http://gpu.example.com:11434/", ["LOCAL_MODEL"] = "qwen3:14b", ["DEEPSEEK_API_KEY"] = "dk-fake" });
        Assert.False(cfg.Llm.Remote);
        Assert.Equal("http://gpu.example.com:11434", cfg.Llm.BaseUrl);
        Assert.Equal("qwen3:14b", cfg.Llm.Model);
        Assert.Equal("qwen3:14b", cfg.LocalModel);
        Assert.Equal("qwen3:14b", cfg.ChatModel);
        Assert.False(cfg.VisionLlm.Remote);
        Assert.Equal("qwen2.5vl:3b", cfg.VisionModel);
        Assert.Equal("http://gpu.example.com:11434", cfg.VisionLlm.BaseUrl);
        Assert.False(cfg.HelperSet);
        Assert.Equal("https://api.deepseek.com", cfg.Helper.BaseUrl);
        Assert.Equal("deepseek-chat", cfg.Helper.Model);
        Assert.Null(cfg.Problem());
        Assert.IsType<DeepSeekClient>(Providers.Helper(cfg));
        Assert.IsType<OllamaFilterModel>(Providers.Filter(cfg));
        var empty = Load(new());
        Assert.Equal("qwen3:8b", empty.LocalModel);
        Assert.Null(empty.Problem());
    }

    [Fact]
    public void Config_reads_hosted_providers()
    {
        var cfg = Load(new()
        {
            ["LLM_PROVIDER"] = "openrouter",
            ["LLM_API_KEY"] = Key,
            ["LLM_MODEL"] = "some/model",
            ["VISION_PROVIDER"] = "openrouter",
            ["FILTER_PROVIDER"] = "anthropic",
            ["FILTER_API_KEY"] = AnthropicKey,
            ["FILTER_MODEL"] = "claude-small",
            ["DEEPSEEK_API_KEY"] = "dk-fake",
            ["DEEPSEEK_MODEL"] = "deepseek-reasoner",
        });
        Assert.True(cfg.Llm.Remote);
        Assert.Equal("openai", cfg.Llm.Kind);
        Assert.Equal("https://openrouter.ai/api/v1", cfg.Llm.BaseUrl);
        Assert.Equal("some/model (openrouter)", cfg.ChatModel);
        Assert.Equal("qwen3:8b", cfg.LocalModel);
        Assert.Equal("some/model", cfg.VisionModel);
        Assert.Equal(Key, cfg.VisionLlm.ApiKey.Value);
        Assert.Equal("anthropic", cfg.FilterLlm.Kind);
        Assert.Equal("https://api.anthropic.com", cfg.FilterLlm.BaseUrl);
        Assert.Equal("deepseek-reasoner", cfg.Helper.Model);
        Assert.Null(cfg.Problem());
        Assert.IsType<OpenAiClient>(Providers.Remote(cfg.Llm));
        Assert.IsType<LlmFilterModel>(Providers.Filter(cfg));
        Assert.Equal("openrouter", Providers.Remote(cfg.Llm).Label);

        var claude = Load(new() { ["LLM_PROVIDER"] = "anthropic", ["LLM_API_KEY"] = AnthropicKey, ["LLM_MODEL"] = "claude-test", ["VISION_PROVIDER"] = "anthropic", ["VISION_MODEL"] = "claude-eyes" });
        Assert.IsType<AnthropicClient>(Providers.Remote(claude.Llm));
        Assert.Equal("claude-eyes", claude.VisionModel);
        Assert.Equal(AnthropicKey, claude.VisionLlm.ApiKey.Value);
        Assert.False(claude.FilterLlm.Remote);

        var custom = Load(new() { ["LLM_PROVIDER"] = "openai", ["LLM_BASE_URL"] = "http://lan-box.example.com:8000/v1/", ["LLM_MODEL"] = "local" });
        Assert.Equal("http://lan-box.example.com:8000/v1", custom.Llm.BaseUrl);
        Assert.Equal("set LLM_API_KEY, LLM_PROVIDER is openai", custom.Problem());
        var keyless = Load(new() { ["LLM_PROVIDER"] = "custom", ["LLM_BASE_URL"] = "http://lan-box.example.com:8000/v1", ["LLM_MODEL"] = "local" });
        Assert.Null(keyless.Problem());
    }

    [Fact]
    public void Config_helper_and_problems()
    {
        var helper = Load(new() { ["HELPER_PROVIDER"] = "groq", ["HELPER_API_KEY"] = Key, ["HELPER_MODEL"] = "big-model" });
        Assert.True(helper.HelperSet);
        Assert.Equal("https://api.groq.com/openai/v1", helper.Helper.BaseUrl);
        var made = Assert.IsType<LlmHelper>(Providers.Helper(helper));
        Assert.Equal("groq", ((RemoteLlm)made.Llm).Label);
        var deepseek = Load(new() { ["HELPER_MODEL"] = "deepseek-reasoner", ["DEEPSEEK_API_KEY"] = "dk-fake" });
        Assert.Equal("dk-fake", deepseek.Helper.ApiKey.Value);
        Assert.Equal("https://api.deepseek.com", deepseek.Helper.BaseUrl);
        var legacy = Load(new() { ["DEEPSEEK_API_KEY"] = "dk-fake", ["DEEPSEEK_BASE_URL"] = "https://proxy.example.com/" });
        var client = Assert.IsType<DeepSeekClient>(Providers.Helper(legacy));
        Assert.Equal("https://proxy.example.com", client.BaseUrl);

        Assert.Equal("set LLM_MODEL, LLM_PROVIDER is openai", Load(new() { ["LLM_PROVIDER"] = "openai", ["LLM_API_KEY"] = Key }).Problem());
        Assert.StartsWith("LLM_PROVIDER watsonx isn't known", Load(new() { ["LLM_PROVIDER"] = "watsonx" }).Problem());
        Assert.Equal("set VISION_MODEL, VISION_PROVIDER is anthropic", Load(new() { ["VISION_PROVIDER"] = "anthropic", ["VISION_API_KEY"] = AnthropicKey }).Problem());
        Assert.Null(Load(new() { ["VISION_PROVIDER"] = "anthropic", ["VISION_MODEL"] = "" }).Problem());
        Assert.Equal("set HELPER_API_KEY, HELPER_PROVIDER is openai", Load(new() { ["HELPER_PROVIDER"] = "openai", ["HELPER_MODEL"] = "m" }).Problem());
        Assert.Equal("LLM_BASE_URL has to start with http:// or https://", Load(new() { ["LLM_PROVIDER"] = "custom", ["LLM_BASE_URL"] = "lan-box:8000", ["LLM_MODEL"] = "m" }).Problem());
    }
}
