using System.Data.Common;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Cockroach;

public sealed partial class CockroachProvider : IRelationalDdl
{
    public ConnectionUse ReadDdlConnectionUse => ConnectionUse.ReadOnly;
    public ConnectionUse WriteDdlConnectionUse => ConnectionUse.Shared;
    public bool IsMissingStoreError(Exception error) => NpgsqlDdl.IsMissingStoreError(error);
    public Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default) =>
        NpgsqlDdl.Describe(connection, table, this, excludeCockroachRowId: true, transaction, ct);

    public string QualifyTable(RelationalTableDefinition table) =>
        NpgsqlDdl.QualifyTable(table, this);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table) =>
        NpgsqlDdl.CreateTable(table, this);

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        NpgsqlDdl.AddColumn(table, column, this);

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index) =>
        NpgsqlDdl.CreateIndex(table, index, this);

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        NpgsqlDdl.DropIndex(table, index, this, tableScoped: true);

    public Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default) =>
        NpgsqlDdl.ExecuteCreateIndex(connection, transaction, table, index, this, this, verifyIndexes: false, replace, ct);

    public Task ExecuteCreateLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default) =>
        NpgsqlDdl.ExecuteCreateLexicalIndex(connection, transaction, table, lexical, this, replace, ct);

    public Task<bool> HasLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default) =>
        NpgsqlDdl.HasLexicalIndex(connection, transaction, table, lexical, ct);
}
