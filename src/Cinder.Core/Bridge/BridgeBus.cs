using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core.Bridge;

public sealed class BridgeBus(BridgeOptions options, Platform platform, Memory? memory = null)
{
    public const int Replaced = 4000;
    public const int Kicked = 4001;
    public const int SwitchedOff = 4003;
    public const int Flooded = 1008;
    public const int GoingAway = 1001;
    public const int MaxGame = 100;
    public const int MaxName = 64;
    public const int MaxDescription = 300;
    public const int MaxContext = 1000;
    public const int MaxQuery = 1000;
    public const int MaxState = 3000;
    public const int MaxResult = 500;
    public const int MaxSpeechId = 256;
    public const double SayGap = 10;

    static readonly string[] Priorities = ["low", "medium", "high", "critical"];

    readonly List<BridgeClient> clients = [];
    readonly Dictionary<string, List<string>> contexts = new(StringComparer.Ordinal);
    readonly List<JsonObject> results = [];
    readonly List<JsonObject> events = [];
    HashSet<string>? baseNames;

    public BridgeOptions Options { get; } = options;
    public Func<string, bool>? Taken { get; set; }
    public Func<string?>? Blocked { get; set; }
    public Func<string?>? Talking { get; set; }
    public Func<BridgeTurn, Task<RunResult>>? Runner { get; set; }
    public Func<BridgeClient, string, Task<string>>? Speak { get; set; }
    public IReadOnlyList<BridgeClient> Clients => clients;

    double Now => platform.Clock.Monotonic();

    public bool On => memory?.GetState("bridge_on") != "0";

    public bool SayOn => memory?.GetState("bridge_say") is { } s ? s == "1" : Options.Say;

    public long Channel => memory?.GetState("bridge_channel") is { } s && long.TryParse(s, out var id) ? id : Options.Channel;

    bool IsTaken(string tool)
    {
        if (Taken != null) return Taken(tool);
        baseNames ??= Cinder.Core.Tools.Schemas().Select(s => (string)s!["function"]!["name"]!).ToHashSet(StringComparer.Ordinal);
        return baseNames.Contains(tool);
    }

    void Log(string what, string game = "")
    {
        platform.Out.Print("bridge: " + (game.Length > 0 ? game + ": " : "") + what);
        events.Add(new JsonObject { ["at"] = platform.Clock.Time(), ["game"] = game, ["what"] = what });
        if (events.Count > 50) events.RemoveRange(0, events.Count - 50);
    }

    static byte[] Hash(string s) => SHA256.HashData(Encoding.UTF8.GetBytes(s));

