using System.Text.Json.Nodes;
using Cinder.Core;
using static Cinder.Tests.DashKit;

namespace Cinder.Tests;

[Collection("core")]
public class BackfillTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    sealed class Source : IBackfillSource
    {
        public List<BackChan> Chans = [];
        public Dictionary<long, List<BackMsg>> Data = new();
        public HashSet<long> Denied = [];
        public List<(long Channel, long? Before)> Calls = [];
        public Func<string?> BusyNow = () => null;
        public Func<long, Exception?>? Fail;
        public Action? OnPage;

        public Task<IReadOnlyList<BackChan>> Channels() => Task.FromResult<IReadOnlyList<BackChan>>(Chans);

        public Task<IReadOnlyList<BackMsg>> Page(long channelId, long? before, int limit)
        {
            Calls.Add((channelId, before));
            OnPage?.Invoke();
            if (Denied.Contains(channelId)) throw new BackDenied("403");
            if (Fail?.Invoke(channelId) is { } err) throw err;
            var rows = Data.GetValueOrDefault(channelId) ?? [];
            IReadOnlyList<BackMsg> page = rows.Where(m => before == null || m.Id < before).OrderByDescending(m => m.Id).Take(limit).ToList();
            return Task.FromResult(page);
        }

        public string? Busy() => BusyNow();
    }

    static List<BackMsg> Make(long first, int n, long author = 7, bool bot = false, string text = "hello") =>
        Enumerable.Range(0, n).Select(i => new BackMsg(first + i, author, "ann", text + i, 1000.0 + i, bot)).ToList();

    Backfill Job(Source s, List<string>? log = null) =>
        new(memory, s, t => log?.Add(t), (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, () => 5000, pause: 0);

    static async Task Finish(Backfill job)
    {
        await job.Task!;
    }

    long Count() => Py.Int(memory.Sql.Scalar("SELECT COUNT(*) FROM messages"));

    [Fact]
    public async Task Pages_back_to_the_beginning_and_marks_done()
    {
        var s = new Source { Chans = [new(1, "general")] };
        s.Data[1] = Make(10, 250);
        var log = new List<string>();
        var job = Job(s, log);
        Assert.True(job.Start());
        await Finish(job);
        Assert.Equal(250, Count());
        var st = job.Status();
        Assert.Equal("done", (string)st["state"]!);
        Assert.Equal(1, (int)st["channels_done"]!);
        Assert.Equal(250, (long)st["messages_added"]!);
        Assert.Equal(new long?[] { null, 160, 60, 10 }, s.Calls.Select(c => c.Before).Take(4).ToArray());
        Assert.DoesNotContain(log, l => l.Contains("hello"));
    }

    [Fact]
    public async Task Skips_empty_text_and_keeps_original_ts_and_bot_flag()
    {
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = [new(5, 7, "ann", "hi", 123.5, false), new(6, 7, "ann", "  ", 124, false), new(7, 99, "cinder", "yo", 125, true)];
        var job = Job(s);
        job.Start();
        await Finish(job);
        var rows = memory.Sql.Rows("SELECT * FROM messages ORDER BY ts");
        Assert.Equal(2, rows.Count);
        Assert.Equal(123.5, Py.Float(rows[0].Get("ts")));
        Assert.Equal(5, rows[0].Long("message_id"));
        Assert.False(rows[0].Bool("is_bot"));
        Assert.True(rows[1].Bool("is_bot"));
    }

    [Fact]
    public async Task Dedupes_against_live_rows_and_reruns()
    {
        memory.LogMessage(1, 7, "ann", "live one", messageId: 12, ts: 1002);
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 5);
        var job = Job(s);
        job.Start();
        await Finish(job);
        Assert.Equal(5, Count());
        job.Start(force: true);
        await Finish(job);
        Assert.Equal(5, Count());
        Assert.Equal(0, (long)job.Status()["messages_added"]!);
    }

    [Fact]
    public async Task Resumes_from_saved_progress_and_skips_finished_channels()
    {
        var s = new Source { Chans = [new(1, "a"), new(2, "b")] };
        s.Data[1] = Make(10, 250);
        s.Data[2] = Make(1000, 5);
        var job = Job(s);
        var pages = 0;
        s.OnPage = () =>
        {
            if (++pages == 2) job.Stop();
        };
        job.Start();
        await Finish(job);
        Assert.StartsWith("stopped", (string)job.Status()["state"]!);
        var half = Count();
        Assert.InRange(half, 100, 249);
        var second = Job(s);
        s.Calls.Clear();
        s.OnPage = null;
        second.Start();
        await Finish(second);
        Assert.Equal(255, Count());
        Assert.NotNull(s.Calls[0].Before);
        var third = Job(s);
        s.Calls.Clear();
        third.Start();
        await Finish(third);
        Assert.Empty(s.Calls);
        Assert.Equal(255, Count());
    }

    [Fact]
    public async Task Backfilled_rows_do_not_touch_activity_or_new_message_counts()
    {
        memory.Usage.Add(Use.Msgs, 3);
        var before = memory.Sql.Rows("SELECT * FROM activity_hours").Count;
        var sum = Py.Int(memory.Sql.Scalar("SELECT SUM(msgs) FROM activity_hours"));
        memory.Sql.Exec("INSERT INTO consent(user_id, opted_in, ts) VALUES (7, 1, 0)");
        memory.LogMessage(1, 7, "ann", "live", messageId: 500, ts: 2000);
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 40);
        var job = Job(s);
        job.Start();
        await Finish(job);
        Assert.Equal(before, memory.Sql.Rows("SELECT * FROM activity_hours").Count);
        Assert.Equal(sum, Py.Int(memory.Sql.Scalar("SELECT SUM(msgs) FROM activity_hours")));
        var (_, since) = TrainGate.EnoughNew(memory, 1500, 1);
        Assert.Equal(1, since);
        var (_, all) = TrainGate.EnoughNew(memory, 0, 1);
        Assert.Equal(41, all);
        Assert.Equal(1, Py.Int(memory.Sql.Scalar("SELECT COUNT(*) FROM messages WHERE id > 0")));
        var ordered = memory.AllMessages();
        Assert.Equal(1000.0, Py.Float(ordered[0].Get("ts")));
        Assert.Equal(2000.0, Py.Float(ordered[^1].Get("ts")));
    }

    [Fact]
    public async Task Consent_is_not_checked_at_insert()
    {
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 3, author: 4242);
        var job = Job(s);
        job.Start();
        await Finish(job);
        Assert.Equal(3, Count());
        Assert.Empty(memory.OptedInIds());
    }

    [Fact]
    public async Task Denied_channel_is_skipped_and_the_rest_continue()
    {
        var s = new Source { Chans = [new(1, "secret"), new(2, "open")] };
        s.Denied.Add(1);
        s.Data[2] = Make(10, 3);
        var job = Job(s);
        job.Start();
        await Finish(job);
        var st = job.Status();
        Assert.Equal("done", (string)st["state"]!);
        Assert.Equal(1, (int)st["channels_denied"]!);
        Assert.Equal(3, Count());
    }

    [Fact]
    public async Task Stop_control_ends_with_a_reason_and_clears_want()
    {
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 500);
        var job = Job(s);
        s.OnPage = job.Stop;
        job.Start();
        await Finish(job);
        var st = job.Status();
        Assert.Equal("stopped", (string)st["state"]!);
        Assert.Equal("stopped by owner", (string)st["reason"]!);
        Assert.False(job.Wanted);
    }

    [Fact]
    public async Task Repeated_errors_stop_with_a_reason()
    {
        var s = new Source { Chans = [new(1, "a"), new(2, "b"), new(3, "c"), new(4, "d"), new(5, "e")] };
        s.Fail = _ => new InvalidOperationException("boom");
        var job = Job(s);
        job.Start();
        await Finish(job);
        var st = job.Status();
        Assert.Equal("stopped", (string)st["state"]!);
        Assert.Contains("repeated errors", (string)st["reason"]!);
        Assert.NotEmpty((JsonArray)st["errors"]!);
    }

    [Fact]
    public async Task Waits_while_busy()
    {
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 3);
        var busy = 2;
        s.BusyNow = () => busy-- > 0 ? "voice call active" : null;
        var job = Job(s);
        job.Start();
        await Finish(job);
        Assert.Equal(3, Count());
    }

    [Fact]
    public async Task Dashboard_routes_need_csrf_and_drive_the_job()
    {
        var s = new Source { Chans = [new(1, "a")] };
        s.Data[1] = Make(10, 3);
        var job = Job(s);
        var bot = Bot(memory);
        bot.Backfill = job;
        var dash = Dash(memory, bot: bot);
        var seen = Go(dash, async c =>
        {
            var o = new List<object>();
            o.Add((await c.Post("/cinder/api/backfill", new Row { ["action"] = "start" }, Ask)).Status);
            o.Add((await c.Get("/cinder/api/backfill", K)).Status);
            o.Add((await Post(c, dash, "/cinder/api/backfill", new Row { ["action"] = "nope" })).Status);
            o.Add((await Post(c, dash, "/cinder/api/backfill", new Row { ["action"] = "start" })).Status);
            await job.Task!;
            var st = await c.Get("/cinder/api/backfill", K);
            o.Add(st.Status);
            o.Add(((JsonObject)J(Py.DecodeUtf8Replace(st.Body))!)["state"]!.ToString());
            return o;
        });
        Assert.Equal([403, 200, 400, 200, 200, "done"], seen);
        Assert.Equal(3, Count());
    }
}
