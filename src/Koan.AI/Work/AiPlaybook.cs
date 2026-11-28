using System.Diagnostics;
using Koan.Core.Observability;

namespace Koan.AI;

public abstract class AiPlaybook<TIn, TOut> : IAiWork<TIn, TOut>
{
    public virtual Task<TOut> ExecuteAsync(TIn input, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} does not override ExecuteAsync. Call its static Run method or override ExecuteAsync.");

    /// <summary>
    /// Executes a named pipeline step, emitting <c>step.started</c> / <c>step.completed</c> trace receipts
    /// without double-counting inner token usage, and forwarding step progress to any enclosing job context.
    /// </summary>
    protected Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, ct);

    /// <summary>
    /// Executes a named void pipeline step, emitting <c>step.started</c> / <c>step.completed</c> trace receipts
    /// and forwarding step progress to any enclosing job context.
    /// </summary>
    protected Task Step(
        string name,
        Func<CancellationToken, Task> action,
        CancellationToken ct = default)
        => AiPlaybook.Step(name, action, ct);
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
    /// Executes a named playbook step, emitting <c>step.started</c> / <c>step.completed</c> trace events
    /// with <c>TokensIn = null</c> / <c>TokensOut = null</c> so inner AI calls are never double-counted,
    /// and reporting progress to any active <see cref="AmbientStepBridge.CurrentWorkProgress"/> sink.
    /// </summary>
    public static async Task<TStep> Step<TStep>(
        string name,
        Func<CancellationToken, Task<TStep>> action,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        AiTraceScope.RecordStepStarted(new AiStepReceipt(
            Name: name,
            Kind: "Step",
            Provider: null,
            Model: null,
            TokensIn: null,
            TokensOut: null,
            Latency: TimeSpan.Zero));

        var workSink = AmbientStepBridge.CurrentWorkProgress;
        if (workSink is not null)
        {
            await workSink.OnStepStartedAsync(name, ct).ConfigureAwait(false);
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

            if (workSink is not null)
            {
                await workSink.OnStepCompletedAsync(name, sw.Elapsed, ct).ConfigureAwait(false);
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
                    await workSink.OnStepFailedAsync(name, sw.Elapsed, ex, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Never mask the step exception.
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Executes a named void playbook step with step trace events and ambient work progress forwarding.
    /// </summary>
    public static async Task Step(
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
}
