using System.Diagnostics;
using Koan.Core.Observability;
using Microsoft.Extensions.Logging;

namespace Koan.Jobs;

/// <summary>
/// The handler's whole world for one execution (JOBS-0005 §4.2). Carries the current <see cref="Action"/>, DI
/// (<see cref="Services"/>), logging, cancellation, the read-only orchestration <see cref="State"/>, durable
/// <see cref="Progress"/>, and the control verbs (chain branch/stop, reschedule, cooperative backoff). The
/// handler signals its non-throw outcome by calling at most one control verb; the orchestrator reads it
/// after <c>Execute</c> returns.
/// </summary>
public sealed class JobContext
{
    private static readonly AsyncLocal<JobContext?> CurrentSlot = new();

    private readonly TimeProvider _clock;
    private readonly Func<string, double, string?, CancellationToken, Task>? _progressSink;
    private int _stepCount;

    /// <summary>The active <see cref="JobContext"/> on the current async flow, if executing inside a job.</summary>
    public static JobContext? Current => CurrentSlot.Value;

    /// <summary>
    /// Binds <paramref name="context"/> as <see cref="Current"/> and wires <see cref="AmbientStepBridge"/>
    /// for the lifetime of the returned scope.
    /// </summary>
    public static IDisposable Enter(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var previous = CurrentSlot.Value;
        CurrentSlot.Value = context;
        var bridgeScope = AmbientStepBridge.BeginWorkProgressScope(new WorkStepProgressSink(context));
        return new ContextScope(previous, bridgeScope);
    }

    public bool HasStructuredSteps => Volatile.Read(ref _stepCount) > 0;

    internal JobContext(
        string action,
        string jobId,
        IServiceProvider services,
        ILogger logger,
        JobState state,
        TimeProvider clock,
        CancellationToken cancellation,
        Func<string, double, string?, CancellationToken, Task>? progressSink = null)
    {
        Action = action;
        JobId = jobId;
        Services = services;
        Logger = logger;
        State = state;
        Cancellation = cancellation;
        _clock = clock;
        _progressSink = progressSink;
    }

    /// <summary>The stage being executed (empty for a single-action job).</summary>
    public string Action { get; }

    /// <summary>The ledger entry id (the Job id), distinct from the work-item id.</summary>
    public string JobId { get; }

    /// <summary>The execution scope's standard .NET service provider for handler dependencies.</summary>
    public IServiceProvider Services { get; }

    public ILogger Logger { get; }

    /// <summary>Cooperative cancellation (durable cancel marker or per-action timeout fires this).</summary>
    public CancellationToken Cancellation { get; }

    /// <summary>Read-only orchestration snapshot for stateful decisions.</summary>
    public JobState State { get; }

    // --- outcome the handler signalled (read by the orchestrator post-execute; public for test assertions) ---
    public JobSignal Signal { get; private set; } = JobSignal.None;
    public DateTimeOffset? DeferUntil { get; private set; }
    public bool GateKeyOverrideSet { get; private set; }
    public string? GateKeyOverride { get; private set; }
    public string? NextAction { get; private set; }

    /// <summary>Report durable progress (persisted to the ledger; surfaced to dashboards).</summary>
    public Task Progress(double fraction, string? message = null)
        => _progressSink?.Invoke(JobId, fraction, message, Cancellation) ?? Task.CompletedTask;

    /// <summary>
    /// Executes a named job step, updating asymptotic durable <see cref="Progress"/> and forwarding
    /// <c>step.started</c> / <c>step.completed</c> notifications to any enclosing AI trace scope.
    /// </summary>
    public async Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        var token = ct.CanBeCanceled ? ct : Cancellation;
        var stepNumber = await ReportStepStartedAsync(name, token).ConfigureAwait(false);

        var aiSink = AmbientStepBridge.CurrentAiTrace;
        aiSink?.OnStepStarted(name, "Step");

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await action(token).ConfigureAwait(false);
            sw.Stop();

