using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Npgsql;

namespace Koan.Data.Connector.Cockroach.Runtime;

internal sealed class CockroachInspector(CockroachRoute route, NpgsqlConnector connector, IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Plan.Access == DataSourceAccess.ReadWrite)
{
    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var schema = address.Namespace.LastOrDefault() ?? route.SearchPath;
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"CockroachDB container '{address}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"SELECT table_type FROM information_schema.tables WHERE table_schema={Dialect.Parameter(0)} AND table_name={Dialect.Parameter(1)}",
            SqlParameters.Positional([schema, address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException(
                $"CockroachDB container '{address}' does not exist on source '{route.Source}'.");
        return ContainerReference(schema, address.Name, kind);
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT table_schema, table_name, table_type
        FROM information_schema.tables
        WHERE table_schema NOT IN ('pg_catalog', 'information_schema', 'crdb_internal') AND table_name <> {Dialect.Parameter(2)}
        ORDER BY table_schema, table_name
        LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)));

    protected override Task<DbConnection> Open(CancellationToken ct) =>
        OpenConnection(connector.CreateConnection(route.ConnectionString), ct);
}
