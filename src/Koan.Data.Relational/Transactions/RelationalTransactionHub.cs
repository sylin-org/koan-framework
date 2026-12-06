using System.Data.Common;
using Koan.Data.Abstractions.Transactions;

namespace Koan.Data.Relational.Transactions;

/// <summary>
/// Manages ambient atomic commit units and serialized held transactions for relational connectors, preserving the
/// AsyncLocal unit flow, per-store hold turn queue, per-unit operation serialization, rollback callbacks, and
/// host-disposal abort semantics (DATA-0158, DATA-0166).
/// </summary>
public sealed class RelationalTransactionHub : IAsyncDisposable, IDisposable
{
    private readonly IRelationalTransactionDriver _driver;
    private readonly AsyncLocal<UnitBox?> _ambientUnit = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, SemaphoreSlim> _holdTurns = new(StringComparer.Ordinal);
    private readonly HashSet<RelationalUnit> _heldUnits = [];
    private bool _disposed;

    public RelationalTransactionHub(IRelationalTransactionDriver driver)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
    }

    /// <summary>
    /// Begins an ambient atomic commit unit for <paramref name="connectionString"/> and <paramref name="source"/>.
    /// The ambient slot is populated synchronously in the caller's flow before the first await.
    /// </summary>
    public ValueTask<IAtomicCommitScope> BeginAtomicUnit(string connectionString, string source, CancellationToken ct = default)
    {
        var (box, previous, key) = PrepareUnit(connectionString, source);
        return new ValueTask<IAtomicCommitScope>(OpenAtomicUnit(box, previous, key, connectionString, source, ct));
    }

    /// <summary>
    /// Begins an ambient held transaction unit across awaited application code, queuing behind any active hold on
    /// the same store key for at most <see cref="IRelationalTransactionDriver.HoldWaitTimeout"/>.
    /// </summary>
    public ValueTask<IHeldTransaction> BeginHeldUnit(string connectionString, string source, CancellationToken ct = default)
    {
        var (box, previous, key) = PrepareUnit(connectionString, source);
        return new ValueTask<IHeldTransaction>(OpenHeldUnit(box, previous, key, connectionString, source, ct));
    }

    /// <summary>
    /// Returns the ambient transaction unit for the current flow if it matches the target store key; otherwise
    /// <see langword="null"/>.
    /// </summary>
    public RelationalUnit? CurrentUnit(string connectionString, string source)
    {
        var box = _ambientUnit.Value;
        while (box is not null && !box.Active) box = box.Previous;
        var unit = box?.Unit;
        if (unit is null) return null;
        var key = _driver.ResolveUnitKey(connectionString, source);
        return string.Equals(unit.Key, key, StringComparison.Ordinal) ? unit : null;
    }

    private (UnitBox Box, UnitBox? Previous, string Key) PrepareUnit(string connectionString, string source)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        var key = _driver.ResolveUnitKey(connectionString, source);
        var box = new UnitBox();
        var previous = _ambientUnit.Value;
        box.Previous = previous;
        _ambientUnit.Value = box;
        return (box, previous, key);
    }

    private async Task<IAtomicCommitScope> OpenAtomicUnit(
        UnitBox box,
        UnitBox? previous,
        string key,
        string connectionString,
        string source,
        CancellationToken ct)
    {
        DbConnection? connection = null;
        try
        {
            connection = await _driver.OpenDedicatedConnection(connectionString, source, ct).ConfigureAwait(false);
            var transaction = await _driver.BeginAtomicTransaction(connection, ct).ConfigureAwait(false);
            var unit = new RelationalUnit(
                key,
                connection,
                transaction,
                _ambientUnit,
                box,
                previous,
                held: null);
            box.Unit = unit;
            return unit;
        }
        catch
        {
            box.Active = false;
            if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IHeldTransaction> OpenHeldUnit(
        UnitBox box,
        UnitBox? previous,
        string key,
        string connectionString,
        string source,
        CancellationToken ct)
    {
        var bound = _driver.HoldWaitTimeout;
        SemaphoreSlim turn;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_holdTurns.TryGetValue(key, out turn!))
                _holdTurns[key] = turn = new SemaphoreSlim(1, 1);
        }

        if (!await turn.WaitAsync(bound, ct).ConfigureAwait(false))
        {
            box.Active = false;
            throw _driver.CreateHoldTimeoutException(bound);
        }

        RelationalUnit unit;
        DbConnection? connection = null;
        try
        {
            connection = await _driver.OpenDedicatedConnection(connectionString, source, ct).ConfigureAwait(false);
            var (transaction, releaseLock) = await _driver.BeginHeldTransaction(connection, key, bound, ct)
                .ConfigureAwait(false);
            unit = new RelationalUnit(
                key,
                connection,
                transaction,
                _ambientUnit,
                box,
                previous,
                new HeldState(turn, bound, releaseLock, Released));
            box.Unit = unit;
        }
        catch
        {
            box.Active = false;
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

        box.Unit = null;
        box.Active = false;
        await unit.Abort("the host stopped").ConfigureAwait(false);
        throw new ObjectDisposedException(nameof(RelationalTransactionHub));
    }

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
    private readonly AsyncLocal<RelationalTransactionHub.UnitBox?> _ambientUnit;
    private readonly RelationalTransactionHub.UnitBox _box;
    private readonly RelationalTransactionHub.UnitBox? _previous;
    private readonly RelationalTransactionHub.HeldState? _held;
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
        AsyncLocal<RelationalTransactionHub.UnitBox?> ambientUnit,
        RelationalTransactionHub.UnitBox box,
        RelationalTransactionHub.UnitBox? previous,
        RelationalTransactionHub.HeldState? held,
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
    public async ValueTask<RelationalTransactionHub.Turn> Enter(CancellationToken ct)
    {
        if (_held is null) return default;
        if (!await _held.Operations.WaitAsync(_held.OperationBound, ct).ConfigureAwait(false))
            throw new InvalidOperationException(
                $"An operation waited {_held.OperationBound} for its turn on a held transaction. A hold runs one operation " +
                "at a time; an operation started from inside another, such as a batch's mutate callback, can never get its turn.");
        if (Volatile.Read(ref _finishing) == 0) return new RelationalTransactionHub.Turn(_held.Operations);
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
