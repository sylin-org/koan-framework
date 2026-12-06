using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// A plain column this store keeps beside the JSON document so a path inside it can still be read as
/// SQL: the mapped scalar the column mirrors (written on every insert from the same encoded value the
/// document carries), or a framework-managed isolation discriminator.
/// </summary>
internal sealed record FirebirdShadowColumn(string Name, Type ClrType, bool Managed, bool Indexed = false);

/// <summary>
/// How Firebird executes schema changes over owned connections (serialized on <see cref="DdlGate"/>) or an ambient
/// <see cref="RelationalUnit"/>. Every index name, drift check, and stamp belongs to
/// <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class FirebirdDdlExecutor : IRelationalDdlExecutor
{
    private static readonly SemaphoreSlim DdlGate = new(1, 1);
    private static readonly FirebirdProvider DdlProvider = new();

    private readonly string _connectionString;
    private readonly IReadOnlyList<FirebirdShadowColumn> _shadowColumns;
    private readonly RelationalUnit? _unit;

    private FirebirdDdlExecutor(
        string connectionString,
        IReadOnlyList<FirebirdShadowColumn> shadowColumns,
        RelationalUnit? unit)
    {
        _connectionString = connectionString;
        _shadowColumns = shadowColumns;
        _unit = unit;
    }

    public static FirebirdDdlExecutor For(
        string connectionString,
        IReadOnlyList<FirebirdShadowColumn>? shadowColumns = null,
        RelationalUnit? unit = null) =>
        new(connectionString, shadowColumns ?? [], unit);

    private async Task<FbConnection> Open(CancellationToken ct)
    {
        var connection = new FbConnection(_connectionString);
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

    private async Task<FbConnection> OpenOrCreate(CancellationToken ct)
    {
        try
        {
            return await Open(ct).ConfigureAwait(false);
        }
        catch (FbException error) when (IsDatabaseAbsent(error))
        {
            FbConnection.CreateDatabase(_connectionString, pageSize: 16384, forcedWrites: true, overwrite: false);
            return await Open(ct).ConfigureAwait(false);
        }
    }

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        FbConnection? owned = null;
        if (_unit is null)
        {
            try
            {
                owned = await Open(ct).ConfigureAwait(false);
            }
            catch (FbException)
            {
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (FbConnection)_unit!.Connection;
        var transaction = (FbTransaction?)_unit?.Transaction;
        return await FirebirdProvider.DescribeCore(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var statements = FirebirdProvider.CreateTable(table, _shadowColumns);
        if (_unit is not null)
        {
            foreach (var statement in statements)
                await Execute((FbConnection)_unit.Connection, (FbTransaction)_unit.Transaction, statement.Text, ct)
                    .ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
            foreach (var statement in statements)
                await Execute(connection, transaction: null, statement.Text, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
    {
        var sql = FirebirdProvider.AddColumnStatement(table, column).Text;
        if (_unit is not null)
        {
            await Execute((FbConnection)_unit.Connection, (FbTransaction)_unit.Transaction, sql, ct)
                .ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await Open(ct).ConfigureAwait(false);
            await Execute(connection, transaction: null, sql, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        if (_unit is not null)
        {
            await CreateIndexCore(
                (FbConnection)_unit.Connection,
                (FbTransaction)_unit.Transaction,
                table,
                index,
                replace,
                ct).ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
            await CreateIndexCore(connection, transaction: null, table, index, replace, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default)
    {
        if (_unit is not null)
        {
            if (await IndexOwner((FbConnection)_unit.Connection, (FbTransaction)_unit.Transaction, index.Value, ct)
                    .ConfigureAwait(false) is not null)
                await Execute((FbConnection)_unit.Connection, (FbTransaction)_unit.Transaction, DdlProvider.DropIndex(table, index).Text, ct)
                    .ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await Open(ct).ConfigureAwait(false);
            if (await IndexOwner(connection, transaction: null, index.Value, ct).ConfigureAwait(false) is not null)
                await Execute(connection, transaction: null, DdlProvider.DropIndex(table, index).Text, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        FbConnection? owned = null;
        if (_unit is null)
        {
            try
            {
                owned = await Open(ct).ConfigureAwait(false);
            }
            catch (FbException)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        await using var _ = owned;
        return await RelationalStampStore.ReadStamps(
            owned ?? (FbConnection)_unit!.Connection,
            (FbTransaction?)_unit?.Transaction,
            DdlProvider,
            DdlProvider,
            schema,
            slots,
            ct).ConfigureAwait(false);
    }

    public async Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default)
    {
        if (_unit is not null)
        {
            await RelationalStampStore.WriteStamp(
                (FbConnection)_unit.Connection,
                (FbTransaction)_unit.Transaction,
                DdlProvider,
                DdlProvider,
                schema,
                slot,
                stamp,
                ct).ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
            await RelationalStampStore.WriteStamp(
                connection,
                transaction: null,
                DdlProvider,
                DdlProvider,
                schema,
                slot,
                stamp,
                ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    private static async Task CreateIndexCore(
        FbConnection connection,
        FbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace,
        CancellationToken ct)
    {
        var owner = await IndexOwner(connection, transaction, index.Name, ct).ConfigureAwait(false);
        if (owner is not null)
        {
            if (!string.Equals(owner, table.Name, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Index '{index.Name}' for {table} was not created: Firebird index names are database-wide, and " +
                    $"'{index.Name}' already belongs to table '{owner}'.");
            if (!replace) return;

            await Execute(
                connection,
                transaction,
                DdlProvider.DropIndex(
                    table,
                    index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text,
                ct).ConfigureAwait(false);
        }

        await Execute(
            connection,
            transaction,
            DdlProvider.CreateIndex(table, index).Text,
            ct).ConfigureAwait(false);
    }

    private static async Task<string?> IndexOwner(
        FbConnection connection,
        FbTransaction? transaction,
        string indexName,
        CancellationToken ct)
    {
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = "SELECT TRIM(RDB$RELATION_NAME) FROM RDB$INDICES WHERE TRIM(RDB$INDEX_NAME) = @name";
        command.Parameters.Add("@name", indexName);
        return (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string)?.TrimEnd();
    }

    internal static string ColumnFor(RelationalTableDefinition table, RelationalIndexPart part) =>
        FirebirdProvider.ColumnFor(table, part);

    private static FbCommand CreateCommand(FbConnection connection, FbTransaction? transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        return command;
    }

    private static async Task Execute(FbConnection connection, FbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static bool IsDatabaseAbsent(FbException error) =>
        error.ErrorCode == 335544344;

    internal static string StoreTypeOf(Type clrType, bool identity, bool structured, bool indexed = false) =>
        FirebirdProvider.StoreTypeOf(clrType, identity, structured, indexed);
}
