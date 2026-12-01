using System.Diagnostics;

namespace Koan.Benchmarks.Harness;

/// <summary>
/// The stopwatch loop. Each operation receives its iteration index (warmups first, then measured ones) so a case can
/// rotate deterministically through its inputs. Nothing here reads wall-clock time; latency is
/// <see cref="Stopwatch.GetTimestamp"/> around each operation.
/// </summary>
internal static class Measurement
{
    /// <summary>Asynchronous operations: allocation is the process-wide delta (see <see cref="AllocationScope.Process"/>).</summary>
    public static async Task<LatencyStats> Run(IterationPlan plan, Func<int, ValueTask> operation, CancellationToken ct)
    {
        for (var i = 0; i < plan.Warmup; i++)
        {
            ct.ThrowIfCancellationRequested();
            await operation(i).ConfigureAwait(false);
        }

        Settle();
        var samples = new long[plan.Measured];
        var collectionsBefore = Collections();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < plan.Measured; i++)
        {
            ct.ThrowIfCancellationRequested();
            var before = Stopwatch.GetTimestamp();
            await operation(plan.Warmup + i).ConfigureAwait(false);
            samples[i] = Stopwatch.GetTimestamp() - before;
        }

        var measured = Stopwatch.GetTimestamp() - started;
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        return LatencyStats.From(plan, samples, measured, reportThroughput: true, allocated, AllocationScope.Process,
            Delta(collectionsBefore, Collections()));
    }

    /// <summary>Synchronous operations: allocation is the calling thread's own (see <see cref="AllocationScope.Thread"/>).</summary>
    public static LatencyStats RunSync(IterationPlan plan, Action<int> operation, CancellationToken ct)
    {
        for (var i = 0; i < plan.Warmup; i++)
        {
            ct.ThrowIfCancellationRequested();
            operation(i);
        }

        Settle();
        var samples = new long[plan.Measured];
        long allocated = 0;
        var collectionsBefore = Collections();
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < plan.Measured; i++)
        {
            ct.ThrowIfCancellationRequested();
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var before = Stopwatch.GetTimestamp();
            operation(plan.Warmup + i);
            samples[i] = Stopwatch.GetTimestamp() - before;
            allocated += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        }

        var measured = Stopwatch.GetTimestamp() - started;
        return LatencyStats.From(plan, samples, measured, reportThroughput: true, allocated, AllocationScope.Thread,
            Delta(collectionsBefore, Collections()));
    }

    /// <summary>
    /// Operations that time themselves (a process launch measures launch-to-first-200, not the cleanup after it).
    /// Each returns its own <see cref="Stopwatch"/> tick count; there is no meaningful throughput or in-process allocation.
    /// </summary>
    public static async Task<LatencyStats> RunTimed(IterationPlan plan, Func<int, Task<long>> operation, CancellationToken ct)
    {
        for (var i = 0; i < plan.Warmup; i++)
        {
            ct.ThrowIfCancellationRequested();
            await operation(i).ConfigureAwait(false);
        }

        var samples = new long[plan.Measured];
        long measured = 0;
        for (var i = 0; i < plan.Measured; i++)
        {
            ct.ThrowIfCancellationRequested();
            samples[i] = await operation(plan.Warmup + i).ConfigureAwait(false);
            measured += samples[i];
        }

        return LatencyStats.From(plan, samples, measured, reportThroughput: false, allocatedBytes: null,
            allocationScope: null, collections: null);
    }

    /// <summary>Starts every measured loop from a collected heap so one case does not pay for the previous one's garbage.</summary>
    private static void Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static (int Gen0, int Gen1, int Gen2) Collections()
        => (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

    private static (int Gen0, int Gen1, int Gen2) Delta((int Gen0, int Gen1, int Gen2) before, (int Gen0, int Gen1, int Gen2) after)
        => (after.Gen0 - before.Gen0, after.Gen1 - before.Gen1, after.Gen2 - before.Gen2);
}
