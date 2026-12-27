using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed partial class Decider : IDecider
{
    public const string Prompt =
        "You decide if Cinder, a cat girl in a small friends' discord server, should chime in on the LAST message. " +
        "She is a friend in the chat, not a helper. Most messages are not for her, so lean NO. " +
        "YES only when a normal friend would jump in: a question to the whole room that nobody answered yet, something said about her, " +
        "or a joke aimed at nobody that begs for a punchline. " +
        "NO for people talking to each other, private stuff, arguments between two people, filler like ok or lol, and one word replies. " +
        "Answer with one word, YES or NO.";

    public static readonly IReadOnlyList<(string Chat, string Answer)> Shots =
    [
        ("mia: does anyone know a good game for 4 people\njoe: idk\nmia: anyone??", "YES"),
        ("joe: what do you call a cat that can't stop talking", "YES"),
        ("mia: joe did you finish the essay\njoe: almost, sending it tonight", "NO"),
        ("joe: lol\nmia: ok", "NO"),
        ("mia: you never listen\njoe: i literally did what you said\nmia: no you didnt", "NO"),
        ("mia: want pizza tonight?\njoe: sure", "NO"),
    ];

    public static double Timeout { get; set; } = OllamaClient.EnvFloat("DECIDE_TIMEOUT", 30);

    readonly Platform platform;

    public Decider(ILlmClient? llm, Platform platform, double cooldown = 120.0, Func<double>? clock = null, IGpu? gpu = null, string? prompt = null, IReadOnlyList<(string Chat, string Answer)>? shots = null)
    {
        this.platform = platform;
        Llm = llm;
        PromptText = string.IsNullOrEmpty(prompt) ? Prompt : prompt;
        ShotList = shots ?? Shots;
        Cooldown = cooldown;
        Clock = clock ?? platform.Clock.Monotonic;
        Gpu = gpu;
    }

    public ILlmClient? Llm { get; private set; }
    public IGpu? Gpu { get; set; }
    public Func<double> Clock { get; set; }
    public string PromptText { get; set; }
    public IReadOnlyList<(string Chat, string Answer)> ShotList { get; set; }
    public double Cooldown { get; set; }
    public Dictionary<long, double> LastSpoke { get; } = new();

    public void MarkSpoke(long channelId) => LastSpoke[channelId] = Clock();

    public bool CoolingDown(long channelId) => LastSpoke.TryGetValue(channelId, out var last) && Clock() - last < Cooldown;

    public List<JsonObject> Messages(string transcript, string hint = "")
    {
        var all = Py.SplitLines(Py.Strip(transcript));
        var lines = all.Skip(Math.Max(0, all.Count - 12)).ToList();
        var convo = new List<JsonObject> { new() { ["role"] = "system", ["content"] = Identity.Now.Fill(PromptText) + (hint.Length > 0 ? " " + hint : "") } };
        foreach (var (chat, answer) in ShotList)
        {
            convo.Add(new JsonObject { ["role"] = "user", ["content"] = Identity.Now.Fill(chat) });
            convo.Add(new JsonObject { ["role"] = "assistant", ["content"] = answer });
        }
        var body = string.Join("\n", lines.Take(lines.Count - 1));
        var last = "LAST MESSAGE: " + lines[^1];
        convo.Add(new JsonObject { ["role"] = "user", ["content"] = (body.Length > 0 ? body + "\n" : "") + last });
        return convo;
    }

    public async Task<bool> ShouldSpeak(long channelId, string transcript, string hint = "", CancellationToken ct = default)
    {
        if (Py.Strip(transcript).Length == 0 || CoolingDown(channelId)) return false;
        JsonObject reply;
        try
        {
            if (Gpu != null) await platform.Clock.WaitFor(c => Gpu.Ensure("llm", ct: c), Timeout, ct);
            var messages = Messages(transcript, hint);
            reply = await platform.Clock.WaitFor(c => Llm!.Chat(messages, think: false, maxTokens: 4, ct: c), Timeout, ct);
        }
        catch (Exception err) when (err is not OperationCanceledException and not PyCancelled)
        {
            return false;
        }
        var content = PyJson.ToPlain(reply["content"]);
        return Py.Upper(Py.Strip(Py.Truthy(content) ? Py.Str(content) : "")).StartsWith("YES", StringComparison.Ordinal);
    }
}
