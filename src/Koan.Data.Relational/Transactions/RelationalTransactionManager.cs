using System.Data.Common;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Transactions;

namespace Koan.Data.Relational.Transactions;

/// <summary>
/// Single layer-owned relational transaction manager over <see cref="IRelationalConnector"/> and
/// <see cref="IRelationalDialect"/> (Rel §5, RL7). Manages the ambient unit flow, per-store hold turn queue,
/// hold-lock acquisition/release, and bounded transient retry on driver-owned steps (begin, hold lock, commit)
/// using the host <see cref="TimeProvider"/>; transient failures inside a unit's body reach the caller unmodified.
/// </summary>
public sealed class RelationalTransactionManager : IAsyncDisposable, IDisposable
{
    internal static readonly RetrySchedule DefaultRetry = new()
    {
        FirstDelay = TimeSpan.FromMilliseconds(25),
        MaxDelay = TimeSpan.FromMilliseconds(250),
        MaxAttempts = 3
    };

    private readonly TimeProvider _time;
    private readonly RetrySchedule _retry;
    private readonly AsyncLocal<RelationalTransactionHub.UnitBox?> _ambientUnit = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, SemaphoreSlim> _holdTurns = new(StringComparer.Ordinal);
    private readonly HashSet<RelationalUnit> _heldUnits = [];
    private bool _disposed;

    public RelationalTransactionManager(TimeProvider? clock = null)
        : this(clock, DefaultRetry)
    {
    }

    internal RelationalTransactionManager(TimeProvider? clock, RetrySchedule retry)
    {
        _time = clock ?? TimeProvider.System;
        _retry = retry ?? throw new ArgumentNullException(nameof(retry));
    }

    /// <summary>
    /// Begins an ambient atomic commit unit on a dedicated connection. The ambient slot is populated synchronously in
    /// the caller's flow before the first <see langword="await"/>.
    /// </summary>
    public ValueTask<IAtomicCommitScope> BeginAtomic(
        RelationalRoute route,
        IRelationalConnector connector,
        IRelationalDialect dialect,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(dialect);
        var (box, previous) = PrepareBox();
        return new ValueTask<IAtomicCommitScope>(OpenAtomicUnit(box, previous, route, connector, dialect, ct));
    }

    /// <summary>
    /// Begins an ambient held transaction unit across awaited application code, queuing per store key and acquiring
    /// any declared <see cref="IRelationalHoldLock"/> for at most <paramref name="holdWaitTimeout"/>.
    /// </summary>
    public ValueTask<IHeldTransaction> BeginHeld(
        RelationalRoute route,
        IRelationalConnector connector,
        IRelationalDialect dialect,
        TimeSpan holdWaitTimeout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(dialect);
        if (holdWaitTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(holdWaitTimeout), holdWaitTimeout, "Hold wait timeout must be positive.");
        var (box, previous) = PrepareBox();
        return new ValueTask<IHeldTransaction>(OpenHeldUnit(box, previous, route, connector, dialect, holdWaitTimeout, ct));
    }

    /// <summary>
    /// Returns the ambient unit in the current async flow when it covers <paramref name="unitKey"/>; otherwise
    /// <see langword="null"/>.
    /// </summary>
    public RelationalUnit? CurrentUnit(string unitKey)
    {
        var box = _ambientUnit.Value;
        while (box is not null && !box.Active) box = box.Previous;
        var unit = box?.Unit;
        if (unit is null) return null;
        return string.Equals(unit.Key, unitKey, StringComparison.Ordinal) ? unit : null;
    }