    public BridgeAdmit Admit(string? origin, string? token)
    {
        if (!On) return new(false, 503, "the Cinder API is switched off");
        var keyed = Options.Token.Length > 0;
        if (keyed && !CryptographicOperations.FixedTimeEquals(Hash(token ?? ""), Hash(Options.Token))) return new(false, 401, "wrong or missing token");
        if (!string.IsNullOrEmpty(origin) && WebOrigin(origin) && !keyed && !Options.Origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            return new(false, 403, "web pages can't connect without a token");
        if (clients.Count >= Options.MaxClients) return new(false, 503, "too many apps connected");
        return new(true, 101, "");
    }

    static bool WebOrigin(string origin) => origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || origin == "null";

    public BridgeClient? Open(IBridgeLink link)
    {
        if (!On || clients.Count >= Options.MaxClients) return null;
        var c = new BridgeClient(link, Now) { Tokens = Options.Burst };
        clients.Add(c);
        return c;
    }

    BridgeClient? ByLink(IBridgeLink link) => clients.FirstOrDefault(c => ReferenceEquals(c.Link, link));

    public BridgeClient? ByGame(string game) => clients.FirstOrDefault(c => c.Live && c.Game == game);

    public void Closed(IBridgeLink link)
    {
        if (ByLink(link) is { } c) Drop(c, "disconnected");
    }

    void Drop(BridgeClient c, string why)
    {
        if (!c.Live) return;
        c.Live = false;
        clients.Remove(c);
        foreach (var p in c.Pending.Values) p.TrySetResult((false, "the game disconnected before answering"));
        c.Pending.Clear();
        c.Lines.Clear();
        c.NextForce = null;
        c.EngagedUntil = 0;
        if (c.Game != null) Log(why, c.Game);
    }

    async Task Shut(BridgeClient c, int code, string why)
    {
        Drop(c, why);
        try
        {
            await c.Link.Close(code, why);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
        }
    }

    public async Task<bool> Kick(string game)
    {
        var c = ByGame(game);
        if (c == null) return false;
        await Shut(c, Kicked, "kicked by the owner");
        return true;
    }

    public async Task SetOn(bool on)
    {
        memory?.SetState("bridge_on", on ? "1" : "0");
        Log(on ? "switched on" : "switched off");
        if (on) return;
        foreach (var c in clients.ToList()) await Shut(c, SwitchedOff, "the Cinder API was switched off");
    }

    public void SetSay(bool on)
    {
        memory?.SetState("bridge_say", on ? "1" : "0");
        Log(on ? "cinder/say allowed" : "cinder/say blocked");
    }

    public async Task Stop()
    {
        foreach (var c in clients.ToList()) await Shut(c, GoingAway, "Cinder is shutting down");
    }

    bool Take(BridgeClient c)
    {
        var now = Now;
        c.Tokens = Math.Min(Options.Burst, c.Tokens + (now - c.Refilled) * Options.PerSecond);
        c.Refilled = now;
        if (c.Tokens < 1) return false;
        c.Tokens -= 1;
        return true;
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    static double? Num(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    public async Task Receive(IBridgeLink link, string text)
    {
        var c = ByLink(link);
        if (c == null || !c.Live) return;
        if (!Take(c))
        {
            if (++c.Drops > Options.DropLimit) await Shut(c, Flooded, "too many messages");
            return;
        }
        JsonObject msg;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o) return;
            msg = o;
        }
        catch (System.Text.Json.JsonException)
        {
            return;
        }
        var command = Str(msg["command"]);
        var game = Str(msg["game"]);
        if (command == null || string.IsNullOrWhiteSpace(game) || game.Length > MaxGame) return;
        var data = msg["data"] as JsonObject ?? new JsonObject();
        if (c.Game == null) await Bind(c, game);
        else if (c.Game != game) return;
        switch (command)
        {
            case "startup":
                await Startup(c);
                break;
            case "context":
                Context(c, data);
                break;
            case "actions/register":
                Register(c, data);
                break;
            case "actions/unregister":
                Unregister(c, data);
                break;
            case "actions/force":
                Force(c, data);
                break;
            case "action/result":
                Result(c, data);
                break;
            case "speech/started":
                SpeechStarted(c, data);
                break;
            case "speech/ended":
                if (Str(data["id"]) is { } id) SpeechEnded(c, id);
                break;
            case "cinder/say":
                if (Str(data["text"]) is { } line) _ = Aio.Spawn(() => Say(c, line));
                break;
        }
    }

    async Task Bind(BridgeClient c, string game)
    {
        if (ByGame(game) is { } old && !ReferenceEquals(old, c)) await Shut(old, Replaced, "replaced by a new connection");
        c.Game = game;
        var stem = BridgeText.Slug(game, 20) is { Length: > 0 } slug ? slug : "app";
        var unique = stem;
        for (var n = 2; clients.Any(o => o.Live && !ReferenceEquals(o, c) && o.Slug == unique); n++) unique = stem + "_" + n;
        c.Slug = unique;
        Log("connected", game);
    }

    async Task Startup(BridgeClient c)
    {
        c.actions.Clear();
        c.NextForce = null;
        Log("startup", c.Game!);
        var ack = new JsonObject
        {
            ["command"] = "startup",
            ["data"] = new JsonObject
            {
                ["session"] = new JsonObject
                {
                    ["sessionId"] = c.Link.Id,
                    ["characterId"] = Options.Character,
                    ["displayName"] = Options.DisplayName,
                },
            },
        };
        await SendTo(c, ack);
    }

    async Task<bool> SendTo(BridgeClient c, JsonObject message)
    {
        try
        {
            await c.Link.Send(message.ToJsonString());
            return true;
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Drop(c, "send failed");
            return false;
        }
    }

    void Remember(string game, string line)
    {
        if (!contexts.TryGetValue(game, out var list)) contexts[game] = list = [];
        list.Add(line);
        if (list.Count > Options.ContextKeep) list.RemoveRange(0, list.Count - Options.ContextKeep);
    }

    public IReadOnlyList<string> ContextOf(string game) => contexts.TryGetValue(game, out var list) ? list : [];

    void Context(BridgeClient c, JsonObject data)
    {
        var message = BridgeText.Flat(Str(data["message"]), MaxContext);
        if (message.Length == 0) return;
        Remember(c.Game!, message);
        c.Fresh.Add(message);
        if (c.Fresh.Count > Options.NoteLines) c.Fresh.RemoveRange(0, c.Fresh.Count - Options.NoteLines);
        if (Bool(data["silent"]) != true) Wake(c, false);
    }

    void Register(BridgeClient c, JsonObject data)
    {
        if (data["actions"] is not JsonArray list) return;
        foreach (var item in list)
        {
            if (item is not JsonObject a) continue;
            var name = Str(a["name"]);
            if (string.IsNullOrEmpty(name) || name.Length > MaxName) continue;
            var schema = SchemaCheck.Normalize(a["schema"]);
            if (schema == null) continue;
            var description = BridgeText.Flat(Str(a["description"]), MaxDescription);
            var old = c.Find(name);
            if (old == null && c.actions.Count >= Options.MaxActions) continue;
            var tool = old?.Tool ?? ToolName(c, name);
            if (tool == null) continue;
            var action = new BridgeAction(name, tool, description, schema, SchemaCheck.HasFields(schema));
            if (old != null) c.actions[c.actions.IndexOf(old)] = action;
            else c.actions.Add(action);
        }
    }

    string? ToolName(BridgeClient c, string name)
    {
        var action = BridgeText.Slug(name, 40);
        if (action.Length == 0) action = "action";
        var stem = c.Slug + "_" + action;
        if (IsTaken(stem)) stem = "game_" + stem;
        var tool = stem;
        for (var n = 2; c.actions.Any(a => a.Tool == tool) || IsTaken(tool); n++)
        {
            if (n > 99) return null;
            tool = stem + "_" + n;
        }
        return tool;
    }

    void Unregister(BridgeClient c, JsonObject data)
    {
        if (data["action_names"] is not JsonArray names) return;
        var gone = names.Select(Str).Where(n => n != null).ToHashSet(StringComparer.Ordinal);
        c.actions.RemoveAll(a => gone.Contains(a.Name));
    }

    void Result(BridgeClient c, JsonObject data)
    {
        var id = Str(data["id"]);
        var ok = Bool(data["success"]);
        if (id == null || ok == null) return;
        if (!c.Pending.Remove(id, out var waiter)) return;
        waiter.TrySetResult((ok.Value, BridgeText.Flat(Str(data["message"]), MaxResult)));
    }

    void SpeechStarted(BridgeClient c, JsonObject data)
    {
        var id = Str(data["id"]);
        var speaker = BridgeText.Flat(Str(data["speaker"]), 200);
        if (string.IsNullOrEmpty(id) || id.Length > MaxSpeechId || speaker.Length == 0 || c.Ended.Contains(id) || c.Lines.ContainsKey(id)) return;
        var reply = Str(data["reply"]) is "never" or "always" ? Str(data["reply"])! : "maybe";
        var ms = Num(data["expected_duration_ms"]);
        var until = Now + (ms is >= 0 and <= 600000 ? ms.Value / 1000 + 2 : 30);
        c.Lines[id] = (until, reply);
        var said = BridgeText.Flat(Str(data["text"]), 4000);
        var line = said.Length > 0 ? speaker + " says: " + said : speaker + " is talking";
        Remember(c.Game!, line);
        c.Fresh.Add(line);
        if (c.Fresh.Count > Options.NoteLines) c.Fresh.RemoveRange(0, c.Fresh.Count - Options.NoteLines);
        _ = Aio.Spawn(async () =>
        {
            await platform.Clock.Sleep(Math.Max(0, until - Now));
            if (c.Live && c.Lines.TryGetValue(id, out var open) && open.Until <= Now) SpeechEnded(c, id);
        });
    }

    void SpeechEnded(BridgeClient c, string id)
    {
        if (!c.Lines.Remove(id, out var line)) return;
        c.Ended.Add(id);
        c.EndedOrder.Enqueue(id);
        while (c.EndedOrder.Count > 512) c.Ended.Remove(c.EndedOrder.Dequeue());
        c.LastReply = line.Reply;
        if (c.Lines.Count == 0 && c.LastReply != "never") Wake(c, c.LastReply == "always");
    }

    void Wake(BridgeClient c, bool always)
    {
        c.WantTurn = true;
        c.Always |= always;
        if (c.Waking) return;
        c.Waking = true;
        _ = Aio.Spawn(async () =>
        {
            try
            {
                await WakeLoop(c);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Log("context turn failed: " + Errs.Repr(err), c.Game ?? "");
            }
            finally
            {
                c.Waking = false;
            }
        });
    }

    async Task WakeLoop(BridgeClient c)
    {
        await platform.Clock.Sleep(Options.Debounce);
        var started = Now;
        while (c.Live && c.WantTurn)
        {
            if (Now - started > 120) return;
            if (c.Forcing || c.Lines.Count > 0)
            {
                await platform.Clock.Sleep(1);
                continue;
            }
            var left = c.LastTurn + Options.Cooldown - Now;
            if (left > 0 && !c.Always)
            {
                await platform.Clock.Sleep(left);
                continue;
            }
            var busy = Blocked?.Invoke() ?? Talking?.Invoke();
            c.WantTurn = false;
            c.Always = false;
            if (busy != null)
            {
                Log("context not answered, " + busy, c.Game!);
                c.Fresh.Clear();
                return;
            }
            var fresh = c.Fresh.ToList();
            c.Fresh.Clear();
            var prompt = Py.F("(%s sent new things through the Cinder API)\n%s\nReact only if it's worth it: use its tools if it makes sense, say something short, or stay quiet.", BridgeText.Flat(c.Game, MaxGame), BridgeText.Fence(fresh));
            await Run(c, prompt, ToolsFor(c, null, null), false, null, fresh.Count);
        }
    }

    async Task<RunResult?> Run(BridgeClient c, string prompt, List<ExtraTool> tools, bool quiet, ForceRun? force, int skip)
    {
        if (Runner == null) return null;
        c.LastTurn = Now;
        c.EngagedUntil = Now + Options.Engage;
        var turn = new BridgeTurn { Client = c, Game = c.Game!, Prompt = prompt, Tools = tools, Quiet = quiet, Force = force, Note = Note(c, skip) };
        try
        {
            return await Runner(turn);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Log("turn failed: " + Errs.Repr(err), c.Game!);
            return null;
        }
    }

    public string Note(BridgeClient c, int skip = 0)
    {
        if (c.Game == null) return "";
        var all = ContextOf(c.Game);
        var lines = all.Take(Math.Max(0, all.Count - skip)).TakeLast(Options.NoteLines).ToList();
        var total = 0;
        var kept = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            total += lines[i].Length;
            if (total > Options.NoteChars && kept.Count > 0) break;
            kept.Insert(0, lines[i]);
        }
        var head = Py.F("connected: %s, an app linked to you through the Cinder API. You can act in it with its tools (they start with %s_). Only do things in it that fit what's going on.", BridgeText.Flat(c.Game, MaxGame), c.Slug);
        return kept.Count == 0 ? head : head + "\nrecent game context:\n" + BridgeText.Fence(kept);
    }

