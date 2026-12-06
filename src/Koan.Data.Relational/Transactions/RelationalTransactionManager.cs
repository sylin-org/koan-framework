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
    private readonly AsyncLocal<UnitBox?> _ambientUnit = new();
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

    private (UnitBox Box, UnitBox? Previous) PrepareBox()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        var box = new UnitBox();
        var previous = _ambientUnit.Value;
        box.Previous = previous;
        _ambientUnit.Value = box;
        return (box, previous);
    }

    private void RestoreBox(UnitBox box, UnitBox? previous)
    {
        box.Active = false;
        if (ReferenceEquals(_ambientUnit.Value, box))
            _ambientUnit.Value = previous;
    }

    private async Task<IAtomicCommitScope> OpenAtomicUnit(
        UnitBox box,
        UnitBox? previous,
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
        UnitBox box,
        UnitBox? previous,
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
                new HeldState(turn, holdWaitTimeout, releaseLock, Released),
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

    internal sealed class UnitBox
    {
        public RelationalUnit? Unit;
        public UnitBox? Previous;
        public bool Active = true;
    }

    internal sealed record HeldState(
        SemaphoreSlim HoldTurn,
        TimeSpan OperationBound,
        Func<ValueTask>? ReleaseLock,
        Action<RelationalUnit> Released)
    {
        public SemaphoreSlim Operations { get; } = new(1, 1);
    }

    /// <summary>An operation's turn on a held unit; the default value represents no lock.</summary>
    public readonly struct Turn : IDisposable
    {
        private readonly SemaphoreSlim? _operations;

        internal Turn(SemaphoreSlim? operations) => _operations = operations;

        public void Dispose() => _operations?.Release();
    }
}

/// <summary>
/// One native transaction and connection shared by every operation of an atomic commit or a held transaction.
/// </summary>
public sealed class RelationalUnit : IHeldTransaction
{
    private readonly string _key;
    private readonly DbConnection _connection;
    private readonly DbTransaction _transaction;
    private readonly AsyncLocal<RelationalTransactionManager.UnitBox?> _ambientUnit;
    private readonly RelationalTransactionManager.UnitBox _box;
    private readonly RelationalTransactionManager.UnitBox? _previous;
    private readonly RelationalTransactionManager.HeldState? _held;
    private readonly Dictionary<string, Action> _undo = new(StringComparer.Ordinal);
    private readonly Func<Func<CancellationToken, Task>, CancellationToken, Task>? _commitRunner;
    private bool _committed;
    private int _finishing;
    private int _released;
    private volatile string? _endedBecause;

    internal RelationalUnit(
        string key,
        DbConnection connection,
        DbTransaction transaction,
        AsyncLocal<RelationalTransactionManager.UnitBox?> ambientUnit,
        RelationalTransactionManager.UnitBox box,
        RelationalTransactionManager.UnitBox? previous,
        RelationalTransactionManager.HeldState? held,
        Func<Func<CancellationToken, Task>, CancellationToken, Task>? commitRunner = null)
    {
        _key = key;
        _connection = connection;
        _transaction = transaction;
        _ambientUnit = ambientUnit;
        _box = box;
        _previous = previous;
        _held = held;
        _commitRunner = commitRunner;
    }

    public string Key => _key;
    public DbConnection Connection => _connection;
    public DbTransaction Transaction => _transaction;
    public bool IsHeld => _held is not null;
    public string? EndedBecause => _endedBecause;

    /// <summary>
    /// Registers an idempotent rollback callback keyed by <paramref name="target"/> (e.g., schema readiness invalidation).
    /// </summary>
    public void OnRollback(string target, Action undo)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(undo);
        lock (_undo) _undo.TryAdd(target, undo);
    }

    /// <summary>
    /// Takes this operation's serialized turn on a held unit (or returns an empty turn immediately for an atomic unit).
    /// </summary>
    public async ValueTask<RelationalTransactionManager.Turn> Enter(CancellationToken ct)
    {
        if (_held is null) return default;
        if (!await _held.Operations.WaitAsync(_held.OperationBound, ct).ConfigureAwait(false))
            throw new InvalidOperationException(
                $"An operation waited {_held.OperationBound} for its turn on a held transaction. A hold runs one operation " +
                "at a time; an operation started from inside another, such as a batch's mutate callback, can never get its turn.");
        if (Volatile.Read(ref _finishing) == 0) return new RelationalTransactionManager.Turn(_held.Operations);
        _held.Operations.Release();
        throw new InvalidOperationException(
            $"The held transaction has ended{(_endedBecause is { } reason ? $": {reason}" : "")}, so this operation cannot join it.");
    }

    public async Task Commit(CancellationToken ct)
    {
        if (_held is null)
        {
            if (_commitRunner is not null)
                await _commitRunner(token => _transaction.CommitAsync(token), ct).ConfigureAwait(false);
            else
                await _transaction.CommitAsync(ct).ConfigureAwait(false);
            _committed = true;
            return;
        }

        await _held.Operations.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Cancellation is honoured up to here; once native commit begins it runs to completion (IHeldTransaction).
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _finishing, 1) != 0)
                throw new InvalidOperationException(
                    $"The held transaction has ended{(_endedBecause is { } reason ? $": {reason}" : "")}, so it cannot commit.");
            if (_commitRunner is not null)
                await _commitRunner(token => _transaction.CommitAsync(token), CancellationToken.None).ConfigureAwait(false);
            else
                await _transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            _committed = true;
        }
        finally
        {
            _held.Operations.Release();
        }
    }

    public async ValueTask Abort(string reason)
    {
        if (_held is not null) await _held.Operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _finishing, 1) != 0) return;
            _endedBecause = reason;
            ForgetRolledBackSchema();
            await Release().ConfigureAwait(false);
        }
        finally
        {
            _held?.Operations.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        // Leave the ambient first, synchronously, so no following operation in this flow joins a closed unit.
        _box.Unit = null;
        _box.Active = false;
        if (ReferenceEquals(_ambientUnit.Value, _box)) _ambientUnit.Value = _previous;
        return _held is null ? Finish() : FinishAfterOperationInFlight();
    }

    private ValueTask Finish()
    {
        if (!_committed) ForgetRolledBackSchema();
        Interlocked.Exchange(ref _finishing, 1);
        return Release();
    }

    private async ValueTask FinishAfterOperationInFlight()
    {
        await _held!.Operations.WaitAsync().ConfigureAwait(false);
        try
        {
            await Finish().ConfigureAwait(false);
        }
        finally
        {
            _held.Operations.Release();
        }
    }

    private void ForgetRolledBackSchema()
    {
        Action[] undo;
        lock (_undo)
        {
            undo = _undo.Values.ToArray();
            _undo.Clear();
        }
        foreach (var action in undo) action();
    }

    private async ValueTask Release()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        try
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (_held?.ReleaseLock is { } releaseLock)
                    await releaseLock().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await _connection.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (_held is not null)
                    {
                        _held.Released(this);
                        _held.HoldTurn.Release();
                    }
                }
            }
        }
    }
}
