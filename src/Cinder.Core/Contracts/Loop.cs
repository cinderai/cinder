using System.Collections.Concurrent;

namespace Cinder.Core;

public class EventLoop : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback Cb, object? State)> queue = new();
    int thread = -1;

    public static EventLoop? Running => SynchronizationContext.Current as EventLoop;

    public bool OnLoop => Environment.CurrentManagedThreadId == thread;

    public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (OnLoop)
        {
            d(state);
            return;
        }
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        Post(_ =>
        {
            try { d(state); }
            catch (Exception e) { error = e; }
            finally { done.Set(); }
        }, null);
        done.Wait();
        if (error != null) throw error;
    }

    public override SynchronizationContext CreateCopy() => this;

    public Task<T> Invoke<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { tcs.SetResult(await work()); }
            catch (Exception e) { tcs.SetException(e); }
        }, null);
        return tcs.Task;
    }

    public Task Invoke(Func<Task> work) => Invoke(async () =>
    {
        await work();
        return true;
    });

    public void Run(Func<Task> main)
    {
        var prev = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(this);
        thread = Environment.CurrentManagedThreadId;
        try
        {
            var task = main();
            _ = task.ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (cb, state) in queue.GetConsumingEnumerable()) cb(state);
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }
    }
}

public sealed class AsyncLock
{
    readonly Queue<TaskCompletionSource<bool>> waiters = new();

    public bool Locked { get; private set; }

    public Task Acquire()
    {
        if (!Locked && waiters.Count == 0)
        {
            Locked = true;
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiters.Enqueue(tcs);
        return tcs.Task;
    }

    public void Release()
    {
        if (waiters.Count > 0)
        {
            waiters.Dequeue().SetResult(true);
            return;
        }
        Locked = false;
    }

    public async Task<IDisposable> Hold()
    {
        await Acquire();
        return new Releaser(this);
    }

    sealed class Releaser(AsyncLock owner) : IDisposable
    {
        bool done;

        public void Dispose()
        {
            if (done) return;
            done = true;
            owner.Release();
        }
    }
}

public static class Aio
{
    public static async Task<T> Spawn<T>(Func<Task<T>> work)
    {
        await Task.Yield();
        return await work();
    }

    public static async Task Spawn(Func<Task> work)
    {
        await Task.Yield();
        await work();
    }

    public static async Task Yield() => await Task.Yield();
}
