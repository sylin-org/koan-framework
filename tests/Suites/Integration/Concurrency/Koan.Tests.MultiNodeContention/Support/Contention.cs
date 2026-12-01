namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>
/// Barriers and bounded waits. Nothing here measures time: a bound only turns a hang into a failure that names what
/// was still missing, and a release barrier only makes every contender start from the same instant.
/// </summary>
internal static class Contention
{
    /// <summary>The longest any spec waits for an outcome before reporting what never arrived.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);
    private const int MaxPolls = 500;

    /// <summary>
    /// Starts <paramref name="count"/> contenders, waits until every one of them is parked at the barrier, releases them
    /// together, and returns each one's outcome in order.
    /// </summary>
    public static async Task<TResult[]> ReleaseTogether<TResult>(int count, Func<int, Task<TResult>> contender, CancellationToken ct)
    {
        var parked = Enumerable.Range(0, count)
            .Select(static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = Enumerable.Range(0, count).Select(ordinal => Task.Run(async () =>
        {
            parked[ordinal].SetResult();
            await release.Task.ConfigureAwait(false);
            return await contender(ordinal).ConfigureAwait(false);
        }, ct)).ToArray();

        await Task.WhenAll(parked.Select(static p => p.Task)).WaitAsync(Bound, ct).ConfigureAwait(false);
        release.SetResult();
        return await Task.WhenAll(running).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="work"/> and answers the exception it threw, or null when it succeeded.</summary>
    public static async Task<Exception?> Capture(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
            return null;
        }
        catch (Exception failure)
        {
            return failure;
        }
    }

    /// <summary>Whether <paramref name="task"/> completed within <see cref="Bound"/>.</summary>
    public static async Task<bool> Within(Task task, CancellationToken ct)
    {
        try
        {
            await task.WaitAsync(Bound, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Asks <paramref name="probe"/> until it answers an empty list or the poll budget is spent, and answers its last
    /// reply: empty when the condition was reached, otherwise exactly what was still left over.
    /// </summary>
    public static async Task<IReadOnlyList<T>> UntilEmpty<T>(Func<Task<IReadOnlyList<T>>> probe, CancellationToken ct)
    {
        for (var poll = 0; ; poll++)
        {
            var remaining = await probe().ConfigureAwait(false);
            if (remaining.Count == 0 || poll >= MaxPolls) return remaining;
            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }
}
