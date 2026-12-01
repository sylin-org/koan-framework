using System.Globalization;

namespace Koan.Benchmarks.Harness;

/// <summary>Live progress on standard output; the durable report is <see cref="SummaryWriter"/>.</summary>
internal static class ConsoleReport
{
    public static void Line(string text) => Console.WriteLine(text);

    public static void GroupStarting(IBenchmarkScenario scenario)
    {
        Console.WriteLine();
        Console.WriteLine($"== {scenario.Group}: {scenario.Description}");
    }

    public static void Setup(string text) => Console.WriteLine($"   setup: {text}");

    public static void CaseStarting(BenchmarkCase benchmarkCase, IterationPlan plan)
        => Console.WriteLine($"   {benchmarkCase.Id} ... warmup {plan.Warmup}, measured {plan.Measured}");

    public static void CaseFinished(CaseResult result)
    {
        if (result.Stats is { } stats)
        {
            var throughput = stats.OpsPerSecond is { } ops
                ? $"{ops.ToString("N1", CultureInfo.InvariantCulture)} ops/s, "
                : string.Empty;
            Console.WriteLine(
                $"   {result.Case.Id}: {throughput}mean {Ms(stats.MeanMs)}, p50 {Ms(stats.P50Ms)}, " +
                $"p95 {Ms(stats.P95Ms)}, p99 {Ms(stats.P99Ms)}");
            return;
        }

        Console.WriteLine($"   {result.Case.Id}: {result.StatusName} - {result.Reason}");
    }

    private static string Ms(double value) => value.ToString("0.000", CultureInfo.InvariantCulture) + " ms";
}
