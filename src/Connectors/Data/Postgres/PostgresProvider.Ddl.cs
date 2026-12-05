using System.Data.Common;
using Koan.Data.Relational;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Postgres;

public sealed partial class PostgresProvider : IRelationalDdl
{
    public Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default) =>
        NpgsqlDdl.Describe(connection, table, this, excludeCockroachRowId: false, transaction, ct);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table) =>
        NpgsqlDdl.CreateTable(table, this);

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        NpgsqlDdl.AddColumn(table, column, this);
}
