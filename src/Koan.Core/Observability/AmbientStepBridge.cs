namespace Koan.Core.Observability;

/// <summary>
/// Receives step lifecycle notifications from an inner AI playbook/step execution so an enclosing
/// job execution context can update durable progress without taking a direct dependency on Jobs.
/// </summary>
public interface IWorkStepProgressSink
{
    Task OnStepStartedAsync(string name, CancellationToken ct);
    Task OnStepCompletedAsync(string name, TimeSpan elapsed, CancellationToken ct);
    Task OnStepFailedAsync(string name, TimeSpan elapsed, Exception error, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Receives step lifecycle notifications from an enclosing work/job step so an active AI trace
/// scope can emit <c>step.started</c> / <c>step.completed</c> events without taking a direct dependency on AI.
/// </summary>
public interface IAiStepTraceSink
{
    void OnStepStarted(string name, string kind);
    void OnStepCompleted(string name, string kind, TimeSpan elapsed, string? note = null);
    void OnStepFailed(string name, string kind, TimeSpan elapsed, Exception error) { }
}

/// <summary>
/// Persists and replays named step outputs across retries and crashes without coupling
/// <c>Koan.AI</c> and <c>Koan.Jobs</c>.
/// </summary>
public interface IDurableStepCheckpointSink
{
    bool TryGetCheckpoint(string name, out string? valueJson, out bool isVoid);
    Task SaveCheckpointAsync(string name, string? valueJson, bool isVoid, TimeSpan elapsed, CancellationToken ct);
}

/// <summary>
/// Represents an active durable playbook run backed by <see cref="IDurablePlaybookRunStore"/>.
/// </summary>
public interface IDurablePlaybookRunSession : IDurableStepCheckpointSink, IAsyncDisposable
{
    bool IsCompleted { get; }
    bool TryGetOutput(out string? outputJson);
    Task CompleteAsync(string? outputJson, CancellationToken ct);
    Task FailAsync(string? error, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Opens or resumes crash-resumable durable playbook runs keyed by run identifier.
/// </summary>
public interface IDurablePlaybookRunStore
{
    Task<IDurablePlaybookRunSession> OpenSessionAsync(string runId, CancellationToken ct = default);
}

/// <summary>
/// Flow-local async bridge connecting work step execution (<c>Koan.Jobs</c>) and AI step tracing
/// (<c>Koan.AI</c>) bi-directionally through <c>Koan.Core</c> with zero re-entrancy.
/// </summary>
public static class AmbientStepBridge
{
    private static readonly AsyncLocal<IWorkStepProgressSink?> WorkProgressSlot = new();
    private static readonly AsyncLocal<IAiStepTraceSink?> AiTraceSlot = new();
    private static readonly AsyncLocal<IDurableStepCheckpointSink?> StepCheckpointSlot = new();

    public static IWorkStepProgressSink? CurrentWorkProgress => WorkProgressSlot.Value;
    public static IAiStepTraceSink? CurrentAiTrace => AiTraceSlot.Value;
    public static IDurableStepCheckpointSink? CurrentStepCheckpoint => StepCheckpointSlot.Value;

    public static IDisposable BeginWorkProgressScope(IWorkStepProgressSink? sink)
    {
        var previous = WorkProgressSlot.Value;
        WorkProgressSlot.Value = sink;
        return new WorkProgressScope(previous);
    }

    public static IDisposable BeginAiTraceScope(IAiStepTraceSink? sink)
    {
        var previous = AiTraceSlot.Value;
        AiTraceSlot.Value = sink;
        return new AiTraceScope(previous);
    }

    public static IDisposable BeginStepCheckpointScope(IDurableStepCheckpointSink? sink)
    {
        var previous = StepCheckpointSlot.Value;
        StepCheckpointSlot.Value = sink;
        return new StepCheckpointScope(previous);
    }

    private sealed class WorkProgressScope(IWorkStepProgressSink? previous) : IDisposable
    {
        private IWorkStepProgressSink? _previous = previous;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            WorkProgressSlot.Value = Interlocked.Exchange(ref _previous, null);
        }
    }

    private sealed class AiTraceScope(IAiStepTraceSink? previous) : IDisposable
    {
        private IAiStepTraceSink? _previous = previous;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            AiTraceSlot.Value = Interlocked.Exchange(ref _previous, null);
        }
    }

    private sealed class StepCheckpointScope(IDurableStepCheckpointSink? previous) : IDisposable
    {
        private IDurableStepCheckpointSink? _previous = previous;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            StepCheckpointSlot.Value = Interlocked.Exchange(ref _previous, null);
        }
    }
}
