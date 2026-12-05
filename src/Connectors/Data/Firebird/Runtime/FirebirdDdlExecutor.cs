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

    /// <summary>The server could not open the database file, which is why nothing was described.</summary>
    public bool DatabaseUnreachable { get; private set; }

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
        catch (FbException error) when (IsDatabaseAbsent(error))
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            DatabaseUnreachable = true;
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
            DatabaseUnreachable = false;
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
                // Open marked DatabaseUnreachable when the file was absent; any other open failure
                // also means nothing was described, and the caller reads the flag to say why.
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (FbConnection)_unit!.Connection;
        var transaction = (FbTransaction?)_unit?.Transaction;

        // System relation names are CHAR(63) space-padded; a plain string parameter compares the
        // quoted (case-exact) name we created the table with.
        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(connection, transaction))
        {
            command.CommandText = """
                SELECT TRIM(f.RDB$FIELD_NAME)
                FROM RDB$RELATION_FIELDS f
                WHERE f.RDB$RELATION_NAME = @name
                ORDER BY f.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                columns[reader.GetString(0)] = null;
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        if (columns.Count == 0) return null;

        var key = new List<(int Ordinal, string Name)>();
        await using (var command = CreateCommand(connection, transaction))
        {
            command.CommandText = """
                SELECT TRIM(s.RDB$FIELD_NAME), s.RDB$FIELD_POSITION
                FROM RDB$RELATION_CONSTRAINTS rc
                JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = rc.RDB$INDEX_NAME
                WHERE rc.RDB$RELATION_NAME = @name AND rc.RDB$CONSTRAINT_TYPE = 'PRIMARY KEY'
                ORDER BY s.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                key.Add((reader.GetInt32(1), reader.GetString(0)));
        }

        return new RelationalTableShape(columns, key.OrderBy(static part => part.Ordinal)
            .Select(static part => part.Name).ToArray());
    }

    /// <summary>
    /// The table as the catalog holds it, for binding a table Koan did not create (DATA-0183): reads
    /// <c>RDB$RELATION_FIELDS</c> joined with <c>RDB$FIELDS</c> for type, family, nullability, default, identity and
    /// computed source. Opens only through the non-creating <see cref="Open"/>; an absent database file returns
    /// null and creates nothing.
    /// </summary>
    public async Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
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

        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(connection, transaction))
        {
            command.CommandText = """
                SELECT TRIM(rf.RDB$FIELD_NAME),
                       fld.RDB$FIELD_TYPE,
                       COALESCE(fld.RDB$FIELD_SUB_TYPE, 0),
                       COALESCE(fld.RDB$FIELD_SCALE, 0),
                       COALESCE(fld.RDB$CHARACTER_SET_ID, 0),
                       COALESCE(rf.RDB$NULL_FLAG, fld.RDB$NULL_FLAG, 0),
                       CASE WHEN rf.RDB$IDENTITY_TYPE IS NOT NULL THEN 1 ELSE 0 END,
                       CASE WHEN fld.RDB$COMPUTED_SOURCE IS NOT NULL THEN 1 ELSE 0 END,
                       CASE WHEN rf.RDB$DEFAULT_SOURCE IS NOT NULL OR fld.RDB$DEFAULT_SOURCE IS NOT NULL THEN 1 ELSE 0 END
                  FROM RDB$RELATION_FIELDS rf
                  JOIN RDB$FIELDS fld ON fld.RDB$FIELD_NAME = rf.RDB$FIELD_SOURCE
                 WHERE rf.RDB$RELATION_NAME = @name
                 ORDER BY rf.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                var fieldType = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                var subType = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                var scale = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
                var charSetId = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
                var notNull = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture) != 0;
                var isGenerated = Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture) != 0;
                var isProjected = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture) != 0;
                var hasDefault = Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture) != 0;
                var (nativeType, family) = ClassifyField(fieldType, subType, scale, charSetId);
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: !notNull,
                    IsGenerated: isGenerated,
                    IsProjected: isProjected,
                    NativeType: nativeType)
                {
                    Family = family,
                    HasDefault = hasDefault
                };
            }
        }

        if (columns.Count == 0) return null;

        var key = new List<(int Ordinal, string Name)>();
        await using (var command = CreateCommand(connection, transaction))
        {
            command.CommandText = """
                SELECT TRIM(s.RDB$FIELD_NAME), s.RDB$FIELD_POSITION
                FROM RDB$RELATION_CONSTRAINTS rc
                JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = rc.RDB$INDEX_NAME
                WHERE rc.RDB$RELATION_NAME = @name AND rc.RDB$CONSTRAINT_TYPE = 'PRIMARY KEY'
                ORDER BY s.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                key.Add((reader.GetInt32(1), reader.GetString(0)));
        }

        return new RelationalTableShape(columns, key.OrderBy(static part => part.Ordinal)
            .Select(static part => part.Name).ToArray());
    }

    private static (string? NativeType, RelationalColumnFamily Family) ClassifyField(
        int fieldType,
        int subType,
        int scale,
        int charSetId)
    {
        return fieldType switch
        {
            7 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("SMALLINT", RelationalColumnFamily.Integer),
            8 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("INTEGER", RelationalColumnFamily.Integer),
            16 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("BIGINT", RelationalColumnFamily.Integer),
            26 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("INT128", RelationalColumnFamily.Integer),
            10 => ("FLOAT", RelationalColumnFamily.Real),
            27 => ("DOUBLE PRECISION", RelationalColumnFamily.Real),
            24 or 25 => ("DECFLOAT", RelationalColumnFamily.Decimal),
            23 => ("BOOLEAN", RelationalColumnFamily.Boolean),
            12 => ("DATE", RelationalColumnFamily.Date),
            13 => ("TIME", RelationalColumnFamily.Time),
            28 => ("TIME WITH TIME ZONE", RelationalColumnFamily.Time),
            35 => ("TIMESTAMP", RelationalColumnFamily.Timestamp),
            29 => ("TIMESTAMP WITH TIME ZONE", RelationalColumnFamily.TimestampTz),
            14 => charSetId == OctetsCharacterSetId
                ? ("CHAR CHARACTER SET OCTETS", RelationalColumnFamily.Binary)
                : ("CHAR", RelationalColumnFamily.Text),
            37 => charSetId == OctetsCharacterSetId
                ? ("VARCHAR CHARACTER SET OCTETS", RelationalColumnFamily.Binary)
                : ("VARCHAR", RelationalColumnFamily.Text),
            40 => ("CSTRING", RelationalColumnFamily.Text),
            261 => subType == 1
                ? ("BLOB SUB_TYPE TEXT", RelationalColumnFamily.Text)
                : ("BLOB SUB_TYPE BINARY", RelationalColumnFamily.Binary),
            _ => (null, RelationalColumnFamily.Unknown)
        };
    }

    private const int OctetsCharacterSetId = 1;

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var identity = table.Columns.Where(static column => column.IsIdentity).ToArray();
        // A single store-generated integer key becomes an IDENTITY column; anything else takes an
        // ordinary PRIMARY KEY and the application supplies the value.
        var generated = identity.Length == 1 && identity[0].IsGenerated && IsInteger(identity[0].ClrType);
        var definitions = table.Columns.Select(column => Definition(column, generated)).ToList();
        definitions.AddRange(_shadowColumns.Select(ShadowColumn));
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(FirebirdProvider.QuoteIdentifier))})");
        var sql = $"CREATE TABLE {FirebirdProvider.QuoteIdentifier(table.Name)} ({string.Join(", ", definitions)})";

        if (_unit is not null)
        {
            await Execute((FbConnection)_unit.Connection, (FbTransaction)_unit.Transaction, sql, ct)
                .ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
            await Execute(connection, transaction: null, sql, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    public async Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
    {
        // Never NOT NULL: Firebird refuses to add one to a populated table, and the only columns this
        // store declares NOT NULL are identity columns, which cannot arrive after the table.
        var sql = $"ALTER TABLE {FirebirdProvider.QuoteIdentifier(table.Name)} ADD {Definition(column, generatedIdentity: false)}";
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

    private string Definition(RelationalColumnDefinition column, bool generatedIdentity)
    {
        var identity = column.IsIdentity && generatedIdentity ? " GENERATED BY DEFAULT AS IDENTITY" : string.Empty;
        return $"{FirebirdProvider.QuoteIdentifier(column.Name)} " +
               $"{StoreTypeOf(column.ClrType, column.IsIdentity, column.Shape == RelationalStorageShape.Structured)}{identity}" +
               (column.IsIdentity ? " NOT NULL" : string.Empty);
    }

    /// <summary>
    /// A shadow column: the mapped scalar it mirrors takes the encoded physical type the write path
    /// produces, so a filter comparand, a stored value and an index key are the same bytes; a managed
    /// discriminator is text. Nullable: rows written outside any scope carry no discriminator value.
    /// Indexed string shadow columns are sized at VARCHAR(512) to stay inside Firebird's 4096-byte key limit.
    /// </summary>
    private static string ShadowColumn(FirebirdShadowColumn column) => column.Managed
        ? $"{FirebirdProvider.QuoteIdentifier(column.Name)} VARCHAR(255)"
        : $"{FirebirdProvider.QuoteIdentifier(column.Name)} {StoreTypeOf(column.ClrType, identity: false, structured: false, indexed: column.Indexed)}";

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

    private static bool IsInteger(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }

    internal static string StoreTypeOf(Type clrType, bool identity, bool structured, bool indexed = false)
    {
        if (structured) return "BLOB SUB_TYPE TEXT";
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type.IsEnum) type = typeof(string);
        if (type == typeof(bool)) return "BOOLEAN";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short)) return "SMALLINT";
        if (type == typeof(ushort) || type == typeof(int)) return "INTEGER";
        if (type == typeof(uint) || type == typeof(long) || type == typeof(ulong) || type == typeof(TimeSpan)) return "BIGINT";
        if (type == typeof(float)) return "FLOAT";
        if (type == typeof(double)) return "DOUBLE PRECISION";
        if (type == typeof(decimal)) return "DECIMAL(38, 10)";
        if (type == typeof(Guid)) return "CHAR(16) CHARACTER SET OCTETS";
        if (type == typeof(DateTime)) return "TIMESTAMP";
        if (type == typeof(DateTimeOffset)) return "VARCHAR(35)";
        if (type == typeof(DateOnly)) return "VARCHAR(10)";
        if (type == typeof(TimeOnly)) return "VARCHAR(16)";
        if (type == typeof(byte[])) return "BLOB SUB_TYPE BINARY";
        return identity ? "VARCHAR(255)" : indexed ? "VARCHAR(512)" : "VARCHAR(8191)";
    }
}