    public string Join(RunContext ctx)
    {
        var now = Now;
        var notes = new List<string>();
        foreach (var c in clients.Where(c => c.Live && c.Game != null && c.EngagedUntil > now))
        {
            ctx.Extra ??= [];
            ctx.Extra.AddRange(ToolsFor(c, null, null));
            notes.Add(Note(c));
        }
        return string.Join("\n\n", notes);
    }

    public List<ExtraTool> ToolsFor(BridgeClient c, IReadOnlyCollection<string>? only, ForceRun? force)
    {
        var game = c.Game!;
        var shown = BridgeText.Flat(game, MaxGame);
        return c.actions.Where(a => only == null || only.Contains(a.Name)).Select(a => new ExtraTool(a.Tool, new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = a.Tool,
                ["description"] = Py.F("In %s: %s", shown, a.Description.Length > 0 ? a.Description : a.Name),
                ["parameters"] = a.Schema.DeepClone(),
            },
        }, (ctx, args) => Act(game, a.Name, args, ctx, force))).ToList();
    }

    async Task<string?> Act(string game, string name, ToolArgs args, RunContext ctx, ForceRun? force)
    {
        var c = ByGame(game);
        if (c == null) return Py.F("error: %s isn't connected anymore", game);
        var action = c.Find(name);
        if (action == null) return Py.F("error: %s doesn't offer %s right now", game, name);
        if (force is { Succeeded: true }) return "you already did what the game asked, stop here";
        c.EngagedUntil = Now + Options.Engage;
        var started = Now;
        if (SchemaCheck.Check(action.Schema, args.Raw) is { } bad)
        {
            if (force != null)
            {
                force.Failed = true;
                force.Error = bad;
            }
            Record(game, name, false, "not sent, bad arguments: " + bad, started);
            return Py.F("error: %s (nothing was sent to the game, fix it and try again)", bad);
        }
        var id = platform.Secrets.TokenUrlSafe(9);
        var waiter = new TaskCompletionSource<(bool Ok, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Pending[id] = waiter;
        var body = new JsonObject { ["id"] = id, ["name"] = name };
        if (action.HasFields) body["data"] = args.Raw.ToJsonString();
        if (force != null) force.Acted = true;
        if (!await SendTo(c, new JsonObject { ["command"] = "action", ["data"] = body }))
        {
            c.Pending.Remove(id);
            return Py.F("error: couldn't reach %s, it disconnected", game);
        }
        var answered = await platform.Clock.WaitDone(waiter.Task, Options.ActionTimeout);
        if (!answered)
        {
            c.Pending.Remove(id);
            if (force != null)
            {
                force.TimedOut = true;
                ctx.Done = true;
            }
            Record(game, name, false, "no answer in time", started);
            return Py.F("error: %s didn't answer within %d seconds, so you don't know if it happened", game, (long)Options.ActionTimeout);
        }
        var (ok, message) = waiter.Task.Result;
        Record(game, name, ok, message, started);
        if (ok)
        {
            if (force != null)
            {
                force.Succeeded = true;
                ctx.Done = true;
            }
            return message.Length > 0 ? Py.F("done. %s says: %s", game, message) : "done";
        }
        if (force != null)
        {
            force.Failed = true;
            force.Error = message;
        }
        return Py.F("error: %s says it didn't work: %s", game, message.Length > 0 ? message : "no reason given");
    }

    void Record(string game, string name, bool ok, string message, double started)
    {
        results.Add(new JsonObject { ["at"] = platform.Clock.Time(), ["game"] = game, ["action"] = name, ["ok"] = ok, ["message"] = message, ["ms"] = (long)Math.Round((Now - started) * 1000) });
        if (results.Count > 30) results.RemoveRange(0, results.Count - 30);
    }

    void Force(BridgeClient c, JsonObject data)
    {
        if (data["action_names"] is not JsonArray list) return;
        var query = BridgeText.Flat(Str(data["query"]), MaxQuery);
        var names = list.Select(Str).Where(n => n != null && c.Find(n) != null).Select(n => n!).Distinct().ToList();
        if (names.Count == 0) return;
        var priority = Str(data["priority"]) is { } p && Priorities.Contains(p) ? p : "low";
        var job = new ForceJob(Lines(Str(data["state"]), MaxState), query, Bool(data["ephemeral_context"]) == true, priority, Bool(data["silent"]) == true, names);
        c.NextForce = job;
        if (c.Forcing) return;
        c.Forcing = true;
        _ = Aio.Spawn(async () =>
        {
            try
            {
                while (c.Live && c.NextForce is { } next)
                {
                    c.NextForce = null;
                    await RunForce(c, next);
                }
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                Log("force failed: " + Errs.Repr(err), c.Game ?? "");
            }
            finally
            {
                c.Forcing = false;
            }
        });
    }

    static string Lines(string? text, int max) =>
        BridgeText.Flat(string.Join(" | ", (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)), max);

    public static double Window(string priority) => priority switch
    {
        "critical" => 0,
        "high" => 10,
        "medium" => 30,
        _ => 120,
    };

    async Task RunForce(BridgeClient c, ForceJob job)
    {
        var began = Now;
        while (Blocked?.Invoke() is { } why)
        {
            if (Now - began > Options.ForceWait || !c.Live || c.NextForce != null)
            {
                Log("force dropped, " + why, c.Game ?? "");
                return;
            }
            await platform.Clock.Sleep(1);
        }
        var window = Window(job.Priority);
        began = Now;
        while (Talking?.Invoke() != null && Now - began < window && c.Live && c.NextForce == null) await platform.Clock.Sleep(0.5);
        var failures = 0;
        var nudged = false;
        var extra = "";
        while (c.Live && c.NextForce == null)
        {
            var run = new ForceRun(job);
            var tools = ToolsFor(c, job.Names, run);
            if (tools.Count == 0) return;
            var lines = new List<string>();
            if (job.State.Length > 0) lines.Add("state: " + job.State);
            if (job.Query.Length > 0) lines.Add("what to do: " + job.Query);
            var prompt = Py.F("(%s is waiting on you and needs you to act now)\n%s\nPick one of the game's tools now: %s.%s", BridgeText.Flat(c.Game, MaxGame), BridgeText.Fence(lines), string.Join(", ", tools.Select(t => t.Name)), extra);
            var result = await Run(c, prompt, tools, job.Silent, run, 0);
            if (run.Succeeded || run.TimedOut || result == null || result.Failed.Length > 0) break;
            if (run.Acted || run.Failed)
            {
                if (++failures > Options.ForceRetries) break;
                extra = "\nYour last try didn't work: " + BridgeText.Flat(run.Error, MaxResult) + ". Try again with a fix.";
                continue;
            }
            if (nudged) break;
            nudged = true;
            extra = "\nYou didn't pick anything last time. You have to call one of those tools now.";
        }
        if (!job.Ephemeral && c.Game != null)
        {
            if (job.State.Length > 0) Remember(c.Game, "state: " + job.State);
            if (job.Query.Length > 0) Remember(c.Game, "asked: " + job.Query);
        }
    }

    async Task Say(BridgeClient c, string text)
    {
        if (!SayOn)
        {
            Log("cinder/say ignored, it's switched off", c.Game ?? "");
            return;
        }
        if (Now - c.LastSay < SayGap) return;
        var line = BridgeText.Flat(text, 300);
        if (line.Length == 0 || Speak == null) return;
        c.LastSay = Now;
        string said;
        try
        {
            said = await Speak(c, line);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            said = Errs.Repr(err);
        }
        Log("cinder/say: " + Py.Head(said, 120), c.Game ?? "");
    }

    public JsonObject Status()
    {
        var now = Now;
        return new JsonObject
        {
            ["on"] = On,
            ["say"] = SayOn,
            ["bind"] = Options.Bind,
            ["port"] = Options.Port,
            ["token"] = Options.Token.Length > 0,
            ["channel"] = Channel == 0 ? null : Channel.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["clients"] = new JsonArray(clients.Select(c => (JsonNode)new JsonObject
            {
                ["game"] = c.Game,
                ["seconds"] = Math.Round(now - c.Since),
                ["engaged"] = c.EngagedUntil > now,
                ["forcing"] = c.Forcing,
                ["actions"] = new JsonArray(c.actions.Select(a => (JsonNode)new JsonObject { ["name"] = a.Name, ["tool"] = a.Tool, ["description"] = a.Description }).ToArray()),
                ["context"] = new JsonArray((c.Game == null ? [] : ContextOf(c.Game).TakeLast(5)).Select(l => (JsonNode)JsonValue.Create(l)).ToArray()),
            }).ToArray()),
            ["results"] = new JsonArray(results.TakeLast(15).Select(r => r.DeepClone()).ToArray()),
            ["events"] = new JsonArray(events.TakeLast(20).Select(e => e.DeepClone()).ToArray()),
        };
    }
}
