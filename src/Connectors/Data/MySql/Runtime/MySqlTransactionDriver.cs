using System.Data;
using System.Data.Common;
using System.Globalization;
using Koan.Data.Connector.MySql.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational.Transactions;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// Store-specific transaction mechanics for <see cref="RelationalTransactionHub"/> over MySQL/MariaDB: dedicated
/// unpooled connections for atomic and held transactions, and cross-process advisory serialization via
/// <c>GET_LOCK</c> / <c>RELEASE_LOCK</c>.
/// </summary>
internal sealed class MySqlTransactionDriver : IRelationalTransactionDriver
{
    public TimeSpan HoldWaitTimeout => TimeSpan.FromSeconds(30);

    public string ResolveUnitKey(string connectionString, string source)
    {
        var normalized = MySqlConnectionStrings.Normalize(connectionString).ConnectionString;
        // SHA-256 hex digest is exactly 64 chars, fitting MySQL's 64-char user lock name limit.
        return DataSourceRegistry.IdentityOf($"{Constants.Provider}\n{normalized}");
    }

    public async Task<DbConnection> OpenDedicatedConnection(string connectionString, string source, CancellationToken ct)
    {
        var builder = MySqlConnectionStrings.Normalize(connectionString);
        builder.Pooling = false;
        var connection = new MySqlConnection(builder.ConnectionString);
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
        var mysql = (MySqlConnection)connection;
        var timeoutSec = Math.Max(0, (int)Math.Ceiling(waitTimeout.TotalSeconds));
        await using (var lockCommand = mysql.CreateCommand())
        {
            lockCommand.CommandText = "SELECT GET_LOCK(@key, @timeoutSec)";
            lockCommand.Parameters.AddWithValue("key", unitKey);
            lockCommand.Parameters.AddWithValue("timeoutSec", timeoutSec);
            var acquired = await lockCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (acquired is null or DBNull || Convert.ToInt64(acquired, CultureInfo.InvariantCulture) != 1L)
                throw CreateHoldTimeoutException(waitTimeout);
        }

        try
        {
            var transaction = await mysql.BeginTransactionAsync(ct).ConfigureAwait(false);
            return (transaction, () => ReleaseUserLock(mysql, unitKey));
        }
        catch
        {
            await ReleaseUserLock(mysql, unitKey).ConfigureAwait(false);
            throw;
        }
    }

    public Exception CreateHoldTimeoutException(TimeSpan waitTimeout) =>
        new TimeoutException($"Another held transaction kept the MySQL database for the wait timeout of {waitTimeout}.");

    private static async ValueTask ReleaseUserLock(MySqlConnection connection, string unitKey)
    {
        if (connection.State != ConnectionState.Open) return;
        try
        {
            await using var release = connection.CreateCommand();
            release.CommandText = "SELECT RELEASE_LOCK(@key)";
            release.Parameters.AddWithValue("key", unitKey);
            await release.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (MySqlException) { }
    }
}
