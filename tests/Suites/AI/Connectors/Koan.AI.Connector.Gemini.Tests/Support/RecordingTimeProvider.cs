using System.Collections.Concurrent;

namespace Koan.AI.Connector.Gemini.Tests.Support;

/// <summary>
/// The retry handler's wait seam seen from outside: <c>Task.Delay(wait, timeProvider, ct)</c> asks this clock for a
/// one-shot timer, so every requested wait is recorded here. With <c>fireImmediately</c> a one-shot timer elapses at
/// once, so a spec proves the exact wait the provider asked for without spending it; otherwise the wait is real (used
/// inside a full host, where other components may also create timers).
/// <para>A timer of one minute or more is a call's deadline (AdapterHttp runs every timeout on this clock), not a retry
/// wait: it is neither recorded nor fired, so a spec sees only the waits and no call times out at once.</para>
/// </summary>
internal sealed class RecordingTimeProvider(bool fireImmediately) : TimeProvider
{
    private static readonly TimeSpan DeadlineThreshold = TimeSpan.FromMinutes(1);
    private readonly ConcurrentQueue<TimeSpan> _oneShotDelays = new();

    /// <summary>Every one-shot timer due time requested so far, in order.</summary>
    public IReadOnlyList<TimeSpan> OneShotDelays => _oneShotDelays.ToArray();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var oneShot = period == Timeout.InfiniteTimeSpan && dueTime != Timeout.InfiniteTimeSpan;
        if (oneShot && dueTime >= DeadlineThreshold)
        {
            return TimeProvider.System.CreateTimer(callback, state, dueTime, period);
        }

        if (oneShot)
        {
            _oneShotDelays.Enqueue(dueTime);
        }

        var effectiveDue = oneShot && fireImmediately ? TimeSpan.Zero : dueTime;
        return TimeProvider.System.CreateTimer(callback, state, effectiveDue, period);
    }
}
