using Koan.Benchmarks.Harness;
using Koan.Benchmarks.Scenarios;

namespace Koan.Benchmarks;

/// <summary>
/// Runs the benchmark scenarios sequentially, one isolated workspace and set of hosts per scenario, and writes the
/// summary. See benchmarks/README.md for what each scenario measures and how to read the output.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        BenchmarkOptions options;
        try
        {
            options = BenchmarkOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return BenchmarkConstants.ExitCodes.Fatal;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(BenchmarkOptions.Usage);
            return BenchmarkConstants.ExitCodes.Success;
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, press) =>
        {
            press.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            return await Run(options, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Cancelled; no summary was written.");
            return BenchmarkConstants.ExitCodes.Fatal;
        }
    }

    private static async Task<int> Run(BenchmarkOptions options, CancellationToken ct)
    {
        IBenchmarkScenario[] scenarios =
        [
            new HttpPipelineScenario(),
            new QueryProjectionScenario(),
            new SearchScenario(),
            new StartupScenario(),
        ];

        var selected = scenarios.Where(scenario => options.Includes(scenario.Group)).ToArray();
        if (selected.Length == 0)
        {
            Console.Error.WriteLine($"--filter '{options.Filter}' matches no scenario group.");
            return BenchmarkConstants.ExitCodes.Fatal;
        }

        var environment = RunEnvironment.Capture();
        ConsoleReport.Line($"{BenchmarkConstants.ToolName} - {options.ModeName} mode - {environment.Runtime} - {environment.OperatingSystem}");
        if (!environment.IsReleaseBuild)
            ConsoleReport.Line($"WARNING: this is a {environment.BuildConfiguration} build; numbers are not comparable to a Release run.");

        var root = Path.Combine(Path.GetTempPath(), BenchmarkConstants.WorkspaceFolder, Guid.NewGuid().ToString("N"));
        var startedAt = DateTimeOffset.UtcNow;
        var groups = new List<GroupResult>(selected.Length);
        try
        {
            foreach (var scenario in selected)
            {
                ct.ThrowIfCancellationRequested();
                groups.Add(await RunScenario(scenario, options, Path.Combine(root, scenario.Group), ct));
            }
        }
        finally
        {
            Workspace.Delete(root);
        }

        var summary = new RunSummary(
            options.ModeName,
            options.Commit,
            options.Filter,
            startedAt,
            DateTimeOffset.UtcNow,
            environment,
            groups);

        ConsoleReport.Line(string.Empty);
        ConsoleReport.Line($"Measurement time {summary.MeasurementSeconds:0.0} s, wall time {(summary.FinishedAtUtc - summary.StartedAtUtc).TotalSeconds:0.0} s.");
        if (options.OutputDirectory is { } output)
        {
            var (json, markdown) = SummaryWriter.Write(summary, Path.GetFullPath(output));
            ConsoleReport.Line($"Summary: {markdown}");
            ConsoleReport.Line($"Data:    {json}");
        }
        else
        {
            ConsoleReport.Line(SummaryWriter.Markdown(summary));
        }

        var failed = summary.AllCases.Where(result => result.Status == CaseStatus.Failed).ToArray();
        foreach (var result in failed)
            Console.Error.WriteLine($"FAILED {result.Case.Id}: {result.Reason}");
        return failed.Length == 0 ? BenchmarkConstants.ExitCodes.Success : BenchmarkConstants.ExitCodes.CaseFailed;
    }

    /// <summary>Runs one scenario in its own workspace; an exception fails the cases it had not recorded yet.</summary>
    private static async Task<GroupResult> RunScenario(IBenchmarkScenario scenario, BenchmarkOptions options, string workspace, CancellationToken ct)
    {
        ConsoleReport.GroupStarting(scenario);
        Directory.CreateDirectory(workspace);
        var run = new ScenarioRun(scenario, options, workspace);
        try
        {
            await scenario.Run(run, ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            run.FailRemaining(Failures.Describe(exception));
        }
        finally
        {
            Workspace.Delete(workspace);
        }

        return new GroupResult(scenario.Group, scenario.Description, run.Results());
    }
}
