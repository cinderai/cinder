using System.Reflection;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Parity;

public sealed partial class Rig
{
    readonly Scenario scenario;
    readonly JsonArray steps = new();
    readonly JsonObject schemas = new();
    JsonArray log = new();
    readonly CaptureOutput output = new();
    readonly Queue<JsonObject> llmScript = new();
    readonly Queue<string> deepseekScript = new();
    readonly Queue<JsonObject> imageScript = new();

    public Rig(Scenario scenario)
    {
        this.scenario = scenario;
        Clock = new VirtualClock(scenario.Start, scenario.Mono);
        Loop = new VirtualLoop(Clock);
        Random = new PyRandom(scenario.Seed);
        Secrets = new DetSecrets(new PyRandom(scenario.Seed + 1000003));
        var sql = new PyRandom(scenario.Seed + 2000003);
        Rng.Global = Random;
        WebMod.Board = new Board(Clock.Time);
        WebMod.Mono = Clock.Monotonic;
        Avatar.Clock = Clock.Time;
        Config = scenario.BuildConfig();
        Platform = new Platform
        {
            Clock = Clock,
            Random = Random,
            Secrets = Secrets,
            Files = RealFileSystem.Instance,
            Processes = ProcessRunner.Instance,
            Out = output,
            Env = new Env(new Dictionary<string, string> { ["MAINTENANCE_FILE"] = "/nonexistent/cinder-parity-maintenance", ["MEMORY_REFLECT"] = "0", ["TZ"] = "UTC" }),
            SqlRandom = sql.SqlRandom,
        };
        Memory = new Memory(":memory:", Clock, Random, sql.SqlRandom);
        Sharing.Live = new Watch(Clock.Time, Clock, Secrets, output);
        Surface = new RecordingSurface(this);
        Llm = new ScriptLlm(this);
        Image = new RecordingImage(this);
        DeepSeek = new RecordingDeepSeek(this);
        Voice = new RecordingVoice(this);
        Screen = new RecordingScreen(this);
        BuildVoice();
    }

    public RecordingImage Image { get; }
    public RecordingDeepSeek DeepSeek { get; }
    public RecordingVoice Voice { get; }
    public RecordingScreen Screen { get; }

    public static PyError Error(string name, string message) => name switch
    {
        "LLMError" => new LlmError(message),
        "ServiceError" => new ServiceError(message),
        "ValueError" => new ValueError(message),
        "RuntimeError" => new RuntimeError(message),
        _ => new PyError(name, message),
    };

    public VirtualClock Clock { get; }
    public VirtualLoop Loop { get; }
    public PyRandom Random { get; }
    public DetSecrets Secrets { get; }
    public Config Config { get; }
    public Platform Platform { get; }
    public Memory Memory { get; }
    public RecordingSurface Surface { get; }
    public ScriptLlm Llm { get; }
    public long SelfId => scenario.SelfId;

    public void Note(JsonObject entry) => log.Add(entry);

    public JsonObject NextLlm() => llmScript.Count > 0 ? llmScript.Dequeue() : new JsonObject { ["error"] = "LLMError", ["message"] = "script ran out" };

    public string NextDeepseek() => deepseekScript.Count > 0 ? deepseekScript.Dequeue() : "forty two";

    public JsonObject NextImage() => imageScript.Count > 0 ? imageScript.Dequeue() : new JsonObject { ["bytes_text"] = "png-bytes" };

    public string ToolsSha(JsonArray tools)
    {
        var canon = PyJson.Dumps(tools, JsonStyle.Canonical);
        var sha = Py.Sha256Hex(Py.Utf8(canon));
        if (!schemas.ContainsKey(sha)) schemas[sha] = tools.DeepClone();
        return sha;
    }

