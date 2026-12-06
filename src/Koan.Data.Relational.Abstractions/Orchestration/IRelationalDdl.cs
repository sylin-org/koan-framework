using System.Data.Common;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Provider-owned relational schema contract (Rel §2): describes existing tables at one depth (presence,
/// <see cref="RelationalColumnFamily"/>, nullability, key membership, and existing indexes), spells table/column/index
/// DDL statements, and supplies optional provider execution hooks consumed by <c>RelationalDdlSession</c>.
/// </summary>
public interface IRelationalDdl
{
    /// <summary>Connection posture used for catalog reads (<see cref="Describe"/>, stamp lookup, lexical checks).</summary>
    ConnectionUse ReadDdlConnectionUse => ConnectionUse.Dedicated;

    /// <summary>Connection posture used for schema-mutating DDL statements.</summary>
    ConnectionUse WriteDdlConnectionUse => ConnectionUse.Dedicated;

    /// <summary>
    /// When <see langword="true"/>, write DDL steps outside an ambient unit run inside an immediate transaction opened
    /// by the session connector.
    /// </summary>
    bool WrapWritesInImmediateTransaction => false;

    /// <summary>Optional process-wide gate serializing DDL writes across concurrent sessions.</summary>
    SemaphoreSlim? SerializationGate => null;

    /// <summary>
    /// When <see langword="true"/>, missing-store errors thrown while executing read queries are handled identically
    /// to missing-store errors thrown while opening a read connection.
    /// </summary>
    bool CatchMissingStoreOnRead => false;

    /// <summary>Returns <see langword="true"/> when <paramref name="error"/> indicates the physical store does not yet exist.</summary>
    bool IsMissingStoreError(Exception error) => false;

    /// <summary>
    /// Describes the table as the store holds it, or <see langword="null"/> when the table does not exist.
    /// Never creates the database or table.
    /// </summary>
    Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default);

    /// <summary>Provider-quoted table reference for <paramref name="table"/>.</summary>
    string QualifyTable(RelationalTableDefinition table);

    /// <summary>Statements required to create <paramref name="table"/> (and any backing sequences).</summary>
    IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table);

    /// <summary>Statement required to add a nullable <paramref name="column"/> to <paramref name="table"/>.</summary>
    SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column);

    /// <summary>Statement required to create <paramref name="index"/> on <paramref name="table"/>.</summary>
    SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index);

    /// <summary>Statement required to drop <paramref name="index"/> from <paramref name="table"/>.</summary>
    SqlStatement DropIndex(RelationalTableDefinition table, IndexName index);

    Task ExecuteAddColumn(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        ExecuteDdlSql(connection, transaction, AddColumn(table, column).Text, ct);

    Task ExecuteRebuildProjection(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        throw new NotSupportedException($"Projected column '{column.Name}' on {table} cannot be rebuilt on this store.");

    async Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        if (replace)
        {
            var drop = DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await ExecuteDdlSql(connection, transaction, drop.Text, ct).ConfigureAwait(false);
        }

        await ExecuteDdlSql(connection, transaction, CreateIndex(table, index).Text, ct).ConfigureAwait(false);
    }

    Task ExecuteDropIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        ExecuteDdlSql(connection, transaction, DropIndex(table, index).Text, ct);

    Task ExecuteCreateLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default) =>
        throw new NotSupportedException($"Lexical index '{lexical.Name}' on {table} is not supported by this store.");

    Task<bool> HasLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default) =>
        Task.FromResult(false);

    private static async Task ExecuteDdlSql(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
