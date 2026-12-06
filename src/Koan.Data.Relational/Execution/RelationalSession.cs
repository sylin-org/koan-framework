using System.Data.Common;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// A connection, optional transaction, and held-turn/fence lifetime for one repository operation. Disposing closes
/// only resources owned by this session and always releases any held-transaction turn.
/// </summary>
public readonly struct RelationalSession : IAsyncDisposable
{
    private readonly bool _ownedConnection;
    private readonly bool _ownedTransaction;
    private readonly RelationalTransactionManager.Turn _turn;
    private readonly Func<ValueTask>? _onDisposeAsync;

    public RelationalSession(
        DbConnection connection,
        DbTransaction? transaction,
        bool ownedConnection,
        bool inCallerTransaction,
        bool ownedTransaction = false,
        RelationalTransactionManager.Turn turn = default,
        Func<ValueTask>? onDisposeAsync = null)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Transaction = transaction;
        _ownedConnection = ownedConnection;
        InCallerTransaction = inCallerTransaction;
        _ownedTransaction = ownedTransaction;
        _turn = turn;
        _onDisposeAsync = onDisposeAsync;
    }

    public DbConnection Connection { get; }
    public DbTransaction? Transaction { get; }
    public bool InCallerTransaction { get; }

    public RelationalSession WithTransaction(DbTransaction? transaction) =>
        new(Connection, transaction, ownedConnection: false, InCallerTransaction, ownedTransaction: false);

    public DbCommand CreateCommand()
    {
        var command = Connection.CreateCommand();
        command.Transaction = Transaction;
        return command;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            try
            {
                if (_onDisposeAsync is not null)
                    await _onDisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    if (_ownedTransaction && Transaction is not null)
                        await Transaction.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (_ownedConnection)
                        await Connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _turn.Dispose();
        }
    }
}

/// <summary>
/// A local transaction started for a multi-statement operation, or a savepoint inside an ambient caller
/// transaction so a failure undoes only the operation while the outer transaction continues.
/// </summary>
public sealed class RelationalOperationTransaction : IAsyncDisposable
{
    private readonly DbConnection _connection;
    private readonly IRelationalDialect _dialect;
    private readonly bool _ownedTransaction;
    private readonly string? _savepoint;
    private bool _released;

    internal RelationalOperationTransaction(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        bool ownedTransaction,
        string? savepoint)
    {
        _connection = connection;
        Transaction = transaction;
        _dialect = dialect;
        _ownedTransaction = ownedTransaction;
        _savepoint = savepoint;
    }

    public DbTransaction? Transaction { get; }

    public async Task Commit(CancellationToken ct = default)
    {
        if (_ownedTransaction)
        {
            if (Transaction is not null)
                await Transaction.CommitAsync(ct).ConfigureAwait(false);
            return;
        }

        if (_savepoint is not null)
        {
            if (_dialect is IRelationalSavepoints savepoints && savepoints.Release(_savepoint) is { } releaseSql)
            {
                await AdoCommands.Execute(
                    _connection,
                    releaseSql,
                    parameters: null,
                    Transaction,
                    ct,
                    _dialect.ParameterPrefix(),
                    _dialect.StripParameterSigil,
                    NormalizeParameter).ConfigureAwait(false);
            }
            _released = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_ownedTransaction)
        {
            if (Transaction is not null)
                await Transaction.DisposeAsync().ConfigureAwait(false);
            return;
        }

        if (_savepoint is null || _released || _dialect is not IRelationalSavepoints savepoints) return;
        try
        {
            await AdoCommands.Execute(
                _connection,
                savepoints.RollbackTo(_savepoint),
                parameters: null,
                Transaction,
                CancellationToken.None,
                _dialect.ParameterPrefix(),
                _dialect.StripParameterSigil,
                NormalizeParameter).ConfigureAwait(false);

            if (savepoints.Release(_savepoint) is { } releaseSql)
            {
                await AdoCommands.Execute(
                    _connection,
                    releaseSql,
                    parameters: null,
                    Transaction,
                    CancellationToken.None,
                    _dialect.ParameterPrefix(),
                    _dialect.StripParameterSigil,
                    NormalizeParameter).ConfigureAwait(false);
            }
        }
        catch (DbException)
        {
            // When the engine aborts the outer transaction on failure, the savepoint is already gone; preserve
            // the operation's original exception rather than masking it.
        }
    }

    private object? NormalizeParameter(object? value) =>
        value is null or DBNull or ISqlParameterValue ? value : _dialect.Bind(value, value.GetType());
}
