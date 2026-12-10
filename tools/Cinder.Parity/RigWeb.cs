using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Web;

namespace Cinder.Parity;

public sealed class ParityLive : ILive
{
    public IReadOnlyList<ChannelInfo> TextChannels() => [new ChannelInfo("10", "general", "text")];

    public IReadOnlyList<ChannelInfo> VoiceChannels() => [new ChannelInfo("55", "hangout", "voice", [])];

    public IReadOnlyList<JsonObject> VoicePeople(long channelId) => [];

    public IReadOnlyList<JsonObject> Members(string query = "", int limit = 10) => [];

    public string? MemberName(long userId) => null;

    public Task Typing(long channelId, double seconds = 8) => Task.CompletedTask;

    public Task<JsonObject> Profile() => Task.FromResult(new JsonObject());

    public JsonObject GuildInfo() => new();

    public Task<int> PingNow() => Task.FromResult(0);

    public Task<string> RunSetup(bool undo = false) => Task.FromResult("");

    public void Forget()
    {
    }
}

public sealed class ParityBot(Rig rig, IToolbox tools, ILive live) : IBot
{
    public Config Config => rig.Config;
    public Memory Memory => rig.Memory;
    public IToolbox? Tools => tools;
    public IVoice? Voice => null;
    public ITtsClient? Tts => null;
    public IMessageHandler? Core => null;
    public IGpu? Gpu => null;
    public IReflector? Reflector => null;
    public ILive? Live => live;
    public bool IsReady => true;
    public long? SelfId => rig.SelfId;
    public long OwnerId => rig.Config.OwnerId;
    public ISurface? Surface => rig.Surface;
    public double? Latency => 0.05;
    public string? UserText => Py.F("namespace(id=%s)", rig.SelfId);
}

public sealed partial class Rig
{
    static readonly string[] KeepHeaders = ["Content-Type", "Set-Cookie", "Location", "Allow", "Cache-Control", "Content-Security-Policy", "X-Frame-Options"];

    LocalClient? http;
    string? csrf;
    readonly Dictionary<string, string> cookies = new();

    public Cinder.Core.Tools? RigTools { get; set; }

    public Dash? Dash { get; private set; }

    async Task<LocalClient> Web()
    {
        if (http != null) return http;
        var root = Directory.CreateTempSubdirectory("cinder-parity-").FullName;
        File.WriteAllText(System.IO.Path.Join(root, "persona.md"), scenario.Persona + "\n");
        File.WriteAllText(System.IO.Path.Join(root, "appearance.md"), "gray hair\n");
        File.WriteAllText(System.IO.Path.Join(root, "look.txt"), "1girl, cat ears\n");
        Directory.CreateDirectory(System.IO.Path.Join(root, "data"));
        RigTools ??= new Cinder.Core.Tools(Surface, Memory, Platform, image: Image, deepseek: DeepSeek, voice: Voice, selfId: SelfId, screen: Screen);
        var bot = new ParityBot(this, RigTools, new ParityLive());
        Dash = new Dash(bot, Config, Config.WebKey, Config.BasePath, Platform, live: bot.Live, root: root, data: System.IO.Path.Join(root, "data"),
            smi: () => Task.FromResult("RTX, 6000, 16000, 12\n"), apps: () => Task.FromResult("1234, /usr/bin/ollama, 5000\n"));
        http = new LocalClient(WebApp.BuildApp(Dash, new Dictionary<string, string>()));
        await http.Start();
        return http;
    }

    async Task<JsonNode?> Http(JsonObject ev)
    {
        var c = await Web();
        var headers = new List<KeyValuePair<string, string>>();
        var given = ev["headers"] as JsonObject ?? new JsonObject();
        foreach (var (k, node) in given)
        {
            var v = (string?)node ?? "";
            if (v == "$key") v = Config.WebKey;
            else if (v == "$csrf") v = csrf ?? "";
            headers.Add(new(k, v));
        }
        if (cookies.Count > 0) headers.Add(new("Cookie", string.Join("; ", cookies.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))));
        byte[]? body = null;
        if (ev.ContainsKey("json"))
        {
            body = Encoding.UTF8.GetBytes(Py.JsonDumps(PyJson.ToPlain(ev["json"])));
            if (!headers.Any(h => h.Key == "Content-Type")) headers.Add(new("Content-Type", "application/json"));
        }
        var r = await c.Request((string?)ev["method"] ?? "GET", (string)ev["path"]!, headers, body);
        var output = new JsonObject { ["status"] = r.Status };
        var kept = new JsonObject();
        foreach (var h in KeepHeaders)
        {
            var vals = r.Headers(h);
            if (vals.Count == 1) kept[h] = vals[0];
            else if (vals.Count > 1) kept[h] = new JsonArray(vals.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
        }
        output["headers"] = kept;
        foreach (var set in r.Headers("Set-Cookie"))
        {
            var (k, _, v) = Py.Partition(Py.Partition(set, ";").head, "=");
            cookies[k] = v;
        }
        if (r.ContentType == "application/json" && r.Body.Length > 0)
        {
            var json = PyJson.Loads(r.Text);
            output["json"] = json;
            if (json is JsonObject o && o["csrf"] is JsonValue cv && cv.TryGetValue<string>(out var token)) csrf = token;
        }
        else output["text"] = r.Text;
        return output;
    }
}
