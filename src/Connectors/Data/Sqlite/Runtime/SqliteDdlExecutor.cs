using Koan.Data.Abstractions;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Runtime;

/// <summary>
/// How SQLite spells a table, a column and an index. Every decision behind these words belongs to the schema
/// orchestrator; this supplies the grammar and owns the connections the grammar is spoken over.
///
/// <para>SQLite materializes its database on open, so reading and writing are not the same act here. Describing
/// opens non-creating and reports an unreachable database as an absent table, which is literally true and keeps
/// a look from becoming a write. Only the mutating members open a connection that may create the file, and the
/// orchestrator does not call them until consent has been established.</para>
///
/// <para>SQLite index names are database-wide, so every index is created under the relational rule for such stores
/// (<see cref="RelationalIndexNames"/>, DATA-0160): a declared name as written on the entity's own table, qualified by
/// a hash of the table name on a partition table.</para>
/// </summary>
/// <param name="route">The source the schema belongs to.</param>
/// <param name="connections">The owner of every connection the connector opens, the ambient atomic commit's included.</param>
/// <param name="dialect">The dialect whose read each index expression repeats.</param>
/// <param name="partitioned">
/// Whether the table is a partition of its entity, so that a declared index name, shared by every partition table, is
/// qualified to belong to this one.
/// </param>
internal sealed class SqliteDdlExecutor(
    SqliteRoute route,
    SqliteConnections connections,
    SqliteDialect dialect,
    bool partitioned = false) : IRelationalDdlExecutor, IAsyncDisposable
{
    private SqliteConnection? _writer;
    private SqliteTransaction? _writerTransaction;
    private bool _ownsWriter;

    /// <summary>
    /// The database itself could not be opened, which is why nothing was described.
    ///
    /// <para>An operator told only that every column is missing will go looking for columns. The adapter reads
    /// this so a missing database is reported as a missing database.</para>
    /// </summary>
    internal bool DatabaseUnreachable { get; private set; }

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        // Inside an atomic commit (DATA-0158) the description reads the unit's own connection: a table the same scope
        // just created is visible only there, and a second connection would wait on the lock the unit holds.
        var unit = connections.CurrentUnit(route.ConnectionString, route.Source);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = await connections.Open(route.ConnectionString, route.Source, ct, nonCreating: true)
                    .ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                DatabaseUnreachable = true;
                return null;
            }
        }

        await using var _ = owned;
        await using var command = (owned ?? (SqliteConnection)unit!.Connection).CreateCommand();
        command.Transaction = (SqliteTransaction?)unit?.Transaction;
        command.CommandText = $"PRAGMA table_info({SqliteDialect.Quote(table.Name)})";
        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        var key = new List<(long Ordinal, string Name)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(1);
                // SQLite answers TEXT for a string, a date and a Guid alike, so it reports the column and
                // declines to describe it rather than inventing a definition the framework would then compare.
                columns[name] = null;
                var ordinal = reader.GetInt64(5);
                if (ordinal > 0) key.Add((ordinal, name));
            }
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        return columns.Count == 0
            ? null
            : new RelationalTableShape(
                columns,
                key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray());
    }

    /// <summary>
    /// The table as the catalog holds it, for binding a table Koan did not create (DATA-0183): every column with its
    /// declared type, family, nullability, default, generation and projection. Read on the same connection, transaction
    /// and non-creating rules as <see cref="Describe"/>, which is unchanged; an absent database file answers null and
    /// creates nothing.
    ///
    /// <para>A single-column <c>INTEGER PRIMARY KEY</c> is the rowid alias, which SQLite assigns on insert with or
    /// without <c>AUTOINCREMENT</c>, so it is reported store-generated - except on a <c>WITHOUT ROWID</c> table, where
    /// the application supplies it.</para>
    /// </summary>
    public async Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var unit = connections.CurrentUnit(route.ConnectionString, route.Source);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = await connections.Open(route.ConnectionString, route.Source, ct, nonCreating: true)
                    .ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                DatabaseUnreachable = true;
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (SqliteConnection)unit!.Connection;
        var transaction = (SqliteTransaction?)unit?.Transaction;

        string? definition;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            // Table names are case-insensitive in SQLite, as PRAGMA table_xinfo reads them.
            command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @name COLLATE NOCASE";
            command.Parameters.AddWithValue("@name", table.Name);
            definition = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        var withoutRowid = definition is not null &&
                           string.Join(' ', definition.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                               .Contains(WithoutRowid, StringComparison.OrdinalIgnoreCase);

        var rows = new List<(string Name, string Declared, bool NotNull, bool HasDefault, long Key, long Hidden)>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"PRAGMA table_xinfo({SqliteDialect.Quote(table.Name)})";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // cid, name, type, notnull, dflt_value, pk, hidden. Hidden 1 is a virtual table's hidden column, which
                // is no column of the row; 2 and 3 are generated columns (virtual and stored).
                var hidden = reader.GetInt64(6);
                if (hidden == HiddenVirtualTableColumn) continue;
                rows.Add((
                    reader.GetString(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim(),
                    reader.GetInt64(3) != 0,
                    !reader.IsDBNull(4),
                    reader.GetInt64(5),
                    hidden));
            }
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        if (rows.Count == 0) return null;

        var keyCount = rows.Count(static row => row.Key > 0);
        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var rowid = row.Key == 1 && keyCount == 1 && !withoutRowid &&
                        string.Equals(row.Declared, RowidAliasType, StringComparison.OrdinalIgnoreCase);
            columns[row.Name] = new RelationalColumnState(
                row.Name,
                Nullable: !row.NotNull && row.Key == 0,
                IsGenerated: rowid,
                IsProjected: row.Hidden is HiddenGeneratedVirtual or HiddenGeneratedStored,
                NativeType: row.Declared.Length == 0 ? null : row.Declared)
            {
                Family = FamilyOf(row.Declared),
                HasDefault = row.HasDefault
            };
        }

        return new RelationalTableShape(
            columns,
            rows.Where(static row => row.Key > 0).OrderBy(static row => row.Key).Select(static row => row.Name).ToArray());
    }

    /// <summary>
    /// The neutral family of a declared column type, by the substrings SQLite's own affinity rules read. SQLite holds a
    /// Guid, a date and a JSON document as TEXT, so those spellings are Text; a type it gives numeric affinity is
    /// Decimal; an undeclared type is Unknown.
    /// </summary>
    internal static RelationalColumnFamily FamilyOf(string declared)
    {
        if (declared.Length == 0) return RelationalColumnFamily.Unknown;
        var type = declared.ToUpperInvariant();
        if (type.Contains("INT", StringComparison.Ordinal)) return RelationalColumnFamily.Integer;
        if (type.Contains("BOOL", StringComparison.Ordinal)) return RelationalColumnFamily.Boolean;
        if (TextSpellings.Any(spelling => type.Contains(spelling, StringComparison.Ordinal))) return RelationalColumnFamily.Text;
        if (type.Contains("BLOB", StringComparison.Ordinal)) return RelationalColumnFamily.Binary;
        if (RealSpellings.Any(spelling => type.Contains(spelling, StringComparison.Ordinal))) return RelationalColumnFamily.Real;
        return RelationalColumnFamily.Decimal;
    }

    private const string WithoutRowid = "WITHOUT ROWID";
    private const string RowidAliasType = "INTEGER";
    private const long HiddenVirtualTableColumn = 1;
    private const long HiddenGeneratedVirtual = 2;
    private const long HiddenGeneratedStored = 3;
    private static readonly string[] TextSpellings = ["CHAR", "CLOB", "TEXT", "GUID", "UUID", "DATE", "TIME", "JSON"];
    private static readonly string[] RealSpellings = ["REAL", "FLOA", "DOUB"];

    public Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var identity = table.Columns.Where(static column => column.IsIdentity).ToArray();
        // A single generated key becomes SQLite's rowid alias, which is the only server-side identity it offers.
        // Anything else - a composite key, or one the application supplies - takes an ordinary PRIMARY KEY clause.
        var rowid = identity.Length == 1 && identity[0].IsGenerated;
        var definitions = table.Columns.Select(column => rowid && column.IsIdentity
                ? $"{SqliteDialect.Quote(column.Name)} INTEGER PRIMARY KEY AUTOINCREMENT"
                : $"{SqliteDialect.Quote(column.Name)} {StoreType(column)}" +
                  (column.IsIdentity ? " NOT NULL" : string.Empty))
            .ToList();
        if (!rowid)
            definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(SqliteDialect.Quote))})");
        return Execute(
            $"CREATE TABLE IF NOT EXISTS {SqliteDialect.Quote(table.Name)} ({string.Join(", ", definitions)})",
            ct);
    }

    /// <summary>
    /// Adds a column the orchestrator found absent. SQLite has no <c>ADD COLUMN IF NOT EXISTS</c>, and the orchestrator's
    /// description ran before this call and outside any lock, so another replica sharing the file may have added the same
    /// column since. The re-check and the <c>ALTER TABLE</c> therefore run under one write lock
    /// (<see cref="Exclusively"/>): a column already present with the same declared type is the other replica's identical
    /// work and nothing is done; one present with another type is a disagreement no ALTER can settle, and is reported.
    /// </summary>
    public async Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
    {
        var type = StoreType(column);
        await Exclusively(async connection =>
        {
            var held = await DeclaredType(connection, _writerTransaction, table.Name, column.Name, ct).ConfigureAwait(false);
            if (held is not null)
            {
                if (string.Equals(held.Trim(), type, StringComparison.OrdinalIgnoreCase)) return;
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of {table} was added concurrently as '{held}', but this host expects '{type}'. " +
                    "Two replicas sharing one SQLite database disagree about the entity's shape; deploy one version of it.");
            }

            // Never NOT NULL: SQLite refuses to add one to a populated table without a default, and the only columns
            // this store declares NOT NULL are identity columns, which cannot arrive after the table does.
            await Execute(
                $"ALTER TABLE {SqliteDialect.Quote(table.Name)} " +
                $"ADD COLUMN {SqliteDialect.Quote(column.Name)} {type}",
                ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>The declared type of one column as the catalog holds it now, or null when the table has no such column.</summary>
    private static async Task<string?> DeclaredType(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string table,
        string column,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({SqliteDialect.Quote(table)})";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            // cid, name, type, notnull, dflt_value, pk. Column names are case-insensitive in SQLite.
            if (!string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) continue;
            return reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
        }
        return null;
    }

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        // The index expression is the dialect's own read, so it matches what queries emit character for
        // character. SQLite chooses an expression index only on that exact match, so a spelling of its own here
        // would build an index the planner never uses.
        var expressions = index.Parts
            .Select(part => dialect.Read(part.Path, MappingValueShape.Scalar, part.PhysicalType)
                .Replace("koan_row.", string.Empty, StringComparison.Ordinal))
            .ToArray();
        var name = RelationalIndexNames.Name(table, index, partitioned);
        var expected = $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX " +
                       $"{SqliteDialect.Quote(name)} ON {SqliteDialect.Quote(table.Name)} " +
                       $"({string.Join(", ", expressions)})";

        await Exclusively(async connection =>
        {
            var (owner, actual) = await Inspect(connection, _writerTransaction, name, ct).ConfigureAwait(false);
            // Each container's copy of a declared name has a name of its own, so another table holding this one is either a
            // second entity declaring the same name or a partition table that took it before partition copies were named.
            if (owner is not null && !string.Equals(owner, table.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Index '{name}' for {table} is already owned by SQLite table '{owner}'. SQLite index names are " +
                    "database-wide, so two entities cannot declare one name: give one of them another [Index(Name = ...)], " +
                    "or omit the name so Koan derives one from the table. If that table is a partition of this entity, the " +
                    $"index was built before each partition table took a copy of its own; drop it with DROP INDEX {SqliteDialect.Quote(name)};");
            if (actual is not null && Equivalent(actual, expected)) return;

            // One statement, so a stale index is never dropped without its replacement being written.
            await Execute(
                actual is null ? expected : $"DROP INDEX {SqliteDialect.Quote(name)}; {expected}",
                ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task<RelationalIndexState?> FindIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        // The name the index would have been created under on this table, so a partition table's predecessor is its own;
        // on a partition table also the declared name as written, which a build before per-partition copies gave the
        // first container it provisioned. Either counts only when this table holds it.
        var connection = await Writer(ct).ConfigureAwait(false);
        var name = RelationalIndexNames.Name(table, index, partitioned);
        string[] candidates = partitioned && index.NameDeclared
            ? [name, RelationalIndexNames.Name(table, index, partitioned: false)]
            : [name];
        foreach (var candidate in candidates)
        {
            var (owner, _) = await Inspect(connection, _writerTransaction, candidate, ct).ConfigureAwait(false);
            if (owner is not null && string.Equals(owner, table.Name, StringComparison.OrdinalIgnoreCase))
                return new RelationalIndexState(candidate, $"DROP INDEX {SqliteDialect.Quote(candidate)};");
        }
        return null;
    }

    /// <summary>
    /// Builds the view, the FTS5 table and the three triggers of <see cref="SqliteLexical"/>, or replaces the set when
    /// any of them differs from the declaration (a field added, a language changed). A replaced index is empty until the
    /// rebuild verb fills it, and readiness says so. Everything is spoken in one statement batch over the writer, so an
    /// atomic commit that provisions the table provisions its index too.
    /// </summary>
    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var expected = SqliteLexical.Objects(dialect, table, lexical);
        await Exclusively(async connection =>
        {
            var actual = await InspectLexical(connection, _writerTransaction, expected, ct).ConfigureAwait(false);
            var matching = expected.Count(item =>
                actual.TryGetValue(item.Name, out var held) && held is not null && Equivalent(held, item.Sql));
            if (matching == expected.Count) return;

            var statements = new List<string>();
            // Triggers first, then the table, then the view: each drop frees what the next one depends on.
            foreach (var item in expected.Reverse())
                if (actual.ContainsKey(item.Name)) statements.Add(SqliteLexical.Drop(item.Name, item.Type));
            statements.AddRange(expected.Select(static item => item.Sql + ";"));
            await Execute(string.Join(" ", statements), ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs an inspect-then-change step so another process or host sharing the file cannot interleave between the
    /// inspection and the change: inside an ambient atomic commit the commit's transaction already holds the write lock;
    /// otherwise the step runs in its own <c>BEGIN IMMEDIATE</c> transaction, which takes the write lock before the
    /// inspection, so a second replica waits on the busy timeout and then sees the first one's index or column.
    /// </summary>
    private async Task Exclusively(Func<SqliteConnection, Task> step, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        if (_writerTransaction is not null)
        {
            await step(connection).ConfigureAwait(false);
            return;
        }

        await using var transaction = connection.BeginTransaction(deferred: false);
        _writerTransaction = transaction;
        try
        {
            await step(connection).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writerTransaction = null;
        }
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var expected = SqliteLexical.Objects(dialect, table, lexical);
        // Inside a unit the description reads the unit's own connection, as Describe does; otherwise a non-creating one.
        var unit = connections.CurrentUnit(route.ConnectionString, route.Source);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = await connections.Open(route.ConnectionString, route.Source, ct, nonCreating: true)
                    .ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                return false;
            }
        }
        await using var _ = owned;
        var actual = await InspectLexical(
            owned ?? (SqliteConnection)unit!.Connection,
            (SqliteTransaction?)unit?.Transaction,
            expected,
            ct).ConfigureAwait(false);
        return expected.All(item =>
            actual.TryGetValue(item.Name, out var held) && held is not null && Equivalent(held, item.Sql));
    }

    /// <summary>The statement the schema holds for each of the index's objects, keyed by object name; a missing object is absent.</summary>
    private static async Task<Dictionary<string, string?>> InspectLexical(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<(string Name, string Type, string Sql)> expected,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = new List<string>();
        for (var index = 0; index < expected.Count; index++)
        {
            names.Add($"@n{index}");
            command.Parameters.AddWithValue($"@n{index}", expected[index].Name);
        }
        command.CommandText = $"SELECT name, sql FROM sqlite_master WHERE name IN ({string.Join(", ", names)})";
        var held = new Dictionary<string, string?>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            held[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        return held;
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    /// <summary>
    /// The connection DDL is spoken over: the ambient atomic commit's when one covers this route (DATA-0158), so the
    /// schema change lands in the same native transaction as the rows, else one this executor opens and owns.
    /// </summary>
    private async Task<SqliteConnection> Writer(CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (connections.CurrentUnit(route.ConnectionString, route.Source) is { } unit)
        {
            _writerTransaction = (SqliteTransaction)unit.Transaction;
            _ownsWriter = false;
            return _writer = (SqliteConnection)unit.Connection;
        }
        connections.PrepareManaged(route.ConnectionString);
        _ownsWriter = true;
        return _writer = await connections.Open(route.ConnectionString, route.Source, ct).ConfigureAwait(false);
    }

    private static async Task<(string? Owner, string? Sql)> Inspect(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string index,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT tbl_name, sql FROM sqlite_master WHERE type = 'index' AND name = @name";
        command.Parameters.AddWithValue("@name", index);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return (null, null);
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = _writerTransaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool Equivalent(string left, string right)
    {
        static string Normalize(string sql) =>
            string.Concat(sql.Where(static character => !char.IsWhiteSpace(character)))
                .TrimEnd(';')
                .ToUpperInvariant();
        return string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
    }

    private static string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "TEXT";
        var type = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (type == typeof(byte[])) return "BLOB";
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return "REAL";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
            type == typeof(bool) || type == typeof(TimeSpan)) return "INTEGER";
        return "TEXT";
    }
}
