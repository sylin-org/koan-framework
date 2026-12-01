namespace Koan.Benchmarks.Harness;

/// <summary>How many unmeasured warmup operations precede how many measured ones.</summary>
internal readonly record struct IterationPlan(int Warmup, int Measured)
{
    public static IterationPlan For(BenchmarkMode mode, IterationPlan smoke, IterationPlan full)
        => mode == BenchmarkMode.Full ? full : smoke;
}

/// <summary>
/// The iteration counts of every measured case. Smoke keeps the summed measurement time of all scenarios under
/// twenty seconds on a developer machine; full trades time for tighter tails. Datasets never change with the mode,
/// so a smoke number and a full number describe the same work.
/// </summary>
internal static class IterationPlans
{
    public static IterationPlan HttpRequest(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(50, 300), full: new(500, 5_000));

    public static IterationPlan Query(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(5, 40), full: new(100, 1_000));

    public static IterationPlan NativeSearch(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(20, 100), full: new(200, 2_000));

    public static IterationPlan PortableScorer(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(1, 6), full: new(10, 100));

    public static IterationPlan PortableSearch(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(1, 4), full: new(5, 50));

    public static IterationPlan VectorSearch(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(5, 40), full: new(50, 500));

    public static IterationPlan ColdStart(BenchmarkMode mode)
        => IterationPlan.For(mode, smoke: new(1, 3), full: new(2, 10));
}
