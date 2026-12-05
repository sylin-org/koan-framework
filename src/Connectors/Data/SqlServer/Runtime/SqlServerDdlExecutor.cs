using Koan.Data.Abstractions;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Runtime;

/// <summary>
/// How SQL Server spells a schema, a table and a column. Every decision behind these words belongs to the schema
/// orchestrator; this speaks over a connection the repository has already opened, for one schema operation.
/// </summary>
internal sealed class SqlServerDdlExecutor(
    SqlConnection connection,
    IRelationalDialect dialect,
    SqlTransaction? transaction = null) : IRelationalDdlExecutor
{
    private SqlCommand CreateCommand(string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default) =>
        ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct);

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute(((IRelationalDdl)dialect).AddColumn(table, column).Text, ct);

    /// <summary>
    /// A declared index is built over the columns the store already computes, not over a repeated expression.
    /// <para>SQL Server substitutes an indexed persisted computed column for the matching
    /// <c>JSON_VALUE</c> expression on its own, so a query never names the index or the column.</para>
    /// </summary>
    public Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        var columns = index.Parts.Select(part => Quoted(table, part));
        return Execute(
            $"IF NOT EXISTS (SELECT 1 FROM sys.indexes " +
            $"WHERE name = N'{Literal(index.Name)}' AND object_id = OBJECT_ID(N'{Identifier(table)}')) " +
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {dialect.QuoteIdent(index.Name)} " +
            $"ON {Qualify(table)} ({string.Join(", ", columns)})",
            ct);
    }

    /// <summary>
    /// The column that holds an indexed value. A part that reads inside the structured root is served by the
    /// projected column the store already computes for it, which is the column reads resolve through; anything
    /// else is a physical column of its own.
    /// </summary>
    private static string Quoted(RelationalTableDefinition table, RelationalIndexPart part)
    {
        if (!part.Path.IsNested) return SqlServerProvider.QuoteIdentifier(part.Path.Name);
        var projected = table.Columns.FirstOrDefault(column => column.IsProjected && column.ProjectedFrom == part.Path)
            ?? throw new InvalidOperationException(
                $"Index part '{part.Path}' for {table} has no projected column to index. A declared index reads a "
                + "single scalar property, which this store always projects, so this is a mapping the schema owner "
                + "and this executor disagree about.");
        return SqlServerProvider.QuoteIdentifier(projected.Name);
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Qualify(RelationalTableDefinition table) =>
        $"{SqlServerProvider.QuoteIdentifier(table.Schema)}.{SqlServerProvider.QuoteIdentifier(table.Name)}";

    private static string Literal(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>
    /// The table as OBJECT_ID must be given it: bracketed, then escaped for the string literal that carries it.
    ///
    /// <para>Unbracketed, SQL Server reads the dots in a name like <c>dbo.Koan.Jobs.JobRecord</c> as parts of a
    /// four-part identifier, resolves nothing, and returns NULL - so every guard written against it silently
    /// answers "absent" and the statement it guards runs every time. Koan's default storage names are namespaced
    /// and therefore full of dots, which is exactly the case this hits.</para>
    /// </summary>
    private static string Identifier(RelationalTableDefinition table) =>
        Literal($"{SqlServerProvider.QuoteIdentifier(table.Schema)}.{SqlServerProvider.QuoteIdentifier(table.Name)}");

    private static bool IsNumeric(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }
}
