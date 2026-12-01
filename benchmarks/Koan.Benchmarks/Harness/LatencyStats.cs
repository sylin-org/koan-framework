using System.Diagnostics;

namespace Koan.Benchmarks.Harness;

/// <summary>Where an allocation figure was read, because the two sources mean different things.</summary>
internal static class AllocationScope
{
    /// <summary><c>GC.GetAllocatedBytesForCurrentThread()</c> around each synchronous operation: only that operation's own allocations.</summary>
    public const string Thread = "thread";

    /// <summary>
    /// <c>GC.GetTotalAllocatedBytes(precise: true)</c> delta across the whole measured loop, divided by the operation count:
    /// asynchronous work hops threads, so this counts every thread in the process (the in-process test server, the
    /// HTTP client, and any background work that ran meanwhile).
    /// </summary>
    public const string Process = "process";
}

/// <summary>The statistics of one measured case. Latencies are milliseconds.</summary>
internal sealed record LatencyStats(
    int Warmup,
    int Samples,
    double? OpsPerSecond,
    double MeanMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MinMs,
    double MaxMs,
    double? AllocatedBytesPerOp,
    string? AllocationScope,
    int? Gen0Collections,
    int? Gen1Collections,
    int? Gen2Collections,
    double MeasuredSeconds)
{
    /// <summary>
    /// Builds the statistics from raw <see cref="Stopwatch"/> tick samples. Percentiles use the nearest-rank method, so
    /// with few samples p95 and p99 are simply the slowest observations.
    /// </summary>
    public static LatencyStats From(
        IterationPlan plan,
        long[] sampleTicks,
        long measuredTicks,
        bool reportThroughput,
        long? allocatedBytes,
        string? allocationScope,
        (int Gen0, int Gen1, int Gen2)? collections)
    {
        if (sampleTicks.Length == 0)
            throw new InvalidOperationException("A measured case needs at least one sample.");

        var sorted = (long[])sampleTicks.Clone();
        Array.Sort(sorted);
        double total = 0;
        foreach (var ticks in sorted) total += ticks;

        var measuredSeconds = measuredTicks / (double)Stopwatch.Frequency;
        return new LatencyStats(
            plan.Warmup,
            sorted.Length,
            reportThroughput && measuredSeconds > 0 ? sorted.Length / measuredSeconds : null,
            ToMilliseconds(total / sorted.Length),
            ToMilliseconds(Percentile(sorted, 50)),
            ToMilliseconds(Percentile(sorted, 95)),
            ToMilliseconds(Percentile(sorted, 99)),
            ToMilliseconds(sorted[0]),
            ToMilliseconds(sorted[^1]),
            allocatedBytes is { } bytes ? bytes / (double)sorted.Length : null,
            allocationScope,
            collections?.Gen0,
            collections?.Gen1,
            collections?.Gen2,
            measuredSeconds);
    }

    private static double Percentile(long[] sorted, int percentile)
    {
        var rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    private static double ToMilliseconds(double ticks) => ticks * 1_000.0 / Stopwatch.Frequency;
}
