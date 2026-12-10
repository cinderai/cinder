namespace Cinder.Core;

public enum Prio { Low = 0, Normal = 1, High = 2 }

public sealed record VisionOut(string Text, double LatencyS, double FrameTs);

public sealed record VisionHealth(double P50Ms, double P95Ms, long Done, long Superseded, long StaleDropped, long Failed, int Waiting, bool Busy);

public sealed class VisionQueue(Func<byte[], string, CancellationToken, Task<string>> run, IClock clock)
{
    sealed class Job
    {
        public required byte[] Jpeg { get; init; }
        public required string Before { get; init; }
        public required string Key { get; init; }
        public required Prio Prio { get; init; }
        public required double FrameTs { get; init; }
        public required double MaxAge { get; init; }
        public required long Seq { get; init; }
        public TaskCompletionSource<VisionOut?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly object gate = new();
    readonly List<Job> waiting = [];
    readonly List<double> latencies = [];
    Job? current;
    CancellationTokenSource? currentCts;
    bool pumping;
    long seq;
    long done;
    long superseded;
    long stale;
    long failed;

    public string LastError { get; private set; } = "";

    public Task<VisionOut?> Submit(byte[] jpeg, string before, string key, Prio prio, double frameTs, double maxAgeS)
    {
        var job = new Job { Jpeg = jpeg, Before = before, Key = key, Prio = prio, FrameTs = frameTs, MaxAge = maxAgeS, Seq = Interlocked.Increment(ref seq) };
        lock (gate)
        {
            foreach (var old in waiting.Where(j => j.Key == key).ToList())
            {
                waiting.Remove(old);
                superseded++;
                old.Done.TrySetResult(null);
            }
            if (current != null && current.Key == key && prio >= current.Prio)
            {
                superseded++;
                currentCts?.Cancel();
            }
            waiting.Add(job);
            if (!pumping)
            {
                pumping = true;
                _ = Task.Run(Pump);
            }
        }
        return job.Done.Task;
    }

    Job? Take()
    {
        lock (gate)
        {
            var now = clock.Monotonic();
            foreach (var j in waiting.Where(j => now - j.FrameTs > j.MaxAge).ToList())
            {
                waiting.Remove(j);
                stale++;
                j.Done.TrySetResult(null);
            }
            var best = waiting.OrderByDescending(j => j.Prio).ThenByDescending(j => j.Seq).FirstOrDefault();
            if (best == null)
            {
                pumping = false;
                current = null;
                return null;
            }
            waiting.Remove(best);
            current = best;
            currentCts = new CancellationTokenSource();
            return best;
        }
    }

    async Task Pump()
    {
        while (Take() is { } job)
        {
            var t0 = clock.Monotonic();
            CancellationTokenSource cts;
            lock (gate) cts = currentCts!;
            try
            {
                var text = await run(job.Jpeg, job.Before, cts.Token);
                var took = clock.Monotonic() - t0;
                lock (gate)
                {
                    done++;
                    latencies.Add(took * 1000);
                    if (latencies.Count > 60) latencies.RemoveAt(0);
                }
                job.Done.TrySetResult(cts.IsCancellationRequested ? null : new VisionOut(text, took, job.FrameTs));
            }
            catch (OperationCanceledException)
            {
                job.Done.TrySetResult(null);
            }
            catch (Exception err)
            {
                lock (gate)
                {
                    failed++;
                    LastError = err is PyError p ? p.PyStr : err.Message;
                }
                job.Done.TrySetResult(null);
            }
            finally
            {
                cts.Dispose();
            }
        }
    }

    static double Pct(List<double> v, double p)
    {
        if (v.Count == 0) return 0;
        var s = v.OrderBy(x => x).ToList();
        return s[Math.Clamp((int)Math.Ceiling(p * s.Count) - 1, 0, s.Count - 1)];
    }

    public VisionHealth Health()
    {
        lock (gate) return new VisionHealth(Math.Round(Pct(latencies, 0.5)), Math.Round(Pct(latencies, 0.95)), done, superseded, stale, failed, waiting.Count, current != null);
    }
}