    private (RelationalTransactionHub.UnitBox Box, RelationalTransactionHub.UnitBox? Previous) PrepareBox()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        var box = new RelationalTransactionHub.UnitBox();
        var previous = _ambientUnit.Value;
        box.Previous = previous;
        _ambientUnit.Value = box;
        return (box, previous);
    }

    private void RestoreBox(RelationalTransactionHub.UnitBox box, RelationalTransactionHub.UnitBox? previous)
    {
        box.Active = false;
        if (ReferenceEquals(_ambientUnit.Value, box))
            _ambientUnit.Value = previous;
    }

    private async Task<IAtomicCommitScope> OpenAtomicUnit(
        RelationalTransactionHub.UnitBox box,
        RelationalTransactionHub.UnitBox? previous,
        RelationalRoute route,
        IRelationalConnector connector,
        IRelationalDialect dialect,
        CancellationToken ct)
    {
        if (route.StorageLifecycle == StorageLifecycle.Managed && route.Access == DataSourceAccess.ReadWrite &&
            route.Local is { IsInMemory: false } local)
        {
            local.EnsureDirectory(isFile: true);
        }

        try
        {
            var (connection, transaction) = await RetryTransient(
                async (_, token) =>
                {
                    var conn = await connector.Open(route, ConnectionUse.Dedicated, token).ConfigureAwait(false);
                    try
                    {
                        var tx = await connector.BeginTransaction(conn, immediate: true, token).ConfigureAwait(false);
                        return (conn, tx);
                    }
                    catch
                    {
                        await conn.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                },
                dialect,
                startedAt: null,
                budget: null,
                ct).ConfigureAwait(false);

            var unit = new RelationalUnit(
                route.UnitKey,
                connection,
                transaction,
                _ambientUnit,
                box,
                previous,
                held: null,
                commitRunner: (commit, token) => RetryTransient(
                    (_, c) => commit(c),
                    dialect,
                    startedAt: null,
                    budget: null,
                    token));
            box.Unit = unit;
            return unit;
        }
        catch
        {
            RestoreBox(box, previous);
            throw;
        }
    }

    private async Task<IHeldTransaction> OpenHeldUnit(
        RelationalTransactionHub.UnitBox box,
        RelationalTransactionHub.UnitBox? previous,
        RelationalRoute route,
        IRelationalConnector connector,
        IRelationalDialect dialect,
        TimeSpan holdWaitTimeout,
        CancellationToken ct)
    {
        if (route.StorageLifecycle == StorageLifecycle.Managed && route.Access == DataSourceAccess.ReadWrite &&
            route.Local is { IsInMemory: false } local)
        {
            local.EnsureDirectory(isFile: true);
        }

        SemaphoreSlim turn;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_holdTurns.TryGetValue(route.UnitKey, out turn!))
                _holdTurns[route.UnitKey] = turn = new SemaphoreSlim(1, 1);
        }

        var startedAt = _time.GetTimestamp();
        if (!await turn.WaitAsync(holdWaitTimeout, ct).ConfigureAwait(false))
        {
            RestoreBox(box, previous);
            throw new TimeoutException(
                $"Another held transaction in this process kept store '{route.Source}' for the whole wait timeout of {holdWaitTimeout}.");
        }

        RelationalUnit unit;
        DbConnection? connection = null;
        DbTransaction? transaction = null;
        Func<ValueTask>? releaseLock = null;
        try
        {
            var holdLock = dialect as IRelationalHoldLock;
            (connection, transaction, releaseLock) = await RetryTransient(
                async (remaining, token) =>
                {
                    var conn = await connector.Open(route, ConnectionUse.Dedicated, token).ConfigureAwait(false);
                    var acquiredLock = false;
                    try
                    {
                        var tx = await connector.BeginTransaction(conn, immediate: true, token).ConfigureAwait(false);
                        try
                        {
                            if (holdLock is not null)
                            {
                                var lockBudget = remaining is { } r && r > TimeSpan.Zero ? r : TimeSpan.FromMilliseconds(1);
                                await holdLock.Acquire(conn, tx, route.UnitKey, lockBudget, token).ConfigureAwait(false);
                                acquiredLock = true;
                            }

                            Func<ValueTask>? release = acquiredLock && holdLock is not null
                                ? () => holdLock.Release(conn, tx, route.UnitKey, CancellationToken.None)
                                : null;
                            return (conn, tx, release);
                        }
                        catch
                        {
                            if (acquiredLock && holdLock is not null)
                            {
                                try { await holdLock.Release(conn, tx, route.UnitKey, CancellationToken.None).ConfigureAwait(false); }
                                catch { /* best-effort lock cleanup after failed begin */ }
                            }
                            await tx.DisposeAsync().ConfigureAwait(false);
                            throw;
                        }
                    }
                    catch
                    {
                        await conn.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                },
                dialect,
                startedAt,
                holdWaitTimeout,
                ct).ConfigureAwait(false);

            unit = new RelationalUnit(
                route.UnitKey,
                connection,
                transaction,
                _ambientUnit,
                box,
                previous,
                new RelationalTransactionHub.HeldState(turn, holdWaitTimeout, releaseLock, Released),
                commitRunner: (commit, token) => RetryTransient(
                    (_, c) => commit(c),
                    dialect,
                    startedAt: null,
                    budget: null,
                    token));
            box.Unit = unit;
        }
        catch
        {
            RestoreBox(box, previous);
            if (transaction is not null) await transaction.DisposeAsync().ConfigureAwait(false);
            if (releaseLock is not null)
            {
                try { await releaseLock().ConfigureAwait(false); }
                catch { /* best-effort cleanup */ }
            }
            if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
            turn.Release();
            throw;
        }

        lock (_gate)
        {
            if (!_disposed)
            {
                _heldUnits.Add(unit);
                return unit;
            }
        }

        RestoreBox(box, previous);
        await unit.Abort("the host stopped").ConfigureAwait(false);
        throw new ObjectDisposedException(nameof(RelationalTransactionManager));
    }

    private async Task<TResult> RetryTransient<TResult>(
        Func<TimeSpan?, CancellationToken, Task<TResult>> action,
        IRelationalDialect dialect,
        long? startedAt,
        TimeSpan? budget,
        CancellationToken ct)
    {
        var map = dialect.Store.Failures;
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? remaining = startedAt is { } start && budget is { } b
                ? b - _time.GetElapsedTime(start)
                : null;
            try
            {
                return await action(remaining, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && map is not null)
            {
                var meaning = map.Classify(error, out _);
                if (meaning.Kind != AdapterFailureKind.Transient)
                    throw;

                var delay = _retry.Delay(attempt);
                if (delay is null)
                    throw;

                if (startedAt is { } s && budget is { } maxWait)
                {
                    var left = maxWait - _time.GetElapsedTime(s);
                    if (left <= TimeSpan.Zero || delay.Value >= left)
                        throw;
                }

                await Task.Delay(delay.Value, _time, ct).ConfigureAwait(false);
            }
        }
    }

    private Task RetryTransient(
        Func<TimeSpan?, CancellationToken, Task> action,
        IRelationalDialect dialect,
        long? startedAt,
        TimeSpan? budget,
        CancellationToken ct) =>
        RetryTransient<bool>(
            async (rem, token) =>
            {
                await action(rem, token).ConfigureAwait(false);
                return true;
            },
            dialect,
            startedAt,
            budget,
            ct);

    private void Released(RelationalUnit unit)
    {
        lock (_gate) _heldUnits.Remove(unit);
    }

    public void Dispose()
    {
        RelationalUnit[] held;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            held = _heldUnits.ToArray();
        }

        foreach (var unit in held)
            unit.Abort("the host stopped").AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        RelationalUnit[] held;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            held = _heldUnits.ToArray();
        }

        foreach (var unit in held)
            await unit.Abort("the host stopped").ConfigureAwait(false);
    }
}
