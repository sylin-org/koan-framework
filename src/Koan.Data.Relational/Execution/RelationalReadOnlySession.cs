using System.Data.Common;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Single layer-owned read-only session opener (Rel §5, RL7). Joins an active held unit safely (toggling
/// connection read-only state via <see cref="IRelationalDialect.ReadOnlyBegin"/>/<see cref="IRelationalDialect.ReadOnlyEnd"/>
/// or isolating via savepoint) or opens a dedicated unpooled connection so read-only session state never leaks into
/// the connector's shared pool.
/// </summary>
internal static class RelationalReadOnlySession
{
    public static async Task<RelationalSession> Open(
        RelationalRoute route,
        IRelationalConnector connector,
        IRelationalDialect dialect,
        RelationalTransactionManager transactions,
        Func<object?, object?> normalizeParam,
        CancellationToken ct)
    {
        if (transactions.CurrentUnit(route.UnitKey) is { } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                if (!string.IsNullOrEmpty(dialect.ReadOnlyBegin) && !string.IsNullOrEmpty(dialect.ReadOnlyEnd))
                {
                    await ExecuteStatement(unit.Connection, unit.Transaction, dialect, normalizeParam, dialect.ReadOnlyBegin, ct)
                        .ConfigureAwait(false);
                    var endSql = dialect.ReadOnlyEnd!;
                    return new RelationalSession(
                        unit.Connection,
                        unit.Transaction,
                        ownedConnection: false,
                        inCallerTransaction: true,
                        ownedTransaction: false,
                        turn: turn,
                        onDisposeAsync: () => new ValueTask(
                            ExecuteStatement(unit.Connection, unit.Transaction, dialect, normalizeParam, endSql, CancellationToken.None)));
                }

                if (dialect is IRelationalSavepoints savepoints)
                {
                    const string savepoint = "koan_ro";
                    await ExecuteStatement(unit.Connection, unit.Transaction, dialect, normalizeParam, savepoints.Save(savepoint), ct)
                        .ConfigureAwait(false);
                    return new RelationalSession(
                        unit.Connection,
                        unit.Transaction,
                        ownedConnection: false,
                        inCallerTransaction: true,
                        ownedTransaction: false,
                        turn: turn,
                        onDisposeAsync: async () =>
                        {
                            try
                            {
                                await ExecuteStatement(unit.Connection, unit.Transaction, dialect, normalizeParam,
                                    savepoints.RollbackTo(savepoint), CancellationToken.None).ConfigureAwait(false);
                                if (savepoints.Release(savepoint) is { } releaseSql)
                                    await ExecuteStatement(unit.Connection, unit.Transaction, dialect, normalizeParam,
                                        releaseSql, CancellationToken.None).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is DbException or InvalidOperationException)
                            {
                                // Preserve the outer transaction's abort state if savepoint cleanup fails.
                            }
                        });
                }

                return new RelationalSession(
                    unit.Connection,
                    unit.Transaction,
                    ownedConnection: false,
                    inCallerTransaction: true,
                    turn: turn);
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }

        // Unpooled dedicated connection ensures session-level read-only pragmas/transactions never pollute pooled state.
        var connection = await connector.Open(route, ConnectionUse.Dedicated, ct).ConfigureAwait(false);
        DbTransaction? transaction = null;
        try
        {
            if (dialect.ReadOnlyRequiresTransaction)
                transaction = await connector.BeginTransaction(connection, immediate: false, ct).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(dialect.ReadOnlyBegin))
                await ExecuteStatement(connection, transaction, dialect, normalizeParam, dialect.ReadOnlyBegin, ct)
                    .ConfigureAwait(false);

            Func<ValueTask>? cleanup = null;
            if (transaction is null &&
                !dialect.ReadOnlyRequiresTransaction &&
                !string.IsNullOrEmpty(dialect.ReadOnlyBegin) &&
                string.IsNullOrEmpty(dialect.ReadOnlyEnd))
            {
                cleanup = async () =>
                {
                    try
                    {
                        await ExecuteStatement(connection, transaction: null, dialect, normalizeParam, "ROLLBACK", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch (DbException)
                    {
                        // Connection already aborted/closed its read-only transaction.
                    }
                };
            }
            else if (transaction is not null && string.IsNullOrEmpty(dialect.ReadOnlyBegin))
            {
                cleanup = async () =>
                {
                    try
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is DbException or InvalidOperationException)
                    {
                        // Preserve original failure when the server already aborted the transaction.
                    }
                };
            }

            return new RelationalSession(
                connection,
                transaction,
                ownedConnection: true,
                inCallerTransaction: false,
                ownedTransaction: transaction is not null,
                onDisposeAsync: cleanup);
        }
        catch
        {
            if (transaction is not null) await transaction.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static Task ExecuteStatement(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        Func<object?, object?> normalizeParam,
        string sql,
        CancellationToken ct) =>
        AdoCommands.Execute(
            connection,
            sql,
            parameters: null,
            transaction,
            ct,
            dialect.ParameterPrefix(),
            dialect.StripParameterSigil,
            normalizeParam);
}
