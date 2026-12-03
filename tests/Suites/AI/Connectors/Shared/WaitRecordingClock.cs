using Koan.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// The shared test clock with one addition: it records the due time of every one-shot timer that actually fired, so a
/// spec reads the sequence of waits the clock had to advance through (a retry's backoff, a Retry-After). Time moves only
/// when a spec advances it: <see cref="Drive(Task, CancellationToken)"/> starts from a call already running and steps
/// the clock (<see cref="TestClock.AdvanceUntil(FakeTimeProvider, Func{bool}, TimeSpan, TimeSpan, CancellationToken)"/>)
/// until the call completes. A deadline (a step or call timeout) is a timer the clock never reaches, so it is never
/// recorded and never fires while the advance stays under <see cref="Cap"/>.
/// </summary>
public sealed class WaitRecordingClock : FakeTimeProvider
{
    /// <summary>How far each advance moves the clock: no larger than the shortest wait a spec asserts.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    /// <summary>The most test time one driven call may consume; below every deadline the hosts arm.</summary>
    public static readonly TimeSpan Cap = TimeSpan.FromSeconds(20);

    private readonly object _gate = new();
    private readonly List<TimeSpan> _delays = [];

    /// <summary>The instant a clock reports before any advance.</summary>
    public static readonly DateTimeOffset FrozenNow = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    public WaitRecordingClock() : this(FrozenNow)
    {
    }

    public WaitRecordingClock(DateTimeOffset now) : base(now)
    {
    }

    /// <summary>The due time of every one-shot timer that fired, in firing order.</summary>
    public IReadOnlyList<TimeSpan> Delays
    {
        get
        {
            lock (_gate)
            {
                return _delays.ToArray();
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (period != Timeout.InfiniteTimeSpan || dueTime <= TimeSpan.Zero || dueTime == Timeout.InfiniteTimeSpan)
        {
            return base.CreateTimer(callback, state, dueTime, period);
        }

        return base.CreateTimer(
            s =>
            {
                lock (_gate)
                {
                    _delays.Add(dueTime);
                }

                callback(s);
            },
            state,
            dueTime,
            period);
    }

    /// <summary>Advances the clock past each wait until <paramref name="call"/> completes, then returns its result.</summary>
    public async Task<T> Drive<T>(Task<T> call, CancellationToken ct)
    {
        await Drive((Task)call, ct);
        return await call;
    }

    /// <summary>Advances the clock past each wait until <paramref name="call"/> completes, then awaits it.</summary>
    public async Task Drive(Task call, CancellationToken ct)
    {
        await this.AdvanceUntil(() => call.IsCompleted, Step, Cap, ct);
        await call;
    }
}
