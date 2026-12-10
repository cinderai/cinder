using Cinder.Core;

namespace Cinder.Fakes;

public sealed class VirtualLoop : SynchronizationContext
{
    readonly Queue<(SendOrPostCallback Cb, object? State)> queue = new();

    public VirtualLoop(VirtualClock clock)
    {
        Clock = clock;
        clock.Loop = this;
    }

    public VirtualClock Clock { get; }

    public bool KeepPending { get; set; }

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (queue) queue.Enqueue((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    public override SynchronizationContext CreateCopy() => this;

    bool Step()
    {
        (SendOrPostCallback Cb, object? State) item;
        lock (queue)
        {
            if (queue.Count == 0) return false;
            item = queue.Dequeue();
        }
        item.Cb(item.State);
        return true;
    }

    public void Drain()
    {
        var prev = Current;
        SetSynchronizationContext(this);
        try
        {
            while (Step())
            {
            }
        }
        finally
        {
            SetSynchronizationContext(prev);
        }
    }

    public T Run<T>(Func<Task<T>> main, double maxSeconds = 86400)
    {
        var prev = Current;
        SetSynchronizationContext(this);
        try
        {
            var task = main();
            var limit = Clock.Elapsed + maxSeconds;
            while (!task.IsCompleted)
            {
                if (Step()) continue;
                if (!Clock.AdvanceToNext(limit)) throw new InvalidOperationException("virtual loop is stuck: nothing to run and no timers left");
            }
            if (!KeepPending)
            {
                while (Step())
                {
                }
            }
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(prev);
        }
    }

    public void Run(Func<Task> main, double maxSeconds = 86400) => Run(async () =>
    {
        await main();
        return true;
    }, maxSeconds);
}

public sealed class VirtualClock : IClock
{
    readonly SortedSet<(double When, long Seq, TaskCompletionSource<bool> Tcs)> timers = new(Comparer<(double When, long Seq, TaskCompletionSource<bool> Tcs)>.Create((a, b) => a.When != b.When ? a.When.CompareTo(b.When) : a.Seq.CompareTo(b.Seq)));
    long seq;

    public VirtualClock(double start = 1767225600.0, double mono = 1000.0)
    {
        Start = start;
        Mono = mono;
        M = mono;
    }

    public double Start { get; }
    public double Mono { get; }
    public double M { get; private set; }
    public double Elapsed => M - Mono;
    public VirtualLoop? Loop { get; set; }

    public double Time() => Start + (M - Mono);

    public double Monotonic() => M;

    public void Advance(double seconds)
    {
        var target = M + seconds;
        while (timers.Count > 0 && timers.Min.When <= target) Fire(timers.Min);
        if (target > M) M = target;
    }

    void Fire((double When, long Seq, TaskCompletionSource<bool> Tcs) t)
    {
        timers.Remove(t);
        if (t.When > M) M = t.When;
        t.Tcs.TrySetResult(true);
    }

    public bool AdvanceToNext(double limit)
    {
        if (timers.Count == 0 || timers.Min.When - Mono > limit) return false;
        Fire(timers.Min);
        return true;
    }

    public Task Sleep(double seconds, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (seconds <= 0)
        {
            (Loop ?? (SynchronizationContext.Current ?? new SynchronizationContext())).Post(_ => tcs.TrySetResult(true), null);
            return tcs.Task;
        }
        var entry = (M + seconds, ++seq, tcs);
        timers.Add(entry);
        if (ct.CanBeCanceled)
            ct.Register(() =>
            {
                timers.Remove(entry);
                tcs.TrySetCanceled(ct);
            });
        return tcs.Task;
    }

    static Task<Task> First(Task a, Task b)
    {
        var tcs = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var on = SynchronizationContext.Current != null ? TaskScheduler.FromCurrentSynchronizationContext() : TaskScheduler.Default;
        a.ContinueWith(t => tcs.TrySetResult(t), CancellationToken.None, TaskContinuationOptions.None, on);
        b.ContinueWith(t => tcs.TrySetResult(t), CancellationToken.None, TaskContinuationOptions.None, on);
        return tcs.Task;
    }

    public async Task<T> WaitFor<T>(Func<CancellationToken, Task<T>> work, double seconds, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var task = work(cts.Token);
        if (task.IsCompleted) return await task;
        using var timerCts = new CancellationTokenSource();
        var timer = Sleep(Math.Max(0, seconds), timerCts.Token);
        var first = await First(task, timer);
        if (first == task)
        {
            timerCts.Cancel();
            return await task;
        }
        cts.Cancel();
        try
        {
            await task;
        }
        catch
        {
        }
        throw new PyTimeoutError();
    }

    public async Task WaitFor(Func<CancellationToken, Task> work, double seconds, CancellationToken ct = default) =>
        await WaitFor(async t =>
        {
            await work(t);
            return true;
        }, seconds, ct);

    public async Task<bool> WaitDone(Task task, double seconds, CancellationToken ct = default)
    {
        if (task.IsCompleted) return true;
        using var timerCts = new CancellationTokenSource();
        var timer = Sleep(Math.Max(0, seconds), timerCts.Token);
        var first = await First(task, timer);
        if (first == task) timerCts.Cancel();
        return first == task;
    }
}
