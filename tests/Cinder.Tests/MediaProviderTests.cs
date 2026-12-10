using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class MediaProviderTests
{
    public sealed class Wire : HttpMessageHandler
    {
        public sealed record Hit(string Method, string Url, Dictionary<string, string> Headers, string Kind, byte[] Body)
        {
            public string Text => Encoding.UTF8.GetString(Body);
            public JsonObject Json => (JsonObject)JsonNode.Parse(Body)!;
        }

        public readonly List<Hit> Hits = [];
        public readonly Queue<Func<HttpResponseMessage>> Replies = new();
        public Exception? Fail;

        public Wire Reply(int status, string body, string kind = "application/json", string? retryAfter = null) => Reply(status, Encoding.UTF8.GetBytes(body), kind, retryAfter);

        public Wire Reply(int status, byte[] body, string kind, string? retryAfter = null)
        {
            Replies.Enqueue(() =>
            {
                var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(body) };
                res.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(kind);
                if (retryAfter != null) res.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
                return res;
            });
            return this;
        }

        public HttpClient Client() => new(this) { Timeout = Timeout.InfiniteTimeSpan };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(", ", h.Value);
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            Hits.Add(new Hit(request.Method.Method, request.RequestUri!.ToString(), headers, request.Content?.Headers.ContentType?.ToString() ?? "", body));
            if (Fail != null) throw Fail;
            return Replies.Count > 0 ? Replies.Dequeue()() : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        }
    }

    public sealed class SleepClock : IClock
    {
        public double Mono = 1000;
        public readonly List<double> Slept = [];

        public double Time() => 1767225600.0 + Mono;

        public double Monotonic() => Mono;

        public Task Sleep(double seconds, CancellationToken ct = default)
        {
            Slept.Add(seconds);
            Mono += seconds;
            return Task.CompletedTask;
        }

        public Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default) => work(ct);

        public Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) => work(ct);

        public Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default) => Task.FromResult(task.IsCompleted);
    }

    public sealed class Ffmpeg : IProcessRunner
    {
        public readonly List<(List<string> Argv, byte[] Stdin)> Runs = [];
        public readonly Queue<ProcessResult> Results = new();

        public Task<ProcessResult> Run(IReadOnlyList<string> argv, double timeout, byte[]? stdin = null, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, CancellationToken ct = default)
        {
            var at = argv.ToList().IndexOf("-i");
            Runs.Add((argv.ToList(), at >= 0 && File.Exists(argv[at + 1]) ? File.ReadAllBytes(argv[at + 1]) : stdin ?? []));
            return Task.FromResult(Results.Count > 0 ? Results.Dequeue() : new ProcessResult(0, new byte[960], []));
        }

        public IProcessHandle Spawn(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? env = null, string? cwd = null, bool newSession = false, bool mergeStderr = true) => throw new NotSupportedException();
    }

    public sealed class Steady : IRandom
    {
        public double Random() => 0.5;
        public long RandBelow(long n) => 0;
        public long RandRange(long start, long stop) => start;
        public long RandInt(long a, long b) => a;
        public double Uniform(double a, double b) => (a + b) / 2;
        public T Choice<T>(IReadOnlyList<T> seq) => seq[0];
        public void Shuffle<T>(IList<T> x) { }
        public List<T> Sample<T>(IReadOnlyList<T> population, int k) => population.Take(k).ToList();
        public ulong GetRandBits(int k) => 0;
    }

    const string Key = "sk-test-0123456789abcdefSECRET";

    readonly SleepClock clock = new();
    readonly Ffmpeg ffmpeg = new();
    readonly CaptureOutput output = new();
    readonly Wire wire = new();
    readonly string look = Path.Join(Path.GetTempPath(), "cinder-look-" + Guid.NewGuid().ToString("N") + ".txt");

    Platform Platform() => new()
    {
        Clock = clock,
        Random = new Steady(),
        Secrets = SystemSecrets.Instance,
        Files = RealFileSystem.Instance,
        Processes = ffmpeg,
        Out = output,
        Env = new Env(new Dictionary<string, string>()),
    };

    static Dictionary<string, string> Env(params string[] pairs)
    {
        var env = new Dictionary<string, string>();
        for (var i = 0; i + 1 < pairs.Length; i += 2) env[pairs[i]] = pairs[i + 1];
        return env;
    }

    static string Field(Wire.Hit hit, string name)
    {
        var text = Encoding.UTF8.GetString(hit.Body);
        var at = text.IndexOf("name=" + name + "\r\n", StringComparison.Ordinal);
        if (at < 0) at = text.IndexOf("name=\"" + name + "\"", StringComparison.Ordinal);
        if (at < 0) return "<missing>";
        var start = text.IndexOf("\r\n\r\n", at, StringComparison.Ordinal) + 4;
        var end = text.IndexOf("\r\n--", start, StringComparison.Ordinal);
        return text[start..end];
    }

    static byte[] Wav(int ms = 500, int rate = 16000) => Audio.Wav(new byte[rate * 2 * ms / 1000], 1, 2, rate);

    ApiWhisperClient Whisper(params string[] extra) =>
        (ApiWhisperClient)MediaProviders.Whisper(Env(["WHISPER_PROVIDER", "openai", "WHISPER_API_KEY", Key, .. extra]), "http://127.0.0.1:7871", Platform(), wire.Client());

    ApiTtsClient Tts(params string[] extra) =>
        (ApiTtsClient)MediaProviders.Tts(Env(["TTS_PROVIDER", "openai", "TTS_API_KEY", Key, .. extra]), "http://127.0.0.1:7872", Platform(), wire.Client());

    ApiImageClient Image(params string[] extra) =>
        (ApiImageClient)MediaProviders.Image(Env(["IMAGE_PROVIDER", "openai", "IMAGE_API_KEY", Key, "LOOK_FILE", look, .. extra]), "http://127.0.0.1:7870", Platform(), wire.Client());

    static string Png64 => Convert.ToBase64String([0x89, 0x50, 0x4e, 0x47, 1, 2, 3]);

    [Fact]
    public void Empty_or_local_keeps_the_local_services()
    {
        foreach (var env in new[] { Env(), Env("WHISPER_PROVIDER", "local", "TTS_PROVIDER", "", "IMAGE_PROVIDER", "LOCAL") })
        {
            var p = Platform();
            Assert.IsType<WhisperClient>(MediaProviders.Whisper(env, "http://h:7871", p));
            Assert.IsType<TtsClient>(MediaProviders.Tts(env, "http://h:7872", p));
            var image = MediaProviders.Image(env, "http://h:7870", p);
            Assert.IsType<ImageClient>(image);
            Assert.Equal("http://h:7870", ((ImageClient)image).Url);
            Assert.False(image.Remote);
            Assert.True(image.Polls);
        }
    }

    [Fact]
    public void Provider_defaults_and_bad_settings()
    {
        var s = MediaProviders.Read("WHISPER", Env("WHISPER_PROVIDER", "Groq"));
        Assert.Equal(("groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo"), (s.Provider, s.BaseUrl, s.Model));
        s = MediaProviders.Read("TTS", Env("TTS_PROVIDER", "openai", "TTS_BASE_URL", "https://proxy.example/v1/", "TTS_MODEL", "tts-1"));
        Assert.Equal(("https://proxy.example/v1", "tts-1"), (s.BaseUrl, s.Model));
        Assert.Equal("eleven_flash_v2_5", MediaProviders.Read("TTS", Env("TTS_PROVIDER", "elevenlabs")).Model);
        Assert.Equal("black-forest-labs/FLUX.1-schnell", MediaProviders.Read("IMAGE", Env("IMAGE_PROVIDER", "together")).Model);
        Assert.Throws<ValueError>(() => MediaProviders.Read("WHISPER", Env("WHISPER_PROVIDER", "custom", "WHISPER_MODEL", "x")));
        Assert.Throws<ValueError>(() => MediaProviders.Read("WHISPER", Env("WHISPER_PROVIDER", "custom", "WHISPER_BASE_URL", "http://x/v1")));
        Assert.Throws<ValueError>(() => MediaProviders.Read("IMAGE", Env("IMAGE_PROVIDER", "groq")));
        Assert.Throws<ValueError>(() => MediaProviders.Read("TTS", Env("TTS_PROVIDER", "anthropic")));
        Assert.Throws<ValueError>(() => MediaProviders.Read("TTS", Env("TTS_PROVIDER", "groq")));
        Assert.DoesNotContain(Key, MediaProviders.Read("TTS", Env("TTS_PROVIDER", "openai", "TTS_API_KEY", Key)).ToString());
    }

    [Fact]
    public void Piper_voice_names_fall_back_to_an_api_voice()
    {
        Assert.Equal("nova", MediaProviders.Voice(MediaProviders.Read("TTS", Env("TTS_PROVIDER", "openai", "TTS_VOICE", "en_GB-jenny_dioco-medium"))));
        Assert.Equal("shimmer", MediaProviders.Voice(MediaProviders.Read("TTS", Env("TTS_PROVIDER", "openai", "TTS_VOICE", "shimmer"))));
        Assert.Equal("", MediaProviders.Voice(MediaProviders.Read("TTS", Env("TTS_PROVIDER", "elevenlabs"))));
    }

    [Fact]
    public void Keys_are_collected_for_redaction()
    {
        Assert.Equal(["a1", "c3"], MediaProviders.Keys(Env("WHISPER_API_KEY", "a1", "TTS_API_KEY", " ", "IMAGE_API_KEY", "c3", "OTHER", "x")));
    }

    [Fact]
    public async Task Whisper_posts_multipart_and_reads_text()
    {
        wire.Reply(200, """{"text":" hey cinder, what's up? "}""");
        var w = Whisper();
        Assert.True(w.Remote);
        Assert.Equal("hey cinder, what's up?", await w.Transcribe(Wav()));
        var hit = Assert.Single(wire.Hits);
        Assert.Equal(("POST", "https://api.openai.com/v1/audio/transcriptions"), (hit.Method, hit.Url));
        Assert.Equal("Bearer " + Key, hit.Headers["Authorization"]);
        Assert.StartsWith("multipart/form-data", hit.Kind);
        Assert.Equal("gpt-4o-mini-transcribe", Field(hit, "model"));
        Assert.Equal("en", Field(hit, "language"));
        Assert.Equal("Cinder", Field(hit, "prompt"));
        Assert.Equal("0", Field(hit, "temperature"));
        Assert.Equal("json", Field(hit, "response_format"));
        Assert.Contains("filename=audio.wav", hit.Text);
        Assert.Contains("RIFF", hit.Text);
    }

    [Fact]
    public async Task Whisper_models_use_segments_and_drop_unsure_ones()
    {
        wire.Reply(200, """{"text":"ignored","segments":[{"text":" hello there ","no_speech_prob":0.1,"avg_logprob":-0.2},{"text":" thanks for watching","no_speech_prob":0.9,"avg_logprob":-1.2},{"text":" are you awake?","no_speech_prob":0.7,"avg_logprob":-0.3}]}""");
        var w = Whisper("WHISPER_PROVIDER", "groq", "WHISPER_HOTWORDS", "Cinder, Ned", "WHISPER_LANGUAGE", "de");
        Assert.Equal("hello there are you awake?", await w.Transcribe(Wav()));
        var hit = wire.Hits[0];
        Assert.Equal("https://api.groq.com/openai/v1/audio/transcriptions", hit.Url);
        Assert.Equal(("verbose_json", "whisper-large-v3-turbo", "Cinder, Ned", "de"), (Field(hit, "response_format"), Field(hit, "model"), Field(hit, "prompt"), Field(hit, "language")));
    }

    [Theory]
    [InlineData("Cinder.", "")]
    [InlineData(" Thank you. ", "")]
    [InlineData("Hotwords: Cinder", "")]
    [InlineData("Subtitles by the Amara.org community", "")]
    [InlineData("okay!", "")]
    [InlineData("okay cinder", "okay cinder")]
    [InlineData("Cinder, sing", "Cinder, sing")]
    public async Task Whisper_drops_ghost_lines_like_the_local_server(string said, string want)
    {
        wire.Reply(200, new JsonObject { ["text"] = said }.ToJsonString());
        Assert.Equal(want, await Whisper().Transcribe(Wav()));
    }

    [Fact]
    public async Task Whisper_short_clips_never_reach_the_api()
    {
        var w = Whisper();
        var err = await Assert.ThrowsAsync<ServiceError>(() => w.Transcribe(new byte[10]));
        Assert.Equal(400, err.Status);
        Assert.Equal("", await w.Transcribe(Audio.Wav([], 1, 2, 16000)));
        Assert.Empty(wire.Hits);
    }

    [Fact]
    public async Task Retries_429_with_retry_after_then_gives_up()
    {
        wire.Reply(429, """{"error":"slow down"}""", retryAfter: "3").Reply(503, "busy").Reply(200, """{"text":"hello"}""");
        Assert.Equal("hello", await Whisper().Transcribe(Wav()));
        Assert.Equal(3, wire.Hits.Count);
        Assert.Equal([3.0, 2.0], clock.Slept);
        wire.Hits.Clear();
        clock.Slept.Clear();
        for (var i = 0; i < 3; i++) wire.Reply(429, "{}", retryAfter: "500");
        var err = await Assert.ThrowsAsync<ServiceError>(() => Whisper().Transcribe(Wav()));
        Assert.Equal(429, err.Status);
        Assert.Equal(3, wire.Hits.Count);
        Assert.Equal([20.0, 20.0], clock.Slept);
    }

    [Fact]
    public async Task Client_errors_are_not_retried_and_keys_are_redacted()
    {
        wire.Reply(401, """{"error":{"message":"Incorrect API key provided: sk-test-****************CRET. Header was Bearer sk-test-0123456789abcdefSECRET"}}""");
        var w = Whisper();
        Assert.True(await w.Health());
        var err = await Assert.ThrowsAsync<ServiceError>(() => w.Transcribe(Wav()));
        Assert.Single(wire.Hits);
        Assert.Equal(401, err.Status);
        Assert.DoesNotContain("SECRET", err.Message);
        Assert.DoesNotContain("CRET", err.Message);
        Assert.Contains("[key]", err.Message);
        Assert.False(await w.Health());
        Assert.DoesNotContain(output.Lines, l => l.Contains("CRET"));
    }

    [Fact]
    public async Task No_key_means_no_request()
    {
        var w = (ApiWhisperClient)MediaProviders.Whisper(Env("WHISPER_PROVIDER", "openai"), "", Platform(), wire.Client());
        Assert.False(await w.Health());
        var err = await Assert.ThrowsAsync<ServiceError>(() => w.Transcribe(Wav()));
        Assert.Contains("WHISPER_API_KEY", err.Message);
        Assert.Empty(wire.Hits);
        var custom = (ApiWhisperClient)MediaProviders.Whisper(Env("WHISPER_PROVIDER", "custom", "WHISPER_BASE_URL", "http://192.168.10.5:8000/v1", "WHISPER_MODEL", "small"), "", Platform(), wire.Client());
        wire.Reply(200, """{"text":"hi there"}""");
        Assert.Equal("hi there", await custom.Transcribe(Wav()));
        Assert.False(wire.Hits[0].Headers.ContainsKey("Authorization"));
        Assert.Equal("http://192.168.10.5:8000/v1/audio/transcriptions", wire.Hits[0].Url);
    }

    [Fact]
    public async Task Unreachable_servers_retry_then_fail_cleanly()
    {
        wire.Fail = new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused));
        var err = await Assert.ThrowsAsync<ServiceError>(() => Whisper().Transcribe(Wav()));
        Assert.Contains("whisper unreachable", err.Message);
        Assert.Equal(3, wire.Hits.Count);
        Assert.Equal([1.0, 2.0], clock.Slept);
    }

    [Fact]
    public async Task Timeouts_are_not_retried()
    {
        var timing = new TimeoutClock();
        var p = Platform();
        var w = (ApiWhisperClient)MediaProviders.Whisper(Env("WHISPER_PROVIDER", "openai", "WHISPER_API_KEY", Key), "", new Platform { Clock = timing, Random = p.Random, Secrets = p.Secrets, Files = p.Files, Processes = p.Processes, Out = p.Out, Env = p.Env }, wire.Client());
        var err = await Assert.ThrowsAsync<ServiceError>(() => w.Transcribe(Wav()));
        Assert.Contains("timed out after 30 s", err.Message);
        Assert.Equal(1, timing.Calls);
    }

    sealed class TimeoutClock : IClock
    {
        public int Calls;
        public double Time() => 0;
        public double Monotonic() => 0;
        public Task Sleep(double seconds, CancellationToken ct = default) => Task.CompletedTask;
        public Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default)
        {
            Calls++;
            throw new PyTimeoutError();
        }
        public Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) => throw new PyTimeoutError();
        public Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task Tts_openai_sends_clean_text_and_wraps_pcm()
    {
        wire.Reply(200, new byte[4800], "audio/pcm");
        var t = Tts("TTS_CHAIN", "0", "TTS_VOICE", "en_GB-jenny_dioco-medium");
        var wav = await t.Speak("[laugh] **look** at https://x.y/z 🐱 ok");
        var hit = Assert.Single(wire.Hits);
        Assert.Equal("https://api.openai.com/v1/audio/speech", hit.Url);
        var body = hit.Json;
        Assert.Equal("gpt-4o-mini-tts", (string)body["model"]!);
        Assert.Equal("nova", (string)body["voice"]!);
        Assert.Equal("pcm", (string)body["response_format"]!);
        Assert.Equal("hahaha look at a link ok", (string)body["input"]!);
        Assert.False(body.ContainsKey("speed"));
        Assert.Equal(44 + 4800, wav.Length);
        Assert.Equal(24000, ApiTtsClient.RateOf(wav));
        Assert.Empty(ffmpeg.Runs);
    }

    [Fact]
    public void Tts_text_matches_the_local_cleaner()
    {
        Assert.Equal("hi a link there", ApiTtsClient.Clean("hi\n\n https://a.b/c   there"));
        Assert.Equal("bold code quote", ApiTtsClient.Clean("**bold** `code` > quote"));
        Assert.Equal("sun", ApiTtsClient.Clean("☀ sun ✨"));
        Assert.Equal(600, ApiTtsClient.Clean(new string('a', 900)).Length);
        Assert.Equal("hehe ok haah", ApiTtsClient.Voiced("[Giggle] ok [sigh]", new Steady()));
    }

    [Fact]
    public async Task Tts_runs_her_voice_chain_through_ffmpeg()
    {
        wire.Reply(200, new byte[4800], "audio/pcm");
        ffmpeg.Results.Enqueue(new ProcessResult(0, new byte[9600], []));
        var t = Tts();
        var wav = await t.Speak("hello there");
        var (argv, stdin) = Assert.Single(ffmpeg.Runs);
        var chain = argv[argv.IndexOf("-af") + 1];
        Assert.Equal("highpass=f=90,rubberband=pitch=1.100:tempo=1.040,treble=g=3:f=3500," + ApiTtsClient.Finish, chain);
        Assert.Equal(["-ac", "1", "-ar", "48000", "-f", "s16le", "pipe:1"], argv[^7..]);
        Assert.Equal(24000, ApiTtsClient.RateOf(stdin));
        Assert.Equal(48000, ApiTtsClient.RateOf(wav));
        Assert.Equal(44 + 9600, wav.Length);
    }

    [Fact]
    public async Task Tts_falls_back_when_rubberband_is_missing()
    {
        wire.Reply(200, new byte[4800], "audio/pcm").Reply(200, new byte[4800], "audio/pcm");
        ffmpeg.Results.Enqueue(new ProcessResult(1, [], "No such filter: 'rubberband'"u8.ToArray()));
        ffmpeg.Results.Enqueue(new ProcessResult(0, new byte[100], []));
        var t = Tts();
        Assert.Equal(48000, ApiTtsClient.RateOf(await t.Speak("hello")));
        Assert.StartsWith("highpass=f=90,asetrate=26400,aresample=24000,atempo=0.945,", ffmpeg.Runs[1].Argv[ffmpeg.Runs[1].Argv.IndexOf("-af") + 1]);
        ffmpeg.Runs.Clear();
        ffmpeg.Results.Enqueue(new ProcessResult(1, [], []));
        ffmpeg.Results.Enqueue(new ProcessResult(1, [], []));
        var raw = await t.Speak("hello");
        Assert.Equal(24000, ApiTtsClient.RateOf(raw));
        Assert.Contains(output.Lines, l => l.Contains("playing the api audio as it came"));
    }

    [Fact]
    public async Task Tts_tuning_moves_pitch_and_speed()
    {
        wire.Reply(200, Audio.Wav(new byte[200], 1, 2, 22050), "audio/wav");
        var t = Tts("TTS_PROVIDER", "custom", "TTS_BASE_URL", "http://box:8880/v1", "TTS_MODEL", "kokoro", "TTS_VOICE", "af_bella", "TTS_API_KEY", "");
        t.Tuning = () => new JsonObject { ["pitch"] = 1.3, ["tempo"] = 0.9, ["length"] = 0.8 };
        await t.Speak("hey");
        var body = wire.Hits[0].Json;
        Assert.Equal(("wav", "af_bella", 1.25), ((string)body["response_format"]!, (string)body["voice"]!, (double)body["speed"]!));
        Assert.Contains("rubberband=pitch=1.300:tempo=0.900", string.Join(" ", ffmpeg.Runs[0].Argv));
        Assert.Equal(22050, ApiTtsClient.RateOf(ffmpeg.Runs[0].Stdin));
    }

    [Fact]
    public async Task Tts_empty_text_is_refused_locally()
    {
        var err = await Assert.ThrowsAsync<ServiceError>(() => Tts().Speak(" ** 🐱 "));
        Assert.Equal(400, err.Status);
        Assert.Empty(wire.Hits);
    }

    [Fact]
    public async Task Elevenlabs_uses_its_own_route_and_header()
    {
        wire.Reply(200, new byte[480], "application/octet-stream");
        var t = (ApiTtsClient)MediaProviders.Tts(Env("TTS_PROVIDER", "elevenlabs", "TTS_API_KEY", Key, "TTS_VOICE", "abc123", "TTS_CHAIN", "0"), "", Platform(), wire.Client());
        Assert.IsType<ElevenLabsTtsClient>(t);
        var wav = await t.Speak("hi [aww]");
        var hit = Assert.Single(wire.Hits);
        Assert.Equal("https://api.elevenlabs.io/v1/text-to-speech/abc123?output_format=pcm_24000", hit.Url);
        Assert.Equal(Key, hit.Headers["xi-api-key"]);
        Assert.False(hit.Headers.ContainsKey("Authorization"));
        Assert.Equal(("hi aww", "eleven_flash_v2_5"), ((string)hit.Json["text"]!, (string)hit.Json["model_id"]!));
        Assert.Equal(24000, ApiTtsClient.RateOf(wav));
        var none = (ApiTtsClient)MediaProviders.Tts(Env("TTS_PROVIDER", "elevenlabs", "TTS_API_KEY", Key), "", Platform(), wire.Client());
        await Assert.ThrowsAsync<ServiceError>(() => none.Speak("hi"));
        Assert.Single(wire.Hits);
    }

    [Fact]
    public async Task Image_openai_body_and_b64_reply()
    {
        wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        var i = Image();
        Assert.False(i.Polls);
        Assert.True(i.Remote);
        var png = await i.Generate("a cat on a roof at night");
        Assert.Equal(Convert.FromBase64String(Png64), png);
        var hit = Assert.Single(wire.Hits);
        Assert.Equal("https://api.openai.com/v1/images/generations", hit.Url);
        Assert.Equal("""{"model":"gpt-image-1","prompt":"a cat on a roof at night","n":1,"size":"1024x1536"}""", hit.Json.ToJsonString());
        Assert.Null(await i.Progress());
        Assert.False((bool)(await i.RefsStatus())!["adapter_downloaded"]!);
    }

    [Fact]
    public void Image_sizes_follow_the_model()
    {
        Assert.Equal("1536x1024", Image().SizeFor(1216, 832));
        Assert.Equal("1024x1024", Image().SizeFor(1024, 1024));
        Assert.Equal("1024x1792", Image("IMAGE_MODEL", "dall-e-3").SizeFor(832, 1216));
        Assert.Equal("1024x1024", Image("IMAGE_MODEL", "dall-e-2").SizeFor(832, 1216));
        Assert.Equal("512x512", Image("IMAGE_SIZE", "512x512").SizeFor(832, 1216));
        var dalle = Image("IMAGE_MODEL", "dall-e-3", "IMAGE_QUALITY", "hd").Body("x", 832, 1216);
        Assert.Equal(("b64_json", "hd"), ((string)dalle["response_format"]!, (string)dalle["quality"]!));
        Assert.Equal((1024, 1200), ApiImageClient.Fit(1100, 1300));
        Assert.Equal((832, 1216), ApiImageClient.Fit(832, 1216));
    }

    [Fact]
    public async Task Image_together_sends_width_height_and_negative()
    {
        wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        var i = (ApiImageClient)MediaProviders.Image(Env("IMAGE_PROVIDER", "together", "IMAGE_API_KEY", Key, "IMAGE_STEPS", "4"), "", Platform(), wire.Client());
        await i.Generate("a lighthouse", 1216, 832);
        var body = wire.Hits[0].Json;
        Assert.Equal("https://api.together.xyz/v1/images/generations", wire.Hits[0].Url);
        Assert.Equal((1216, 832, 4, "b64_json", "png"), ((int)body["width"]!, (int)body["height"]!, (int)body["steps"]!, (string)body["response_format"]!, (string)body["output_format"]!));
        Assert.Equal(ImageSafety.Negative, (string)body["negative_prompt"]!);
        Assert.False(body.ContainsKey("size"));
    }

    [Fact]
    public async Task Image_self_portraits_use_her_look()
    {
        wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}").Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        var i = Image();
        await i.Generate("waving at the camera", selfPortrait: true, refs: ["a", "b"], refScale: 0.5);
        Assert.Equal(ImageSafety.Look + ", waving at the camera", (string)wire.Hits[0].Json["prompt"]!);
        Assert.Contains(output.Lines, l => l.Contains("reference pictures only work with the local image server"));
        File.WriteAllText(look, "  1girl, red hoodie  \n");
        try
        {
            await i.Generate("reading", selfPortrait: true);
        }
        finally
        {
            File.Delete(look);
        }
        Assert.Equal("1girl, red hoodie, reading", (string)wire.Hits[1].Json["prompt"]!);
    }

    [Theory]
    [InlineData("nude cat girl")]
    [InlineData("a sexy nurse")]
    [InlineData("l0li in a dress")]
    [InlineData("s.h.o.t.a")]
    [InlineData("schoolgirl at the beach")]
    [InlineData("a 15 year old girl")]
    [InlineData("cute teen in a park")]
    [InlineData("kids playing in a park")]
    [InlineData("taylor swift on stage")]
    [InlineData("a streamer at her desk")]
    [InlineData("<@1234> as a cat")]
    [InlineData("horny cat girl")]
    [InlineData("rule 34 of her")]
    public async Task Image_refuses_before_any_request(string prompt)
    {
        var i = Image();
        var err = await Assert.ThrowsAsync<ServiceError>(() => i.Generate(prompt));
        Assert.Equal((400, "image 400: refused"), (err.Status, err.Message));
        err = await Assert.ThrowsAsync<ServiceError>(() => i.Generate(prompt, selfPortrait: true));
        Assert.Equal(400, err.Status);
        Assert.Empty(wire.Hits);
        Assert.Contains(output.Lines, l => l.Contains("refused a hosted picture prompt"));
        Assert.DoesNotContain(output.Lines, l => l.Contains(prompt));
    }

    [Theory]
    [InlineData("a photo of a sunset over the sea")]
    [InlineData("realistic painting of a fox")]
    [InlineData("a cozy room with a cat")]
    [InlineData("cat girl drinking tea, anime style")]
    public async Task Image_allows_ordinary_prompts(string prompt)
    {
        wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}").Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        await Image().Generate(prompt);
        await Image().Generate(prompt, selfPortrait: true);
        Assert.Equal(2, wire.Hits.Count);
    }

    [Fact]
    public void Blocked_matches_the_python_image_server()
    {
        Assert.Equal("no", ImageSafety.Blocked("Sexy pose"));
        Assert.Equal("no", ImageSafety.Blocked("lolicon"));
        Assert.Equal("no", ImageSafety.Blocked("loli", negative: true));
        Assert.Null(ImageSafety.Blocked("nsfw, nude", negative: true));
        Assert.Equal("no", ImageSafety.Blocked("nude, child", negative: true));
        Assert.Equal("no", ImageSafety.Blocked("naked 12yo", negative: true));
        Assert.Null(ImageSafety.Blocked("a child flying a kite"));
        Assert.Null(ImageSafety.Blocked("sextant on a desk"));
        Assert.Null(ImageSafety.Why(ImageSafety.Look));
    }

    [Fact]
    public async Task Image_other_tiers_and_empty_prompts_are_refused()
    {
        Assert.Equal(400, (await Assert.ThrowsAsync<ServiceError>(() => Image().Generate("a fox", tier: "nsfw"))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ServiceError>(() => Image().Generate("   "))).Status);
        Assert.Empty(wire.Hits);
    }

    [Fact]
    public async Task Image_hourly_cap_protects_the_bill()
    {
        var i = Image("IMAGE_MAX_PER_HOUR", "2");
        for (var n = 0; n < 2; n++) wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        await i.Generate("a fox");
        await i.Generate("a wolf");
        var err = await Assert.ThrowsAsync<ServiceError>(() => i.Generate("a bear"));
        Assert.Equal(429, err.Status);
        Assert.Equal(2, wire.Hits.Count);
        clock.Mono += 3600;
        wire.Reply(200, "{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}");
        await i.Generate("a bear");
        Assert.Equal(3, wire.Hits.Count);
        Assert.Equal(429, (await Assert.ThrowsAsync<ServiceError>(() => Image("IMAGE_MAX_PER_HOUR", "0").Generate("a fox"))).Status);
    }

    [Fact]
    public async Task Image_retries_once_on_server_errors()
    {
        wire.Reply(500, "oops").Reply(502, "oops").Reply(200, "{}");
        var err = await Assert.ThrowsAsync<ServiceError>(() => Image().Generate("a fox"));
        Assert.Equal(502, err.Status);
        Assert.Equal(2, wire.Hits.Count);
    }

    [Fact]
    public async Task Image_url_replies_are_downloaded_without_the_key()
    {
        var cdn = new Wire().Reply(200, [1, 2, 3], "image/png");
        wire.Reply(200, """{"data":[{"url":"https://cdn.example/x.png"}]}""");
        var i = Image("IMAGE_MODEL", "dall-e-2");
        i.Downloads = cdn.Client();
        Assert.Equal([1, 2, 3], await i.Generate("a fox"));
        Assert.False(cdn.Hits[0].Headers.ContainsKey("Authorization"));
        wire.Reply(200, """{"data":[{"url":"http://plain.example/x.png"}]}""");
        await Assert.ThrowsAsync<ServiceError>(() => i.Generate("a wolf"));
        wire.Reply(200, """{"data":[]}""");
        await Assert.ThrowsAsync<ServiceError>(() => i.Generate("a bear"));
        Assert.Single(cdn.Hits);
    }

    sealed class Local(string name) : IModelService
    {
        public readonly List<string> Calls = [];
        public string Name => name;
        public Task Load(CancellationToken ct = default) { Calls.Add("load"); return Task.CompletedTask; }
        public Task Unload(CancellationToken ct = default) { Calls.Add("unload"); return Task.CompletedTask; }
        public Task<bool> Health(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task Remote_services_skip_the_gpu_manager_and_warm_keeper()
    {
        var p = Platform();
        var llm = new Local("llm");
        var whisper = Whisper();
        var tts = Tts();
        var image = Image();
        var gpu = new GpuManager(new Dictionary<string, IModelService> { ["llm"] = llm, ["whisper"] = whisper, ["tts"] = tts, ["image"] = image }, budgetMb: 7000);
        gpu.Held = "training";
        Assert.Empty(await gpu.Ensure("image"));
        Assert.Empty(await gpu.Ensure("tts"));
        await Assert.ThrowsAsync<RuntimeError>(() => gpu.Ensure("llm"));
        gpu.Held = null;
        await gpu.Ensure("llm");
        await gpu.Ensure("whisper");
        Assert.Equal(["llm"], gpu.Resident);
        Assert.Equal(5500, gpu.UsedMb());
        var keeper = new WarmKeeper(gpu, clock, output);
        Assert.Equal(["llm"], gpu.Pinned.OrderBy(x => x));
        await keeper.Tick();
        Assert.Equal(["llm"], gpu.Resident);
        var status = gpu.Status();
        Assert.Equal("""["whisper","tts","image"]""", status["remote"]!.ToJsonString());
        Assert.Equal("""{"llm":true}""", status["warm"]!["resident"]!.ToJsonString());
        await gpu.ReleaseAll();
        Assert.Equal(["load", "unload"], llm.Calls);
        Assert.Null(new GpuManager(new Dictionary<string, IModelService> { ["llm"] = llm }).Status()["remote"]);
    }

    [Fact]
    public async Task Real_local_server_round_trip()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add(Py.F("http://127.0.0.1:%d/", port));
        server.Start();
        var seen = new List<string>();
        var serving = Task.Run(async () =>
        {
            for (var n = 0; n < 3; n++)
            {
                var ctx = await server.GetContextAsync();
                using var read = new MemoryStream();
                await ctx.Request.InputStream.CopyToAsync(read);
                seen.Add(ctx.Request.Url!.AbsolutePath + " " + ctx.Request.Headers["Authorization"] + " " + read.Length);
                byte[] reply = ctx.Request.Url.AbsolutePath switch
                {
                    "/v1/audio/transcriptions" => """{"text":"hello cinder"}"""u8.ToArray(),
                    "/v1/audio/speech" => Audio.Wav(new byte[480], 1, 2, 24000),
                    _ => Encoding.UTF8.GetBytes("{\"data\":[{\"b64_json\":\"" + Png64 + "\"}]}"),
                };
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(reply);
                ctx.Response.Close();
            }
        });
        var env = Env("WHISPER_PROVIDER", "custom", "WHISPER_BASE_URL", Py.F("http://127.0.0.1:%d/v1", port), "WHISPER_MODEL", "small", "WHISPER_API_KEY", "local-key-1",
            "TTS_PROVIDER", "custom", "TTS_BASE_URL", Py.F("http://127.0.0.1:%d/v1", port), "TTS_MODEL", "kokoro", "TTS_VOICE", "af_sky", "TTS_CHAIN", "0",
            "IMAGE_PROVIDER", "custom", "IMAGE_BASE_URL", Py.F("http://127.0.0.1:%d/v1", port), "IMAGE_MODEL", "sdxl");
        var p = Platform();
        Assert.Equal("hello cinder", await MediaProviders.Whisper(env, "", p).Transcribe(Wav()));
        Assert.Equal(24000, ApiTtsClient.RateOf(await MediaProviders.Tts(env, "", p).Speak("hi there")));
        Assert.Equal(Convert.FromBase64String(Png64), await MediaProviders.Image(env, "", p).Generate("a fox"));
        await serving.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("/v1/audio/transcriptions Bearer local-key-1 ", seen[0]);
        Assert.StartsWith("/v1/audio/speech  ", seen[1]);
        Assert.StartsWith("/v1/images/generations  ", seen[2]);
    }
}
