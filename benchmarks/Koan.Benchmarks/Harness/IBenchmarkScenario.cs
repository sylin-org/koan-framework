namespace Koan.Benchmarks.Harness;

/// <summary>
/// One scenario group. It declares its cases up front so the report always lists every case, measured or not, and
/// runs them against data it creates inside <see cref="ScenarioRun.Workspace"/>.
/// </summary>
internal interface IBenchmarkScenario
{
    string Group { get; }

    /// <summary>What the group compares, in one sentence, for the report.</summary>
    string Description { get; }

    IReadOnlyList<BenchmarkCase> Cases { get; }

    Task Run(ScenarioRun run, CancellationToken ct);
}
