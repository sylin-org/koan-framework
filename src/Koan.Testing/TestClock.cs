using Microsoft.Extensions.Time.Testing;

namespace Koan.Testing;

/// <summary>
/// The one way a spec moves a test clock past a wait it does not own: a worker's interval, a retry's backoff, a step's
/// timeout. Time moves in bounded steps until a condition holds, so the spec never depends on when the code under test
/// reaches its wait, and no wait completes before the clock has moved past it.
/// </summary>
/// <remarks>
/// Between steps the helper yields briefly to the thread pool, so code a step woke runs before the condition is read
/// again; nothing waits for a result on the wall clock. A condition that never holds fails once <c>cap</c> of test time
/// has passed, so a broken spec stops instead of spinning.
/// </remarks>
public static class TestClock
{
    // How long the helper lets woken code run between steps: a yield, not a wait for an outcome.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Advances <paramref name="time"/> by <paramref name="step"/> until <paramref name="condition"/> holds.
    /// </summary>
    /// <param name="time">The test clock the code under test waits on.</param>
    /// <param name="condition">Read before each step; true ends the advance.</param>
    /// <param name="step">How far each step moves the clock; at most the shortest wait the spec means to observe.</param>
    /// <param name="cap">The most test time the advance may move the clock before it fails.</param>
    /// <param name="ct">Stops the advance.</param>
    /// <returns>How far the clock moved.</returns>
    /// <exception cref="TimeoutException">The condition did not hold within <paramref name="cap"/> of test time.</exception>
    public static Task<TimeSpan> AdvanceUntil(
        this FakeTimeProvider time,
        Func<bool> condition,
        TimeSpan step,
        TimeSpan cap,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return time.AdvanceUntil(() => ValueTask.FromResult(condition()), step, cap, ct);
    }

    /// <inheritdoc cref="AdvanceUntil(FakeTimeProvider, Func{bool}, TimeSpan, TimeSpan, CancellationToken)"/>
    public static async Task<TimeSpan> AdvanceUntil(
        this FakeTimeProvider time,
        Func<ValueTask<bool>> condition,
        TimeSpan step,
        TimeSpan cap,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(step, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(cap, step);

        var advanced = TimeSpan.Zero;
        while (!await condition().ConfigureAwait(false))
        {
            if (advanced >= cap)
            {
                throw new TimeoutException(
                    $"The condition did not hold within {cap} of test time, advanced in steps of {step}. The code under " +
                    "test never reached it: check that it waits on this clock, and that the cap covers every wait it owes.");
            }

            time.Advance(step);
            advanced += step;
            await Task.Delay(Settle, ct).ConfigureAwait(false);
        }

        return advanced;
    }
}
