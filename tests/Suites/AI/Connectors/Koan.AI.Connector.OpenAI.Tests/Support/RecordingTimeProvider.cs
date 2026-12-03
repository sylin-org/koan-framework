namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>
/// The retry handler's clock seam over real HTTP: every timer it creates records its due time and fires at once (on
/// the thread pool), so <c>Task.Delay(wait, timeProvider, ct)</c> completes immediately and a spec asserts the exact
/// waits the handler asked for instead of measuring wall-clock time. "Now" is frozen for HTTP-date
/// <c>Retry-After</c> arithmetic.
/// <para>A timer of one minute or more is a call's deadline (AdapterHttp runs every timeout on this clock), not a retry
/// wait: it is neither recorded nor fired, so a spec sees only the waits and no call times out at once.</para>
/// </summary>
public sealed class RecordingTimeProvider : TimeProvider
{
    private static readonly TimeSpan DeadlineThreshold = TimeSpan.FromMinutes(1);
    private readonly object _gate = new();
    private readonly List<TimeSpan> _delays = [];

    /// <summary>The frozen instant returned by <see cref="GetUtcNow"/>.</summary>
    public static readonly DateTimeOffset FrozenNow = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Every finite due time requested so far, in order.</summary>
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

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => FrozenNow;

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ImmediateTimer();
        if (dueTime == Timeout.InfiniteTimeSpan || dueTime >= DeadlineThreshold)
        {
            return timer;
        }

        lock (_gate)
        {
            _delays.Add(dueTime);
        }

        // Fire once, asynchronously, so the caller has stored the timer before its callback runs.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (!timer.IsDisposed)
            {
                callback(state);
            }
        });
        return timer;
    }

    private sealed class ImmediateTimer : ITimer
    {
        private int _disposed;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public bool Change(TimeSpan dueTime, TimeSpan period) => !IsDisposed;

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