    public static string Pascal(string snake) => string.Concat(snake.Split('_').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    static string Camel(string snake)
    {
        var p = Pascal(snake);
        return p.Length == 0 ? p : char.ToLowerInvariant(p[0]) + p[1..];
    }

    public JsonObject Play()
    {
        BuildBrain();
        foreach (var line in scenario.Lines)
        {
            var kind = (string?)line["kind"];
            switch (kind)
            {
                case "memory": CallMemory(line); break;
                case "sql": Memory.Sql.Exec((string)line["sql"]!, (line["args"] as JsonArray ?? new JsonArray()).Select(PyJson.ToPlain).ToArray()); break;
                case "surface": Surface.Configure(line); break;
                case "llm": llmScript.Enqueue(line); break;
                case "deepseek": deepseekScript.Enqueue((string?)line["answer"] ?? "forty two"); break;
                case "image": imageScript.Enqueue(line); break;
                case "event": steps.Add(Step(line)); break;
                default:
                    if (!VoiceLine(line)) throw new InvalidOperationException("unknown scenario line kind " + kind);
                    break;
            }
        }
        return new JsonObject
        {
            ["scenario"] = scenario.Name,
            ["schemas"] = schemas,
            ["steps"] = steps,
            ["db"] = Transcript.DumpDb(Memory.Sql),
        };
    }

    JsonObject Step(JsonObject ev)
    {
        log = new JsonArray();
        output.Lines.Clear();
        JsonNode? result;
        try
        {
            result = Loop.Run(() => Dispatch(ev));
        }
        catch (NotImplementedException e)
        {
            result = new JsonObject { ["not_ported"] = e.Message };
        }
        catch (PyError e)
        {
            result = new JsonObject { ["raised"] = e.PyRepr };
        }
        return new JsonObject
        {
            ["event"] = ev.DeepClone(),
            ["result"] = result,
            ["log"] = log,
            ["stdout"] = new JsonArray(output.Lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
        };
    }

    async Task<JsonNode?> Dispatch(JsonObject ev)
    {
        var type = (string?)ev["type"];
        switch (type)
        {
            case "tick":
                await Clock.Sleep(Py.Float(PyJson.ToPlain(ev["seconds"])));
                return null;
            case "message": return await Message(ev);
            case "steer": return await Steer(ev);
            case "nudge": return await Nudge(ev);
            case "reaction": return await Reaction(ev);
            case "verify": return await Verify(ev, false);
            case "join": return await Verify(ev, true);
            case "consent": return await Consent(ev);
            case "http": return await Http(ev);
            default:
                var (handled, result) = await VoiceEvent(ev);
                if (!handled) throw new InvalidOperationException("unknown event type " + type);
                return result;
        }
    }

    void CallMemory(JsonObject line)
    {
        var name = Pascal((string)line["call"]!);
        var args = (line["args"] as JsonArray ?? new JsonArray()).Select(PyJson.ToPlain).ToList();
        var kwargs = (line["kwargs"] as JsonObject ?? new JsonObject()).ToDictionary(kv => Camel(kv.Key), kv => PyJson.ToPlain(kv.Value));
        var method = typeof(Memory).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == name)
            .FirstOrDefault(m => m.GetParameters().Length >= args.Count) ?? throw new InvalidOperationException("Memory has no method " + name);
        var ps = method.GetParameters();
        var values = new object?[ps.Length];
        for (var i = 0; i < ps.Length; i++)
        {
            object? raw = i < args.Count ? args[i] : kwargs.TryGetValue(ps[i].Name!, out var kv) ? kv : ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
            values[i] = Coerce(raw, ps[i].ParameterType);
        }
        method.Invoke(Memory, values);
    }

    static object? Coerce(object? raw, Type t)
    {
        if (raw == null) return null;
        var u = Nullable.GetUnderlyingType(t) ?? t;
        if (u == typeof(long)) return Py.Int(raw);
        if (u == typeof(int)) return (int)Py.Int(raw);
        if (u == typeof(double)) return Py.Float(raw);
        if (u == typeof(bool)) return Py.Truthy(raw);
        if (u == typeof(string)) return Py.Str(raw);
        if (u == typeof(byte[])) return raw is string s ? Py.Utf8(s) : raw;
        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(u) && raw is List<object?> list)
        {
            var el = u.IsGenericType ? u.GetGenericArguments()[0] : typeof(object);
            var typed = Array.CreateInstance(el, list.Count);
            for (var i = 0; i < list.Count; i++) typed.SetValue(Coerce(list[i], el), i);
            return typed;
        }
        return raw;
    }
}
