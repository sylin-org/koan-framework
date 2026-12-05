using System.Globalization;
using FirebirdSql.Data.FirebirdClient;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Connector.Firebird.Infrastructure;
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
/// How Firebird spells a table, a column and its system catalog. Every decision behind these words
/// belongs to the schema orchestrator; this speaks over connections it owns (or the ambient
/// <see cref="RelationalUnit"/>) for the duration of one schema operation.
///
/// <para>Firebird has no information_schema. The RDB$ system tables hold catalog truth: relation
/// names in RDB$RELATIONS, columns in RDB$RELATION_FIELDS joined to RDB$FIELDS for the physical
/// type, and key membership in RDB$RELATION_CONSTRAINTS joined to RDB$INDEX_SEGMENTS. Like the
/// SQLite and DuckDB siblings, this store reports which columns exist and declines to compare their
/// definitions — a store type a CLR type cannot see is exactly the comparison it must not fake.</para>
///
/// <para>The database itself is a file on the server. Describing never creates: an absent file
/// refuses the open (isc_io_error, 335544344) and is reported as an unreachable database. Only the
/// provisioning path, which the orchestrator reaches under explicit managed lifecycle consent, may
/// call <see cref="FbConnection.CreateDatabase"/> — and it does so before the first table DDL.</para>
/// </summary>
internal sealed class FirebirdDdlExecutor : IRelationalDdlExecutor
{
    /// <summary>
    /// Firebird's DDL is transactional: two schema statements racing on one database conflict on the
    /// system relations and surface as "update conflicts with concurrent update". Concurrent first-use
    /// of two entities hits exactly that, so schema work on this store serializes — it is rare,
    /// once-per-table work, and one writer is the honest cost of a transactional catalog.
    /// </summary>
    private static readonly SemaphoreSlim DdlGate = new(1, 1);

    private static readonly CompositionPolicy IndexNamePolicy =
        new("_", VerbatimParticleFormatter.Instance, Constants.MaxIdentifierBytes);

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

    /// <summary>
    /// Firebird holds no JSON functions, so paths inside the entity document cannot be read back out
    /// of it with SQL. This store therefore realizes them as plain shadow columns — written on every
    /// insert alongside the document and read by filters as flat columns — so scalar filters, sorts
    /// and indexes are still enforced at the store, and an isolation discriminator never degrades to
    /// an in-memory residual.
    /// </summary>
    public static FirebirdDdlExecutor For(
        string connectionString,
        IReadOnlyList<FirebirdShadowColumn>? shadowColumns = null,
        RelationalUnit? unit = null) =>
        new(connectionString, shadowColumns ?? [], unit);

    internal static string IndexName(RelationalIndexDefinition index) =>
        IdentifierComposer.Compose(index.Name, [], IndexNamePolicy);

