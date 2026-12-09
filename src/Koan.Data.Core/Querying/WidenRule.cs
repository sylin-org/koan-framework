namespace Koan.Data.Core.Querying;

/// <summary>One take of a widening read: what the take produced, how many candidates the store returned for it, and whether
/// the result is filled.</summary>
public readonly record struct WidenRead<TResult>(TResult Result, int Candidates, bool Filled);

/// <summary>
/// The widen rule (READ-WINDOW §3): a score order cannot seek, so a read whose Koan stages drop candidates repeats the store
/// call with a larger take until the result fills, the store returns fewer candidates than it was asked for (it is
/// exhausted), or the take reaches the ceiling the store allows. Search over a native full-text index, hybrid search,
/// embedding search and the vector orchestrator all widen by this one rule; none decides it for itself.
/// </summary>
public static class WidenRule
{
    /// <summary>Reads with <paramref name="firstTake"/>, then with a doubled take, until the rule ends the read; the last
    /// take's result is the answer. A take is never larger than <paramref name="ceiling"/>.</summary>
    public static async Task<TResult> Until<TResult>(
        int firstTake,
        int ceiling,
        Func<int, CancellationToken, Task<WidenRead<TResult>>> read,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentOutOfRangeException.ThrowIfLessThan(ceiling, 1);
        var take = Math.Clamp(firstTake, 1, ceiling);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var step = await read(take, ct).ConfigureAwait(false);
            if (step.Filled || step.Candidates < take || take >= ceiling) return step.Result;
            var next = take * 2;
            take = next <= take || next > ceiling ? ceiling : next;
        }
    }
}
