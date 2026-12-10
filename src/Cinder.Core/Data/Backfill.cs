using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record BackMsg(long Id, long AuthorId, string AuthorName, string Text, double Ts, bool IsBot);

public sealed record BackChan(long Id, string Name);

public sealed class BackDenied(string why) : Exception(why);

public interface IBackfillSource
{
    Task<IReadOnlyList<BackChan>> Channels();

    Task<IReadOnlyList<BackMsg>> Page(long channelId, long? before, int limit);

    string? Busy() => null;
}

public sealed class Backfill
{
    public const int PageSize = 100;
    public const string WantKey = "backfill:want";
    public const string TotalKey = "backfill:total";
    const string Prefix = "backfill:ch:";
    static readonly double[] Retry = [5, 20, 60];

    readonly Memory memory;
    readonly IBackfillSource source;
    readonly Action<string> log;
    readonly Func<double, CancellationToken, Task> sleep;
    readonly Func<double> clock;
    readonly double pause;
    readonly object gate = new();
    CancellationTokenSource? cts;
    Task? run;
    string state = "idle";
    string reason = "";
    string current = "";
    int total;
    int done;
    int denied;
    long added;
    long pages;
    double started;
    double finished;
    int doneThisRun;
    readonly List<string> errors = [];

    public Backfill(Memory memory, IBackfillSource source, Action<string> log, Func<double, CancellationToken, Task> sleep, Func<double> clock, double pause = 0.25)
    {
        this.memory = memory;
        this.source = source;
        this.log = log;
        this.sleep = sleep;
        this.clock = clock;
        this.pause = pause;
    }

    public bool Running => run is { IsCompleted: false };

    public bool Wanted => memory.GetState(WantKey) == "1";

    public Task? Task => run;

    static (long? Oldest, bool Done) Load(string? raw)
    {
        if (raw == null) return (null, false);
        var parts = raw.Split(',');
        long? oldest = parts.Length > 0 && long.TryParse(parts[0], out var o) && o != 0 ? o : null;
        return (oldest, parts.Length > 1 && parts[1] == "1");
    }

    static string Save(long? oldest, bool done) => (oldest ?? 0) + "," + (done ? "1" : "0");

    public bool Start(bool force = false)
    {
        lock (gate)
        {
            if (Running) return false;
            if (force)
            {
                foreach (var key in memory.StateKeys(Prefix)) memory.Sql.Exec("DELETE FROM gate_state WHERE key=?", key);
            }
            memory.SetState(WantKey, "1");
            cts = new CancellationTokenSource();
            var token = cts.Token;
            state = "running";
            reason = "";
            current = "";
            added = 0;
            pages = 0;
            done = 0;
            doneThisRun = 0;
            denied = 0;
            total = 0;
            errors.Clear();
            started = clock();
            finished = 0;
            run = Task.Run(() => Work(token));
            return true;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (!Running) return;
            memory.SetState(WantKey, "0");
            state = "stopping";
            cts?.Cancel();
        }
    }

    async Task Work(CancellationToken ct)
    {
        try
        {
            memory.Sql.Script("CREATE INDEX IF NOT EXISTS messages_message_id ON messages(message_id)");
            var channels = await source.Channels();
            total = channels.Count;
            log(Py.F("backfill: starting, %d channels", total));
            var failedInRow = 0;
            foreach (var chan in channels)
            {
                ct.ThrowIfCancellationRequested();
                var (oldest, finishedBefore) = Load(memory.GetState(Prefix + chan.Id));
                if (finishedBefore)
                {
                    done++;
                    continue;
                }
                current = chan.Name;
                var outcome = await Channel(chan, oldest, ct);
                if (outcome == "failed")
                {
                    failedInRow++;
                    if (failedInRow >= 4) throw new BackStop("repeated errors, last: " + errors.LastOrDefault());
                    continue;
                }
                failedInRow = 0;
                if (outcome == "denied") denied++;
                done++;
                doneThisRun++;
            }
            Finish("done", "");
            memory.SetState(WantKey, "0");
            log(Py.F("backfill: finished, %d messages added", added));
        }
        catch (OperationCanceledException)
        {
            Finish("stopped", "stopped by owner");
            log("backfill: stopped by owner");
        }
        catch (BackStop err)
        {
            memory.SetState(WantKey, "0");
            Finish("stopped", err.Message);
            log("backfill: stopped: " + err.Message);
        }
        catch (Exception err)
        {
            Finish("stopped", Describe(err));
            log("backfill: stopped: " + Describe(err));
        }
    }

