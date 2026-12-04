namespace Koan.Core.Nodes;

/// <summary>
/// When to try again (core layer 5.9): a first delay that grows by <see cref="Factor"/> per attempt up to
/// <see cref="MaxDelay"/>, and an attempt limit. A plain value: a layer declares one and waits each delay on the clock it
/// is handed, never the wall clock.
/// </summary>
public sealed record RetrySchedule
{
    /// <summary>The delay before the first retry.</summary>
    public required TimeSpan FirstDelay { get; init; }

    /// <summary>The longest single delay.</summary>
    public required TimeSpan MaxDelay { get; init; }

    /// <summary>How much each delay grows over the one before it (default 2).</summary>
    public double Factor { get; init; } = 2;

    /// <summary>How many retries there are before the schedule stops; null for no limit.</summary>
    public int? MaxAttempts { get; init; }

    /// <summary>The schedule that never retries: <see cref="Delay"/> is null from the first attempt.</summary>
    public static RetrySchedule None { get; } = new() { FirstDelay = TimeSpan.Zero, MaxDelay = TimeSpan.Zero, MaxAttempts = 0 };

    /// <summary>The delay before retry <paramref name="attempt"/> (from 1); null once the limit is passed.</summary>
    public TimeSpan? Delay(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        if (attempt > MaxAttempts) return null;
        if (FirstDelay <= TimeSpan.Zero) return TimeSpan.Zero;
        var ticks = FirstDelay.Ticks * Math.Pow(Math.Max(Factor, 1), attempt - 1);
        return ticks >= MaxDelay.Ticks ? MaxDelay : TimeSpan.FromTicks((long)ticks);
    }
}
