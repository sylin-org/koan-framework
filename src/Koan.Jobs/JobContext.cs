using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Koan.Core.Json;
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
    private readonly Func<string, JobStepCheckpoint, double, string?, CancellationToken, Task<bool>>? _checkpointSink;
    private readonly ConcurrentDictionary<string, JobStepCheckpoint> _checkpoints = new(StringComparer.Ordinal);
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
        Func<string, double, string?, CancellationToken, Task>? progressSink = null,
        IReadOnlyDictionary<string, JobStepCheckpoint>? initialCheckpoints = null,
        Func<string, JobStepCheckpoint, double, string?, CancellationToken, Task<bool>>? checkpointSink = null)
    {
        Action = action;
        JobId = jobId;
        Services = services;
        Logger = logger;
        State = state;
        Cancellation = cancellation;
        _clock = clock;
        _progressSink = progressSink;
        _checkpointSink = checkpointSink;

        if (initialCheckpoints is not null)
        {
            foreach (var kv in initialCheckpoints)
            {
                _checkpoints[kv.Key] = kv.Value.Clone();
            }
        }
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
    /// Executes a named job step, updating asymptotic durable <see cref="Progress"/>, persisting a step
    /// checkpoint onto <see cref="JobRecord.StepCheckpoints"/>, and forwarding <c>step.started</c> /
    /// <c>step.completed</c> notifications to any enclosing AI trace scope.
    /// </summary>
    public Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
        => Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named job step with explicit durability control.
    /// </summary>
    public Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        bool durable,
        CancellationToken ct = default)
        => StepCore(name, action, durable, isVoid: false, ct);

    /// <summary>
    /// Executes a named void job step, updating asymptotic durable <see cref="Progress"/>, persisting a step
    /// checkpoint onto <see cref="JobRecord.StepCheckpoints"/>, and forwarding step events to any enclosing AI
    /// trace scope.
    /// </summary>
    public Task Step(
        string name,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default)
        => Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named void job step with explicit durability control.
    /// </summary>
    public async Task Step(
        string name,
        Func<CancellationToken, Task> action,
        bool durable,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        await StepCore<object?>(name, async token =>
        {
            await action(token).ConfigureAwait(false);
            return null;
        }, durable, isVoid: true, ct).ConfigureAwait(false);
    }

    private async Task<TStep> StepCore<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        bool durable,
        bool isVoid,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        var token = ct.CanBeCanceled ? ct : Cancellation;
        if (durable && _checkpoints.TryGetValue(name, out var cp))
        {
            Interlocked.Increment(ref _stepCount);
            var replayAiSink = AmbientStepBridge.CurrentAiTrace;
            replayAiSink?.OnStepStarted(name, "Step");
            replayAiSink?.OnStepCompleted(name, "Step", TimeSpan.Zero);

            return cp.IsVoid || cp.ValueJson is null
                ? default!
                : Koan.Data.Core.EntityMessageForm.Deserialize<TStep>(cp.ValueJson, Services)!;
        }

        var stepNumber = await ReportStepStarted(name, token).ConfigureAwait(false);

        var aiSink = AmbientStepBridge.CurrentAiTrace;
        aiSink?.OnStepStarted(name, "Step");

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await action(token).ConfigureAwait(false);
            sw.Stop();

            aiSink?.OnStepCompleted(name, "Step", sw.Elapsed);
            if (durable)
            {
                // SEC-0045 §4: a checkpoint holds the step value's message form, never a classified member in the clear.
                var valueJson = isVoid ? null : Koan.Data.Core.EntityMessageForm.Serialize(result, Services);
                await SaveStepCheckpointAndProgress(stepNumber, name, valueJson, isVoid, sw.Elapsed, token).ConfigureAwait(false);
            }
            else
            {
                await ReportStepCompleted(stepNumber, name, token).ConfigureAwait(false);
            }

            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            aiSink?.OnStepFailed(name, "Step", sw.Elapsed, ex);
            throw;
        }
    }

    internal async Task<int> ReportStepStarted(string name, CancellationToken ct)
    {
        var step = Interlocked.Increment(ref _stepCount);
        var fraction = Math.Min(0.95, 0.10 + 0.85 * ((step - 1) / (double)(step + 1)));
        await (_progressSink?.Invoke(JobId, fraction, $"Running step {step}: {name}", ct) ?? Task.CompletedTask)
            .ConfigureAwait(false);
        return step;
    }

    internal Task ReportStepCompleted(int stepNumber, string name, CancellationToken ct)
    {
        var fraction = Math.Min(0.95, 0.10 + 0.85 * (stepNumber / (double)(stepNumber + 2)));
        return _progressSink?.Invoke(JobId, fraction, $"Completed step {stepNumber}: {name}", ct)
            ?? Task.CompletedTask;
    }

    internal bool TryGetCheckpoint(string name, out string? valueJson, out bool isVoid)
    {
        if (_checkpoints.TryGetValue(name, out var cp))
        {
            valueJson = cp.ValueJson;
            isVoid = cp.IsVoid;
            return true;
        }

        valueJson = null;
        isVoid = false;
        return false;
    }

    internal async Task SaveStepCheckpointAndProgress(
        int stepNumber,
        string name,
        string? valueJson,
        bool isVoid,
        TimeSpan elapsed,
        CancellationToken ct)
    {
        var fraction = Math.Min(0.95, 0.10 + 0.85 * (stepNumber / (double)(stepNumber + 2)));
        var message = $"Completed step {stepNumber}: {name}";
        var checkpoint = new JobStepCheckpoint
        {
            ValueJson = valueJson,
            IsVoid = isVoid,
            CompletedAt = _clock.GetUtcNow(),
            ElapsedTicks = elapsed.Ticks,
        };

        if (_checkpointSink is not null)
        {
            var persisted = await _checkpointSink(name, checkpoint, fraction, message, ct).ConfigureAwait(false);
            if (!persisted)
            {
                throw new OperationCanceledException("Job lease was lost while persisting step checkpoint.", ct);
            }
        }
        else if (_progressSink is not null)
        {
            await _progressSink(JobId, fraction, message, ct).ConfigureAwait(false);
        }

        _checkpoints[name] = checkpoint;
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

    private sealed class WorkStepProgressSink(JobContext context) : IWorkStepProgressSink, IDurableStepCheckpointSink
    {
        private readonly AsyncLocal<int> _currentStep = new();

        public async Task OnStepStarted(string name, CancellationToken ct)
        {
            var token = ct.CanBeCanceled ? ct : context.Cancellation;
            _currentStep.Value = await context.ReportStepStarted(name, token).ConfigureAwait(false);
        }

        public Task OnStepCompleted(string name, TimeSpan elapsed, CancellationToken ct)
        {
            var token = ct.CanBeCanceled ? ct : context.Cancellation;
            var step = _currentStep.Value;
            if (step <= 0) step = Volatile.Read(ref context._stepCount);
            return context.ReportStepCompleted(Math.Max(1, step), name, token);
        }

        public bool TryGetCheckpoint(string name, out string? valueJson, out bool isVoid)
        {
            if (context.TryGetCheckpoint(name, out valueJson, out isVoid))
            {
                Interlocked.Increment(ref context._stepCount);
                return true;
            }

            return false;
        }

        public Task SaveCheckpoint(string name, string? valueJson, bool isVoid, TimeSpan elapsed, CancellationToken ct)
        {
            var token = ct.CanBeCanceled ? ct : context.Cancellation;
            var step = _currentStep.Value;
            if (step <= 0) step = Volatile.Read(ref context._stepCount);
            return context.SaveStepCheckpointAndProgress(Math.Max(1, step), name, valueJson, isVoid, elapsed, token);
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
