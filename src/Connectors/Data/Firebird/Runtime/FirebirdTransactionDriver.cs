using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Connector.Firebird.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// Store-specific transaction mechanics for <see cref="RelationalTransactionHub"/> over Firebird: dedicated unpooled
/// connections for atomic and held transactions with <c>Concurrency | Write | Wait</c> snapshot locking.
/// </summary>
internal sealed class FirebirdTransactionDriver : IRelationalTransactionDriver
{
    public TimeSpan HoldWaitTimeout => TimeSpan.FromSeconds(30);

    public string ResolveUnitKey(string connectionString, string source)
    {
        var normalized = FirebirdConnectionStrings.Normalize(connectionString).ConnectionString;
        return DataSourceRegistry.IdentityOf($"{Constants.Provider}\n{normalized}");
    }

    public async Task<DbConnection> OpenDedicatedConnection(string connectionString, string source, CancellationToken ct)
    {
        var builder = FirebirdConnectionStrings.Normalize(connectionString);
        builder.Pooling = false;
        var connection = new FbConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<DbTransaction> BeginAtomicTransaction(DbConnection connection, CancellationToken ct) =>
        await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

    public async Task<(DbTransaction Transaction, Func<ValueTask>? ReleaseLock)> BeginHeldTransaction(
        DbConnection connection,
        string unitKey,
        TimeSpan waitTimeout,
        CancellationToken ct)
    {
        var options = new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Concurrency | FbTransactionBehavior.Write | FbTransactionBehavior.Wait,
            WaitTimeout = waitTimeout
        };
        var transaction = await ((FbConnection)connection).BeginTransactionAsync(options, ct).ConfigureAwait(false);
        return (transaction, null);
    }

    public Exception CreateHoldTimeoutException(TimeSpan waitTimeout) =>
        new TimeoutException($"Another held transaction kept the Firebird database for the wait timeout of {waitTimeout}.");
}