    /// <summary>Opens a connection for a schema operation, refusing to create a missing database file.</summary>
    private async Task<FbConnection> Open(CancellationToken ct)
    {
        var connection = new FbConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch (FbException)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Provisioning consent reached the executor. Creates the database file when absent — a managed
    /// lifecycle action the source policy has already authorized — then returns an open connection.
    /// </summary>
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
        CancellationToken ct = default)
    {
        var parts = index.Parts.Select(part => ColumnFor(table, part)).ToArray();
        var name = IndexName(index);

        if (_unit is not null)
        {
            await CreateIndexCore(
                (FbConnection)_unit.Connection,
                (FbTransaction)_unit.Transaction,
                table,
                index,
                name,
                parts,
                ct).ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
            await CreateIndexCore(connection, transaction: null, table, index, name, parts, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task<RelationalIndexState?> FindIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        var name = IndexName(index);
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
        await using var probe = CreateCommand(connection, transaction);
        probe.CommandText = """
            SELECT COUNT(s.RDB$FIELD_NAME)
              FROM RDB$INDICES i
              JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = i.RDB$INDEX_NAME
             WHERE TRIM(i.RDB$INDEX_NAME) = @name
               AND TRIM(i.RDB$RELATION_NAME) = @table
            """;
        probe.Parameters.Add("@name", name);
        probe.Parameters.Add("@table", table.Name);
        var count = Convert.ToInt32(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (count == 0) return null;
        return new RelationalIndexState(name, $"DROP INDEX {FirebirdProvider.QuoteIdentifier(name)};");
    }

    private static async Task CreateIndexCore(
        FbConnection connection,
        FbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        string name,
        string[] parts,
        CancellationToken ct)
    {
        // Firebird has no CREATE INDEX IF NOT EXISTS, so existence is a question asked first against RDB$INDICES
        // using TRIM(RDB$INDEX_NAME) because Firebird 5 uses CHAR(63).
        await using (var probe = CreateCommand(connection, transaction))
        {
            probe.CommandText = """
                SELECT i.RDB$RELATION_NAME, COALESCE(i.RDB$UNIQUE_FLAG, 0), COUNT(s.RDB$FIELD_NAME)
                  FROM RDB$INDICES i
                  LEFT JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = i.RDB$INDEX_NAME
                 WHERE TRIM(i.RDB$INDEX_NAME) = @name
                 GROUP BY i.RDB$RELATION_NAME, i.RDB$UNIQUE_FLAG
                """;
            probe.Parameters.Add("@name", name);
            await using var reader = await probe.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var owner = reader.GetString(0).TrimEnd();
                var existingUnique = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture) == 1;
                var existingKeys = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                if (!string.Equals(owner, table.Name, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"Index '{index.Name}' for {table} was not created: Firebird index names are database-wide, and " +
                        $"'{name}' already belongs to table '{owner}'.");
                if (index.Unique != existingUnique)
                    throw new InvalidOperationException(
                        $"Index '{index.Name}' for {table} declares Unique={index.Unique}, but the existing Firebird index " +
                        $"'{name}' on that table has Unique={existingUnique}. Resolve the difference with an explicit migration; " +
                        "Koan does not drop or replace existing indexes.");
                if (existingKeys != index.Parts.Count)
                    throw new InvalidOperationException(
                        $"Index '{index.Name}' for {table} declares {index.Parts.Count} key(s), but the existing Firebird index " +
                        $"'{name}' on that table has {existingKeys}. Resolve the difference with an explicit migration; " +
                        "Koan does not drop or replace existing indexes.");
                return;
            }
        }

        await Execute(
            connection,
            transaction,
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {FirebirdProvider.QuoteIdentifier(name)} " +
            $"ON {FirebirdProvider.QuoteIdentifier(table.Name)} ({string.Join(", ", parts)})",
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The physical column an index part covers. A flat part names its own column; a top-level scalar
    /// of the document is served by the shadow column reads resolve through; anything deeper has no
    /// column and no expression route (Firebird indexes only columns), so it is refused explicitly.
    /// </summary>
    internal static string ColumnFor(RelationalTableDefinition table, RelationalIndexPart part)
    {
        if (part.Path.IsNested)
        {
            if (part.Path.Segments.Count > 1)
                throw new NotSupportedException(
                    $"Index part '{part.Path}' for {table} has {part.Path.Segments.Count} segments and no top-level " +
                    "shadow column. Firebird mirrors only single-segment scalars into shadow columns and cannot index " +
                    "nested multi-segment paths.");
            return FirebirdProvider.QuoteIdentifier(part.Path.Segments[0]);
        }

        var column = table.Columns.FirstOrDefault(value =>
            string.Equals(value.Name, part.Path.Name, StringComparison.Ordinal));
        return column is null
            ? throw new InvalidOperationException(
                $"Index part '{part.Path}' for {table} has no physical column to index. Firebird indexes columns only, " +
                "so a declared index must read a flat or single-segment scalar property of the mapped table.")
            : FirebirdProvider.QuoteIdentifier(column.Name);
    }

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
        error.ErrorCode == 335544344; // isc_io_error — the server could not open the database file.

    internal static string StoreTypeOf(Type clrType, bool identity, bool structured, bool indexed = false) =>
        FirebirdProvider.StoreTypeOf(clrType, identity, structured, indexed);
}
