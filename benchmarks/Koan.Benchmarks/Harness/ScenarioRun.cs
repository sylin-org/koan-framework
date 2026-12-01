namespace Koan.Benchmarks.Harness;

/// <summary>
/// One scenario group's execution: its isolated temporary workspace, the options, and the recorder every case reports
/// through. A case that the scenario never recorded is reported as failed, so a scenario cannot drop a case silently.
/// </summary>
internal sealed class ScenarioRun
{
    private readonly Dictionary<string, CaseResult> _results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<KeyValuePair<string, string>>> _notes = new(StringComparer.Ordinal);

    public ScenarioRun(IBenchmarkScenario scenario, BenchmarkOptions options, string workspace)
    {
        Scenario = scenario;
        Options = options;
        Workspace = workspace;
    }

    public IBenchmarkScenario Scenario { get; }
    public BenchmarkOptions Options { get; }
    public BenchmarkMode Mode => Options.Mode;

    /// <summary>A directory that belongs to this scenario alone and is deleted when it finishes.</summary>
    public string Workspace { get; }

    /// <summary>Attaches a context note (dataset size, rows returned, elected search tier, ...) to a case.</summary>
    public void Note(BenchmarkCase benchmarkCase, string key, string value)
    {
        if (!_notes.TryGetValue(benchmarkCase.Id, out var notes))
        {
            notes = [];
            _notes[benchmarkCase.Id] = notes;
        }

        notes.RemoveAll(note => string.Equals(note.Key, key, StringComparison.Ordinal));
        notes.Add(new KeyValuePair<string, string>(key, value));
    }

    /// <summary>Measures an asynchronous case. An operation that throws fails this case only; the scenario continues.</summary>
    public async Task Measure(BenchmarkCase benchmarkCase, IterationPlan plan, Func<int, ValueTask> operation, CancellationToken ct)
    {
        Announce(benchmarkCase, plan);
        LatencyStats stats;
        try
        {
            stats = await Measurement.Run(plan, operation, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            Fail(benchmarkCase, Failures.Describe(exception));
            return;
        }

        Record(benchmarkCase, CaseStatus.Measured, reason: null, stats);
    }

    /// <summary>Measures a synchronous case. An operation that throws fails this case only; the scenario continues.</summary>
    public void MeasureSync(BenchmarkCase benchmarkCase, IterationPlan plan, Action<int> operation, CancellationToken ct)
    {
        Announce(benchmarkCase, plan);
        LatencyStats stats;
        try
        {
            stats = Measurement.RunSync(plan, operation, ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            Fail(benchmarkCase, Failures.Describe(exception));
            return;
        }

        Record(benchmarkCase, CaseStatus.Measured, reason: null, stats);
    }

    /// <summary>Measures a case whose operations time themselves. An operation that throws fails this case only.</summary>
    public async Task MeasureTimed(BenchmarkCase benchmarkCase, IterationPlan plan, Func<int, Task<long>> operation, CancellationToken ct)
    {
        Announce(benchmarkCase, plan);
        LatencyStats stats;
        try
        {
            stats = await Measurement.RunTimed(plan, operation, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            Fail(benchmarkCase, Failures.Describe(exception));
            return;
        }

        Record(benchmarkCase, CaseStatus.Measured, reason: null, stats);
    }

    public void NotMeasured(BenchmarkCase benchmarkCase, string reason)
        => Record(benchmarkCase, CaseStatus.NotMeasured, reason, stats: null);

    public void Fail(BenchmarkCase benchmarkCase, string reason)
        => Record(benchmarkCase, CaseStatus.Failed, reason, stats: null);

    public bool IsRecorded(BenchmarkCase benchmarkCase) => _results.ContainsKey(benchmarkCase.Id);

    /// <summary>Marks every case the scenario has not recorded yet as failed with <paramref name="reason"/>.</summary>
    public void FailRemaining(string reason)
    {
        foreach (var benchmarkCase in Scenario.Cases)
        {
            if (!IsRecorded(benchmarkCase)) Fail(benchmarkCase, reason);
        }
    }

    /// <summary>The results in the scenario's declared case order.</summary>
    public IReadOnlyList<CaseResult> Results()
    {
        FailRemaining("the scenario finished without recording this case");
        return Scenario.Cases
            .Select(benchmarkCase => _results[benchmarkCase.Id] with { Notes = NotesOf(benchmarkCase) })
            .ToArray();
    }

    private void Record(BenchmarkCase benchmarkCase, CaseStatus status, string? reason, LatencyStats? stats)
    {
        if (!Scenario.Cases.Any(declared => string.Equals(declared.Id, benchmarkCase.Id, StringComparison.Ordinal)))
            throw new InvalidOperationException($"Case '{benchmarkCase.Id}' is not declared by scenario '{Scenario.Group}'.");
        if (_results.ContainsKey(benchmarkCase.Id))
            throw new InvalidOperationException($"Case '{benchmarkCase.Id}' was recorded twice.");

        var result = new CaseResult(Scenario.Group, benchmarkCase, status, reason, stats, []);
        _results[benchmarkCase.Id] = result;
        ConsoleReport.CaseFinished(result);
    }

    private IReadOnlyList<KeyValuePair<string, string>> NotesOf(BenchmarkCase benchmarkCase)
        => _notes.TryGetValue(benchmarkCase.Id, out var notes) ? notes.ToArray() : [];

    private static void Announce(BenchmarkCase benchmarkCase, IterationPlan plan)
        => ConsoleReport.CaseStarting(benchmarkCase, plan);
}
