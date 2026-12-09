using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Core.Observability;

namespace Koan.AI;

public abstract class AiPlaybook<TIn, TOut> : IAiWork<TIn, TOut>
{
    public virtual Task<TOut> Execute(TIn input, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} does not override Execute. Call its static Run method or override Execute.");

    /// <summary>
    /// Executes a named pipeline step, emitting <c>step.started</c> / <c>step.completed</c> trace receipts
    /// without double-counting inner token usage, and forwarding step progress and durable checkpoints.
    /// </summary>
    protected Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named pipeline step with explicit durability control.
    /// </summary>
    protected Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        bool durable,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, durable, ct);

    /// <summary>
    /// Executes a named void pipeline step, emitting <c>step.started</c> / <c>step.completed</c> trace receipts
    /// and forwarding step progress and durable checkpoints.
    /// </summary>
    protected Task Step(
        string name,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named void pipeline step with explicit durability control.
    /// </summary>
    protected Task Step(
        string name,
        Func<CancellationToken, Task> action,
        bool durable,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, durable, ct);
}

public static class AiPlaybook
{
    public static Task<AiTraced<TOut>> RunTraced<TOut>(Func<Task<TOut>> run)
        => Ai.Traced(run);

    public static Task<AiTraced<TOut>> RunTraced<TOut>(Func<CancellationToken, Task<TOut>> run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Ai.Traced(() => run(ct));
    }

    public static IAsyncEnumerable<AiTraceEvent> StreamTrace<TOut>(
        Func<CancellationToken, Task<TOut>> run,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Ai.StreamTrace(run, ct);
    }