    sealed class BackStop(string why) : Exception(why);

    void Finish(string to, string why)
    {
        state = to;
        reason = why;
        current = "";
        finished = clock();
    }

    static string Describe(Exception err) => err.GetType().Name + ": " + Py.Head(err.Message, 120);

    async Task<string> Channel(BackChan chan, long? oldest, CancellationToken ct)
    {
        var key = Prefix + chan.Id;
        var before = oldest;
        var count = 0;
        var pageNo = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            while (source.Busy() is { } why)
            {
                state = "paused: " + why;
                await sleep(5, ct);
                ct.ThrowIfCancellationRequested();
            }
            state = "running";
            IReadOnlyList<BackMsg>? page = null;
            for (var attempt = 0; page == null; attempt++)
            {
                try
                {
                    page = await source.Page(chan.Id, before, PageSize);
                }
                catch (BackDenied)
                {
                    memory.SetState(key, Save(before, true));
                    log(Py.F("backfill: #%s skipped, no access", chan.Name));
                    return "denied";
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    if (attempt >= Retry.Length)
                    {
                        Note("#" + chan.Name + ": " + Describe(err));
                        return "failed";
                    }
                    await sleep(Retry[attempt], ct);
                }
            }
            if (page.Count == 0)
            {
                memory.SetState(key, Save(before, true));
                log(Py.F("backfill: #%s done, %d messages", chan.Name, count));
                return "ok";
            }
            var keep = page.Where(m => Py.Strip(m.Text).Length > 0).ToList();
            var low = page.Min(m => m.Id);
            var n = memory.BackfillPage(chan.Id, keep, key, Save(low, false));
            before = low;
            count += n;
            added += n;
            pages++;
            pageNo++;
            if (n > 0) memory.SetState(TotalKey, Py.Int(memory.GetState(TotalKey) ?? "0") + n);
            if (pageNo % 5 == 0) log(Py.F("backfill: #%s %d messages", chan.Name, count));
            await sleep(pause, ct);
        }
    }

    void Note(string text)
    {
        lock (errors)
        {
            errors.Add(text);
            if (errors.Count > 10) errors.RemoveAt(0);
        }
        log("backfill: error " + text);
    }

    public JsonObject Status()
    {
        var now = finished > 0 ? finished : clock();
        var elapsed = Math.Max(0, now - started);
        var left = total - done;
        double? eta = Running && doneThisRun > 0 && left > 0 ? Math.Round(elapsed / doneThisRun * left) : null;
        string[] errs;
        lock (errors) errs = errors.ToArray();
        return new JsonObject
        {
            ["state"] = state,
            ["running"] = Running,
            ["reason"] = reason,
            ["wanted"] = Wanted,
            ["channels_total"] = total,
            ["channels_done"] = done,
            ["channels_denied"] = denied,
            ["current"] = current,
            ["messages_added"] = added,
            ["messages_total"] = Py.Int(memory.GetState(TotalKey) ?? "0"),
            ["pages"] = pages,
            ["elapsed"] = Math.Round(elapsed),
            ["eta_seconds"] = eta,
            ["errors"] = new JsonArray(errs.Select(e => (JsonNode)e).ToArray()),
        };
    }

    public async Task Resume(double delay = 60)
    {
        if (!Wanted || Running) return;
        await sleep(delay, CancellationToken.None);
        if (Wanted && !Running) Start();
    }
}
