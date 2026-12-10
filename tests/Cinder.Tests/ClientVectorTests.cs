using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class ClientVectorTests
{
    static readonly Lazy<JsonObject> data = new(() => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "p3.json")))!);

    static JsonObject V => data.Value;

    static string J(object? x) => Py.JsonDumps(x);

    static int I(JsonNode? n) => (int)Py.Int(PyJson.ToPlain(n));

    static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    static void Run(Task task) => task.GetAwaiter().GetResult();

    static readonly string OllamaReply = """{"message": {"role": "assistant", "content": "hi"}, "eval_count": 30, "eval_duration": 1500000000, "prompt_eval_count": 7, "total_duration": 2345678901, "model": "m"}""";

    [Fact]
    public void Ollama_chat_payloads_match_python()
    {
        foreach (var node in (JsonArray)V["ollama"]!)
        {
            var c = (JsonObject)node!;
            var sent = (JsonArray)c["sent"]!;
            var http = new FakeHttp();
            if (c["kw"] is JsonValue)
            {
                var client = new OllamaClient("http://x:11434", "m", http.Client(), keepAlive: "5m", numCtx: 4096);
                Run(client.Load());
                Run(client.Unload());
            }
            else
            {
                var kw = (JsonObject)c["kw"]!;
                http.Answer(200, OllamaReply);
                var client = new OllamaClient("http://x:11434/", "qwen3:8b", http.Client());
                var body = (JsonObject)PyJson.Loads((string)sent[0]!["body"]!)!;
                var messages = ((JsonArray)body["messages"]!).Select(m => (JsonObject)m!.DeepClone()).ToList();
                var reply = Run(client.Chat(messages, kw["tools"]?.DeepClone() as JsonArray, think: kw.ContainsKey("think") ? (bool)kw["think"]! : null,
                    maxTokens: kw.ContainsKey("max_tokens") ? (int)(long)PyJson.ToPlain(kw["max_tokens"])! : null,
                    temperature: kw.ContainsKey("temperature") ? (double)PyJson.ToPlain(kw["temperature"])! : null));
                Assert.Equal(J(c["reply"]), J(reply));
                Assert.Equal(J(c["stats"]), J(client.LastStats));
            }
            Assert.Equal(sent.Count, http.Requests.Count);
            for (var i = 0; i < sent.Count; i++)
            {
                Assert.Equal((string)sent[i]!["url"]!, http.Requests[i].Url);
                Assert.Equal((string)sent[i]!["body"]!, http.Requests[i].Body);
            }
        }
    }

    [Fact]
    public void Ollama_errors_match_python()
    {
        foreach (var node in (JsonArray)V["ollama_errors"]!)
        {
            var http = new FakeHttp().Answer(I(node!["status"]), (string)node["body"]!);
            var client = new OllamaClient("http://x", "m", http.Client());
            var err = Assert.Throws<LlmError>(() => Run(client.Chat([])));
            Assert.Equal((string)node["error"]!, err.PyStr);
        }
    }

    [Fact]
    public void Ollama_unreachable_and_timeout()
    {
        var http = new FakeHttp { Fail = new HttpRequestException("boom", new System.Net.Sockets.SocketException(111)) };
        var err = Assert.Throws<LlmError>(() => Run(new OllamaClient("http://127.0.0.1:11434", "m", http.Client()).Chat([])));
        Assert.StartsWith("ollama unreachable: Cannot connect to host 127.0.0.1:11434 ssl:default [", err.PyStr);
        var was = OllamaClient.Timeout;
        OllamaClient.Timeout = 0.05;
        try
        {
            var slow = Assert.Throws<LlmError>(() => Run(new OllamaClient("http://x", "m", new SlowHttp().Client()).Chat([])));
            Assert.Equal("ollama took longer than 0s", slow.PyStr);
        }
        finally
        {
            OllamaClient.Timeout = was;
        }
    }

    sealed class SlowHttp : HttpMessageHandler
    {
        public HttpClient Client() => new(this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await new TaskCompletionSource().Task.WaitAsync(ct);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public void Ollama_note_matches_python()
    {
        foreach (var node in (JsonArray)V["stats"]!)
        {
            var client = new OllamaClient("http://x", "m");
            client.Note(node!["body"]!.DeepClone());
            Assert.Equal(J(node["stats"]), J(client.LastStats));
        }
    }

    [Fact]
    public void Deepseek_matches_python()
    {
        var d = (JsonObject)V["deepseek"]!;
        var http = new FakeHttp().Answer(200, """{"choices": [{"message": {"role": "assistant", "content": "  forty two\n"}}]}""");
        var answer = Run(new DeepSeekClient("sk-1", "https://api.deepseek.com/", http: http.Client()).Ask("what is 6*7 é?"));
        Assert.Equal((string)d["answer"]!, answer);
        var sent = (JsonObject)((JsonArray)d["sent"]!)[0]!;
        Assert.Equal((string)sent["url"]!, http.Requests[0].Url);
        Assert.Equal((string)sent["body"]!, http.Requests[0].Body);
        Assert.Equal("Bearer sk-1", http.Requests[0].Headers["Authorization"]);
        var errs = (JsonArray)d["errors"]!;
        var cases = new (int, string)[] { (401, """{"error": {"message": "bad key"}}"""), (200, """{"choices": []}""") };
        for (var i = 0; i < cases.Length; i++)
        {
            var h = new FakeHttp().Answer(cases[i].Item1, cases[i].Item2);
            Assert.Equal((string)errs[i]!, Assert.Throws<LlmError>(() => Run(new DeepSeekClient("k", http: h.Client()).Ask("q"))).PyStr);
        }
        Assert.Equal((string)errs[2]!, Assert.Throws<LlmError>(() => Run(new DeepSeekClient("").Ask("q"))).PyStr);
    }

    [Fact]
    public void Service_bodies_match_python()
    {
        var all = (JsonArray)V["services"]!;
        var sent = (JsonArray)all[0]!["sent"]!;
        var http = new FakeHttp { Fallback = (200, "png"u8.ToArray(), "application/json") };
        var img = new ImageClient("http://img/", http.Client());
        Run(img.Generate("a cat \U0001f431", selfPortrait: true, refs: ["a", "b", "c", "d", "e"], refScale: 1));
        Run(img.Generate("y", width: 1024, height: 768, refs: [], refScale: 0.3));
        Run(img.Load());
        Run(img.Unload());
        var tts = new TtsClient("http://tts", http.Client());
        Run(tts.Speak("hi"));
        Run(tts.Speak("hi", new JsonObject { ["pitch"] = 1, ["tempo"] = null, ["length"] = "0.9" }));
        tts.Tuning = () => new JsonObject { ["tempo"] = 1.25 };
        Run(tts.Speak("yo"));
        Assert.Equal(sent.Count, http.Requests.Count);
        for (var i = 0; i < sent.Count; i++)
        {
            Assert.Equal((string)sent[i]!["method"]!, http.Requests[i].Method);
            Assert.Equal((string)sent[i]!["url"]!, http.Requests[i].Url);
            Assert.Equal((string?)sent[i]!["body"], http.Requests[i].Body);
        }
        var errs = (JsonArray)all[1]!["errors"]!;
        var bodies = new[] { [.. "CUDA out of memory "u8.ToArray(), 0xff, 0x00, (byte)' ', .. Enumerable.Repeat((byte)'x', 300)], "nope"u8.ToArray(), "it's \"bad\""u8.ToArray() };
        int[] codes = [500, 404, 422];
        for (var i = 0; i < 3; i++)
        {
            var h = new FakeHttp().Answer(codes[i], bodies[i], "text/plain");
            var err = Assert.Throws<ServiceError>(() => Run(new ImageClient("http://img", h.Client()).Generate("p")));
            Assert.Equal((string)errs[i]!["text"]!, err.PyStr);
            Assert.Equal(I(errs[i]!["status"]), err.Status);
        }
    }

    [Fact]
    public void Text_calls_match_python()
    {
        var names = new HashSet<string> { "reply_to", "send_message", "react" };
        foreach (var node in (JsonArray)V["text_calls"]!)
        {
            var text = (string?)node!["text"];
            Assert.Equal(J(node["one"]), J(Agent.TextCall(text, names)));
            Assert.Equal(J(node["many"]), J(Agent.TextCalls(text, names)));
        }
    }

    static Platform Quiet() => new()
    {
        Clock = new VirtualClock(),
        Random = new PyRandom(),
        Secrets = SystemSecrets.Instance,
        Files = RealFileSystem.Instance,
        Processes = ProcessRunner.Instance,
        Out = new CaptureOutput(),
        Env = new Env(new Dictionary<string, string>()),
    };

    [Fact]
    public void Decider_messages_match_python()
    {
        var d = new Decider(null, Quiet());
        foreach (var node in (JsonArray)V["decide"]!)
            Assert.Equal(J(node!["messages"]), J(d.Messages((string)node["transcript"]!, (string)node["hint"]!)));
    }

    [Fact]
    public void Progress_lines_match_python()
    {
        foreach (var node in (JsonArray)V["lines"]!)
            Assert.Equal((string?)node!["line"], Progress.Line(node["snap"]?.DeepClone(), "sfw"));
    }

    [Fact]
    public void Url_split_matches_python()
    {
        foreach (var node in (JsonArray)V["urls"]!)
        {
            var url = (string)node!["url"]!;
            if (node["error"] != null)
            {
                Assert.Equal((string)node["error"]!, Assert.Throws<ValueError>(() => UrlParts.Split(Py.Strip(url))).PyStr);
                continue;
            }
            var p = UrlParts.Split(Py.Strip(url));
            Assert.Equal((string)node["scheme"]!, p.Scheme);
            Assert.Equal((string)node["netloc"]!, p.Netloc);
            Assert.Equal((string?)node["hostname"], p.Hostname);
            Assert.Equal((string?)node["username"], p.Username);
            Assert.Equal((string?)node["password"], p.Password);
            if (node["port_error"] != null) Assert.Equal((string)node["port_error"]!, Assert.Throws<ValueError>(() => p.Port).PyStr);
            else Assert.Equal(node["port"] == null ? null : (int?)I(node["port"]), p.Port);
        }
    }

    [Fact]
    public void Url_join_matches_python()
    {
        foreach (var node in (JsonArray)V["joins"]!)
            Assert.Equal((string)node!["joined"]!, UrlParts.Join((string)node["base"]!, (string)node["url"]!));
    }

    [Fact]
    public void Public_ips_match_python()
    {
        foreach (var node in (JsonArray)V["ips"]!)
        {
            var ip = (string)node!["ip"]!;
            Assert.True((bool)node["public"]! == WebTools.Public(ip), ip);
            Assert.True((bool)node["literal"]! == (IpAddr.Parse(ip) != null), ip);
        }
    }

    [Fact]
    public void Constants_match_python()
    {
        var m = (JsonObject)V["misc"]!;
        Assert.Equal((string)m["rules"]!, Agent.Rules);
        Assert.Equal((string)m["decide_prompt"]!, Decider.Prompt);
        Assert.Equal(J(m["shots"]), J(Decider.Shots.Select(s => new object[] { s.Chat, s.Answer })));
        Assert.Equal((string)m["untrusted"]!, WebTools.Untrusted);
        Assert.Equal((string)m["nsfw"]!, WebTools.nsfw.Pattern);
        Assert.Equal((string)m["agent_ua"]!, WebTools.Agent);
        Assert.Equal((string)m["scale"]!, Screen.Scale);
        object?[] clamp = [0L, 1L, 3L, 8L, 15L, 99L, "7", "7.9", " 4 ", "junk", null, 2.5, true, "1e1", "-5"];
        var want = (JsonArray)m["clamp"]!;
        for (var i = 0; i < clamp.Length; i++) Assert.Equal(I(want[i]![1]), Screen.ClampSeconds(clamp[i]));
        foreach (var row in (JsonArray)m["norm"]!)
        {
            var name = (string?)row![0];
            Assert.Equal((string)row[1]!, Sharing.Norm(name));
        }
        var lines = (JsonArray)m["wake_lines"]!;
        Assert.Equal((string)lines[0]!, Py.F("Waking up my brain... %ds", 3.7));
        Assert.Equal((string)lines[1]!, Py.F("Brain's awake (%ds)", 12L));
    }
}
