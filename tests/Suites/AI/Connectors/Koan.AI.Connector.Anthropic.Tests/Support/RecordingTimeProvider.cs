using System.Collections.Concurrent;

namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>
/// A clock fixed at one instant whose timers fire at once and record the wait they were asked for. The retry handler
/// waits through <c>Task.Delay(wait, timeProvider, ct)</c>, which creates one timer per non-zero wait, so
/// <see cref="Delays"/> is exactly the sequence of retry waits and no spec sleeps on the wall clock.
/// <para>A timer of one minute or more is a call's deadline (AdapterHttp runs every timeout on this clock), not a retry
/// wait: it is neither recorded nor fired, so a spec sees only the waits and no call times out at once.</para>
/// </summary>
internal sealed class RecordingTimeProvider(DateTimeOffset now) : TimeProvider
{
    private static readonly TimeSpan DeadlineThreshold = TimeSpan.FromMinutes(1);
    private readonly ConcurrentQueue<TimeSpan> _delays = new();

    /// <summary>Every non-zero wait requested, in order.</summary>
    public IReadOnlyList<TimeSpan> Delays => _delays.ToArray();

    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (dueTime == Timeout.InfiniteTimeSpan || dueTime >= DeadlineThreshold)
        {
            return new FiredTimer();
        }

        _delays.Enqueue(dueTime);

        // Fire on the pool rather than inline, so the caller has finished constructing whatever owns the timer.
        ThreadPool.QueueUserWorkItem(static s =>
        {
            var (cb, st) = ((TimerCallback, object?))s!;
            cb(st);
        }, (callback, state));
        return new FiredTimer();
    }

    private sealed class FiredTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