            aiSink?.OnStepCompleted(name, "Step", sw.Elapsed);
            await ReportStepCompletedAsync(stepNumber, name, token).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            aiSink?.OnStepFailed(name, "Step", sw.Elapsed, ex);
            throw;
        }
    }

    /// <summary>
    /// Executes a named void job step, updating asymptotic durable <see cref="Progress"/> and forwarding
    /// step events to any enclosing AI trace scope.
    /// </summary>
    public async Task Step(
        string name,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        await Step<bool>(name, async token =>
        {
            await action(token).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    internal async Task<int> ReportStepStartedAsync(string name, CancellationToken ct)
    {
        var step = Interlocked.Increment(ref _stepCount);
        var fraction = Math.Min(0.95, 0.10 + 0.85 * ((step - 1) / (double)(step + 1)));
        await (_progressSink?.Invoke(JobId, fraction, $"Running step {step}: {name}", ct) ?? Task.CompletedTask)
            .ConfigureAwait(false);
        return step;
    }

    internal Task ReportStepCompletedAsync(int stepNumber, string name, CancellationToken ct)
    {
        var fraction = Math.Min(0.95, 0.10 + 0.85 * (stepNumber / (double)(stepNumber + 2)));
        return _progressSink?.Invoke(JobId, fraction, $"Completed step {stepNumber}: {name}", ct)
            ?? Task.CompletedTask;
    }

    /// <summary>Branch: override the next stage (replaces the declared <c>[JobChain]</c> default).</summary>
    public void ContinueWith(string action)
    {
        if (string.IsNullOrWhiteSpace(action)) throw new ArgumentException("Action must be non-empty.", nameof(action));
        SetSignal(JobSignal.ContinueWith);
        NextAction = action;
    }

    /// <summary>Terminal after this step, despite a declared <c>[JobChain]</c>.</summary>
    public void StopChain() => SetSignal(JobSignal.StopChain);

    /// <summary>Defer THIS job (same stage) by a relative delay. Does NOT consume a retry attempt. What the handler
    /// changed on its work item is kept, written back as a completed run's is (JOBS-0011).</summary>
    public void Reschedule(TimeSpan after)
    {
        SetSignal(JobSignal.Reschedule);
        DeferUntil = _clock.GetUtcNow() + (after < TimeSpan.Zero ? TimeSpan.Zero : after);
    }

    /// <summary>Defer THIS job to an absolute time (e.g. "tomorrow 09:00"). Does NOT consume a retry attempt. What the
    /// handler changed on its work item is kept, written back as a completed run's is (JOBS-0011).</summary>
    public void Reschedule(DateTimeOffset until)
    {
        SetSignal(JobSignal.Reschedule);
        DeferUntil = until;
    }

    /// <summary>Set a shared resource gate (default = this job's gate key) until <c>now+after</c>, and reschedule
    /// this job. Peer jobs for the same key defer at dispatch without running. Does NOT consume a retry attempt. What the
    /// handler changed on its work item is kept, written back as a completed run's is (JOBS-0011).</summary>
    public void Backoff(TimeSpan after, string? key = null)
    {
        SetSignal(JobSignal.Backoff);
        DeferUntil = _clock.GetUtcNow() + (after < TimeSpan.Zero ? TimeSpan.Zero : after);
        GateKeyOverrideSet = true;
        GateKeyOverride = key;
    }

    private void SetSignal(JobSignal signal)
    {
        if (Signal != JobSignal.None)
            throw new InvalidOperationException(
                $"A job handler raised conflicting control signals ({Signal} then {signal}); call at most one.");
        Signal = signal;
    }

    private sealed class WorkStepProgressSink(JobContext context) : IWorkStepProgressSink
    {
        private readonly AsyncLocal<int> _currentStep = new();

        public async Task OnStepStartedAsync(string name, CancellationToken ct)
        {
            _currentStep.Value = await context.ReportStepStartedAsync(name, ct).ConfigureAwait(false);
        }

        public Task OnStepCompletedAsync(string name, TimeSpan elapsed, CancellationToken ct)
        {
            var step = _currentStep.Value;
            if (step <= 0) step = Volatile.Read(ref context._stepCount);
            return context.ReportStepCompletedAsync(Math.Max(1, step), name, ct);
        }
    }

    private sealed class ContextScope(JobContext? previous, IDisposable bridgeScope) : IDisposable
    {
        private JobContext? _previous = previous;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                bridgeScope.Dispose();
            }
            finally
            {
                CurrentSlot.Value = Interlocked.Exchange(ref _previous, null);
            }
        }
    }
}
