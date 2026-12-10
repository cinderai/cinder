using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Parity;

public sealed partial class Rig
{
    Tools? tools;
    Agent? agent;
    Decider? decider;
    CinderCore? core;

    public Tools Tools => Brain().Tools;
    public Agent Agent => Brain().Agent;
    public Decider Decider => Brain().Decider;
    public CinderCore Core => Brain().Core;

    (Tools Tools, Agent Agent, Decider Decider, CinderCore Core) Brain()
    {
        if (core == null)
        {
            CinderCore.MaintenanceFile = Platform.Env.Get("MAINTENANCE_FILE") ?? CinderCore.MaintenanceFile;
            Avatar.Clock = Clock.Time;
            Avatar.Out = Platform.Out;
            Avatar.Bus = new AvatarBus();
            tools = new Tools(Surface, Memory, Platform, image: Image, deepseek: DeepSeek, voice: Voice, selfId: SelfId, screen: Screen);
            tools.Around = async (name, args, ctx, inner) =>
            {
                var entry = new JsonObject { ["tool"] = name, ["args"] = args?.DeepClone(), ["out"] = null };
                Note(entry);
                var output = await inner();
                entry["out"] = output;
                return output;
            };
            agent = new Agent(Llm, tools, scenario.Persona, Platform, maxRounds: Config.MaxRounds);
            decider = new Decider(Llm, Platform, cooldown: Config.CooldownSeconds);
            core = new CinderCore(Config, Memory, agent, decider, Surface, Platform);
        }
        return (tools!, agent!, decider!, core);
    }

    public void BuildBrain() => Brain();

    static Incoming ToIncoming(JsonObject m)
    {
        bool B(string k) => m[k] is { } v && Py.Truthy(PyJson.ToPlain(v));
        long L(string k) => Py.Int(PyJson.ToPlain(m[k]));
        return new Incoming(L("id"), L("channel_id"), L("guild_id"), L("author_id"), (string)m["author_name"]!, (string)m["text"]!,
            B("mentioned"), B("replied_to_me"), B("from_bot"), B("via_voice"), B("small_call"), B("listen_only"), B("replied_other"), B("dm"));
    }

    static JsonObject Plain(RunResult r) => new()
    {
        ["errors"] = r.Errors,
        ["failed"] = r.Failed,
        ["fell_back"] = r.FellBack,
        ["rounds"] = r.Rounds,
        ["sent"] = new JsonArray(r.Sent.Select(s => (JsonNode?)s).ToArray()),
        ["tool_calls"] = r.ToolCalls,
    };

    async Task<JsonNode?> Message(JsonObject ev) => JsonValue.Create(await Core.OnMessage(ToIncoming((JsonObject)ev["msg"]!)));

    Task<JsonNode?> Steer(JsonObject ev)
    {
        Core.Steer(Py.Int(PyJson.ToPlain(ev["channel_id"])), ev["hint"] is { } h ? Py.Str(PyJson.ToPlain(h)) : null);
        return Task.FromResult<JsonNode?>(null);
    }

    async Task<JsonNode?> Nudge(JsonObject ev) => Plain(await Core.Nudge(Py.Int(PyJson.ToPlain(ev["channel_id"])), Py.Str(PyJson.ToPlain(ev["hint"]))));
}
