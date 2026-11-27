namespace Koan.AI;

public abstract class AiPlaybook<TIn, TOut> : IAiWork<TIn, TOut>
{
    public virtual Task<TOut> ExecuteAsync(TIn input, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} does not override ExecuteAsync. Call its static Run method or override ExecuteAsync.");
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
}
