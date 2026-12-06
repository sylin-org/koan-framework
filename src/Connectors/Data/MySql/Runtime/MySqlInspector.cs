using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Connector.MySql.Runtime;

internal sealed class MySqlInspector(
    RelationalRoute route,
    string database,
    MySqlRelationalConnector connector,
    IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Access == DataSourceAccess.ReadWrite)
{
    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var resolvedDatabase = RequireRouteDatabase(address, "container resolution");
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"MySQL container '{address}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"""
            SELECT table_type FROM information_schema.tables
            WHERE table_schema={Dialect.Parameter(0)} AND table_name={Dialect.Parameter(1)} AND table_type IN ('BASE TABLE','VIEW')
            LIMIT 1
            """,
            SqlParameters.Positional([resolvedDatabase, address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"MySQL container '{address}' does not exist on source '{route.Source}'.");
        return ContainerReference(resolvedDatabase, address.Name, kind);
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT table_schema, table_name, table_type
        FROM information_schema.tables
        WHERE table_schema={Dialect.Parameter(3)} AND table_type IN ('BASE TABLE','VIEW') AND table_name <> {Dialect.Parameter(2)}
        ORDER BY table_name LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name, database]),
        static reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)));

    protected override void ValidateReference(RelationalContainerReference reference) =>
        _ = RequireRouteDatabase(reference.Address, "container inspection");

    protected override async Task<DbConnection> Open(CancellationToken ct) =>
        await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);

    private string RequireRouteDatabase(StorageAddress address, string operation)
    {
        if (address.Namespace.Count == 0) return database;
        if (address.Namespace.Count == 1 &&
            string.Equals(address.Namespace[0], database, StringComparison.Ordinal))
            return database;

        throw new InvalidOperationException(
            $"MySQL source '{route.Source}' is bound to database '{database}'; {operation} cannot address '{address}'. Resolve the container from the selected source.");
    }
}
