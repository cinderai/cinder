using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class SimRun
{
    public string Id { get; init; } = "";
    public string Text { get; init; } = "";
    public string Mode { get; init; } = "dm";
    public long Channel { get; init; }
    public long After { get; init; }
    public double Started { get; init; }
    public double? Ended { get; set; }
    public string Result { get; set; } = "";
    public string Error { get; set; } = "";
    public bool Done { get; set; }
    public List<Row> Calls { get; } = new();
}

public partial class Dash
{
    public const int SimKeep = 20;
    public const int SimPerMinute = 12;
    public const int SimMaxText = 1000;
    public const double SimMaxWait = 300;
    public static readonly AsyncLocal<SimRun?> SimNow = new();
    static readonly ConditionalWeakTable<IToolbox, object> simHooked = new();
    readonly List<SimRun> simRuns = new();
    readonly List<double> simHits = new();
    readonly object simLock = new();

    void SimHook(IToolbox tools)
    {
        if (simHooked.TryGetValue(tools, out _)) return;
        simHooked.Add(tools, new object());
        var outer = tools.Around;
        tools.Around = async (name, args, ctx, inner) =>
        {
            var run = SimNow.Value;
            var start = Platform.Clock.Monotonic();
            var output = outer != null ? await outer(name, args, ctx, inner) : await inner();
            if (run != null)
            {
                var red = Board.Redact;
                lock (simLock)
                    run.Calls.Add(new Row
                    {
                        ["name"] = name,
                        ["args"] = Py.Head(red.Invoke(args?.ToJsonString() ?? "{}"), 200),
                        ["result"] = Py.Head(red.Invoke(output), 200),
                        ["failed"] = output.StartsWith("error:", StringComparison.Ordinal),
                        ["ms"] = (long)Math.Floor((Platform.Clock.Monotonic() - start) * 1000),
                    });
            }
            return output;
        };
    }

    async Task<long> SimChannel(string mode)
    {
        var owner = Config.OwnerId;
        if (owner == 0) throw new Fail(503, "no owner id is set");
        long found = 0;
        if (Client.Surface is { } surface)
        {
            try
            {
                found = await surface.OpenDm(owner);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                Platform.Out.Print("sim: opening the dm failed: " + WebMod.Repr(err));
            }
        }
        if (found == 0)
        {
            var row = Memory.Sql.Row("SELECT channel_id FROM messages WHERE author_id=? AND channel_id IN (" + Db.DmChannels + ") ORDER BY ts DESC, id DESC LIMIT 1", owner);
            if (row != null) found = row.Long("channel_id");
        }
        if (found == 0) throw new Fail(503, "can't find the owner's dm channel");
        return found;
    }

    JsonObject SimView(SimRun run)
    {
        List<string> replies;
        JsonArray calls;
        lock (simLock)
        {
            replies = Memory.Sql.Rows("SELECT text FROM messages WHERE channel_id=? AND is_bot=1 AND id>? ORDER BY id", run.Channel, run.After).Select(r => Py.Str(r.Get("text"))).ToList();
            calls = new JsonArray(run.Calls.Select(c => (JsonNode?)PyJson.FromPlain(c)).ToArray());
        }
        var end = run.Ended ?? Platform.Clock.Monotonic();
        return new JsonObject
        {
            ["id"] = run.Id,
            ["mode"] = run.Mode,
            ["text"] = run.Text,
            ["done"] = run.Done,
            ["elapsed"] = Math.Round(end - run.Started, 1),
            ["result"] = run.Result,
            ["error"] = run.Error,
            ["replies"] = new JsonArray(replies.Select(r => (JsonNode?)JsonValue.Create(Board.Redact.Invoke(r))).ToArray()),
            ["tools"] = calls,
        };
    }

    public async Task<Reply> SimPost(Req req)
    {
        var data = Body(req);
        var text = Py.Strip(Get(data, "text") as string ?? "");
        if (text.Length == 0) throw new Fail(400, "text is empty");
        if (Py.Len(text) > SimMaxText) throw new Fail(400, Py.F("text is over %d chars", SimMaxText));
        var mode = Get(data, "mode", "dm") as string ?? "";
        if (mode is not ("dm" or "voice")) throw new Fail(400, "mode is dm or voice");
        double wait = 90;
        if (data.ContainsKey("wait"))
        {
            try
            {
                wait = Py.Float(Get(data, "wait"));
            }
            catch (PyError)
            {
                throw new Fail(400, "wait must be a number");
            }
        }
        wait = Math.Clamp(double.IsFinite(wait) ? wait : 90, 0, SimMaxWait);
        var core = Core ?? throw new Fail(503, "her brain isn't wired up");
        lock (simLock)
        {
            var now = Platform.Clock.Monotonic();
            simHits.RemoveAll(t => now - t >= 60);
            if (simHits.Count >= SimPerMinute) throw new Fail(429, "slow down, 12 sims a minute at most");
            simHits.Add(now);
        }
        var channel = await SimChannel(mode);
        var owner = Config.OwnerId;
        var voice = mode == "voice";
        var incoming = new Incoming(
            Id: 0,
            ChannelId: channel,
            GuildId: voice ? Config.AllowedGuildId : 0,
            AuthorId: owner,
            AuthorName: "ned",
            Text: text,
            Mentioned: true,
            ViaVoice: voice,
            Dm: !voice,
            Called: voice && Voice?.Connected == true);
        var after = Memory.Sql.Row("SELECT COALESCE(MAX(id),0) AS m FROM messages")?.Long("m") ?? 0;
        var run = new SimRun
        {
            Id = Platform.Secrets.TokenUrlSafe(6),
            Text = text,
            Mode = mode,
            Channel = channel,
            After = after,
            Started = Platform.Clock.Monotonic(),
        };
        lock (simLock)
        {
            simRuns.Add(run);
            while (simRuns.Count > SimKeep) simRuns.RemoveAt(0);
        }
        if (Tools != null) SimHook(Tools);
        Platform.Out.Print("sim: " + text);
        var task = Task.Run(async () =>
        {
            SimNow.Value = run;
            try
            {
                run.Result = await core.OnMessage(incoming);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                run.Error = Py.Head(Board.Redact.Invoke(err is PyError p ? p.PyStr : err.Message), 200);
                Platform.Out.Print("sim: failed: " + WebMod.Repr(err));
            }
            finally
            {
                run.Ended = Platform.Clock.Monotonic();
                run.Done = true;
            }
        });
        using var cut = new CancellationTokenSource();
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(wait), cut.Token));
        cut.Cancel();
        return Answer(SimView(run));
    }

    public Task<Reply> SimGet(Req req)
    {
        var id = req.Query.TryGetValue("id", out var q) ? q : "";
        if (id.Length == 0)
        {
            lock (simLock)
                return Task.FromResult(Answer(new JsonObject { ["runs"] = new JsonArray(simRuns.Select(r => (JsonNode?)new JsonObject { ["id"] = r.Id, ["mode"] = r.Mode, ["text"] = r.Text, ["done"] = r.Done }).ToArray()) }));
        }
        SimRun? run;
        lock (simLock) run = simRuns.FirstOrDefault(r => r.Id == id);
        if (run == null) throw new Fail(404, "no such sim run");
        return Task.FromResult(Answer(SimView(run)));
    }
}