    /// <summary>
    /// Executes <paramref name="run"/> under a crash-resumable durable run scope identified by
    /// <paramref name="runId"/>. Completed runs return their persisted <typeparamref name="TOut"/>
    /// immediately; interrupted or failed runs resume from completed step checkpoints.
    /// </summary>
    public static async Task<TOut> RunDurable<TOut>(
        string runId,
        Func<CancellationToken, Task<TOut>> run,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(run);

        // The host's durable store when one is composed, else the run memory the host keeps.
        var store = AppHost.Current?.GetService(typeof(IDurablePlaybookRunStore)) as IDurablePlaybookRunStore
            ?? AppHost.GetRequiredService<RunMemory>(DurableRunOperation);

        await using var session = await store.OpenSession(runId, ct).ConfigureAwait(false);
        if (session.IsCompleted && session.TryGetOutput(out var outputJson))
        {
            return outputJson is null
                ? default!
                : JsonSerializer.Deserialize<TOut>(outputJson, KoanJson.WireOptions)!;
        }

        using var scope = AmbientStepBridge.BeginStepCheckpointScope(session);
        try
        {
            var result = await run(ct).ConfigureAwait(false);
            var serialized = JsonSerializer.Serialize(result, KoanJson.WireOptions);
            await session.Complete(serialized, ct).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            try
            {
                await session.Fail(ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Never mask the original run failure.
            }

            throw;
        }
    }

    /// <summary>
    /// Executes a void <paramref name="run"/> under a crash-resumable durable run scope identified by
    /// <paramref name="runId"/>.
    /// </summary>
    public static async Task RunDurable(
        string runId,
        Func<CancellationToken, Task> run,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(run);

        await RunDurable<object?>(runId, async token =>
        {
            await run(token).ConfigureAwait(false);
            return null;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes a named playbook step, emitting <c>step.started</c> / <c>step.completed</c> trace events
    /// with <c>TokensIn = null</c> / <c>TokensOut = null</c> so inner AI calls are never double-counted,
    /// and consulting any active durable checkpoint sink or work progress sink.
    /// </summary>
    public static Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
        => Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named playbook step with explicit durability control.
    /// </summary>
    public static Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        bool durable,
        CancellationToken ct = default)
        => StepCore(name, action, durable, isVoid: false, ct);

    /// <summary>
    /// Executes a named void playbook step with step trace events, checkpointing, and ambient work progress forwarding.
    /// </summary>
    public static Task Step(
        string name,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default)
        => Step(name, action, durable: true, ct);

    /// <summary>
    /// Executes a named void playbook step with explicit durability control.
    /// </summary>
    public static async Task Step(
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

    private static async Task<TStep> StepCore<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        bool durable,
        bool isVoid,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        var workSink = AmbientStepBridge.CurrentWorkProgress;
        var checkpointSink = durable
            ? AmbientStepBridge.CurrentStepCheckpoint ?? (workSink as IDurableStepCheckpointSink)
            : null;

        if (checkpointSink is not null && checkpointSink.TryGetCheckpoint(name, out var cachedJson, out var isVoidCheckpoint))
        {
            AiTraceScope.RecordStepStarted(new AiStepReceipt(
                Name: name,
                Kind: "Step",
                Provider: null,
                Model: null,
                TokensIn: null,
                TokensOut: null,
                Latency: TimeSpan.Zero));

            AiTraceScope.Record(new AiStepReceipt(
                Name: name,
                Kind: "Step",
                Provider: null,
                Model: null,
                TokensIn: null,
                TokensOut: null,
                Latency: TimeSpan.Zero));

            return isVoidCheckpoint || cachedJson is null
                ? default!
                : JsonSerializer.Deserialize<TStep>(cachedJson, KoanJson.WireOptions)!;
        }

        AiTraceScope.RecordStepStarted(new AiStepReceipt(
            Name: name,
            Kind: "Step",
            Provider: null,
            Model: null,
            TokensIn: null,
            TokensOut: null,
            Latency: TimeSpan.Zero));

        if (workSink is not null)
        {
            await workSink.OnStepStarted(name, ct).ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await action(ct).ConfigureAwait(false);
            sw.Stop();

            AiTraceScope.Record(new AiStepReceipt(
                Name: name,
                Kind: "Step",
                Provider: null,
                Model: null,
                TokensIn: null,
                TokensOut: null,
                Latency: sw.Elapsed));

            if (checkpointSink is not null)
            {
                var valueJson = isVoid ? null : JsonSerializer.Serialize(result, KoanJson.WireOptions);
                await checkpointSink.SaveCheckpoint(name, valueJson, isVoid, sw.Elapsed, ct).ConfigureAwait(false);
            }

            if (workSink is not null && !ReferenceEquals(workSink, checkpointSink))
            {
                await workSink.OnStepCompleted(name, sw.Elapsed, ct).ConfigureAwait(false);
            }

            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            if (workSink is not null)
            {
                try
                {
                    await workSink.OnStepFailed(name, sw.Elapsed, ex, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Never mask the step exception.
                }
            }

            throw;
        }
    }

    private const string DurableRunOperation = "AI durable playbook run";

    /// <summary>A host's in-memory durable runs, used while the host composes no <see cref="IDurablePlaybookRunStore"/>.
    /// It is one singleton of its host, so a run never resumes from another host's checkpoints.</summary>
    internal sealed class RunMemory : IDurablePlaybookRunStore
    {
        private readonly ConcurrentDictionary<string, RunState> _runs = new(StringComparer.Ordinal);

        public Task<IDurablePlaybookRunSession> OpenSession(string runId, CancellationToken ct = default)
        {
            var state = _runs.GetOrAdd(runId, static _ => new RunState());
            return Task.FromResult<IDurablePlaybookRunSession>(new Session(state));
        }

        private sealed class RunState
        {
            public readonly object Sync = new();
            public readonly Dictionary<string, (string? ValueJson, bool IsVoid)> Checkpoints = new(StringComparer.Ordinal);
            public bool IsCompleted;
            public string? OutputJson;
        }

        private sealed class Session(RunState state) : IDurablePlaybookRunSession
        {
            public bool IsCompleted
            {
                get
                {
                    lock (state.Sync)
                    {
                        return state.IsCompleted;
                    }
                }
            }

            public bool TryGetOutput(out string? outputJson)
            {
                lock (state.Sync)
                {
                    if (state.IsCompleted)
                    {
                        outputJson = state.OutputJson;
                        return true;
                    }

                    outputJson = null;
                    return false;
                }
            }

            public bool TryGetCheckpoint(string name, out string? valueJson, out bool isVoid)
            {
                lock (state.Sync)
                {
                    if (state.Checkpoints.TryGetValue(name, out var cp))
                    {
                        valueJson = cp.ValueJson;
                        isVoid = cp.IsVoid;
                        return true;
                    }
                }

                valueJson = null;
                isVoid = false;
                return false;
            }

            public Task SaveCheckpoint(string name, string? valueJson, bool isVoid, TimeSpan elapsed, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                lock (state.Sync)
                {
                    state.Checkpoints[name] = (valueJson, isVoid);
                }
                return Task.CompletedTask;
            }

            public Task Complete(string? outputJson, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                lock (state.Sync)
                {
                    state.OutputJson = outputJson;
                    state.IsCompleted = true;
                }
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
