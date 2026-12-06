using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Connector.SqlServer.Runtime;

internal sealed class SqlServerInspector(
    RelationalRoute route,
    string defaultSchema,
    SqlServerConnector connector,
    IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Access == DataSourceAccess.ReadWrite)
{
    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var schema = address.Namespace.LastOrDefault() ?? defaultSchema;
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"SQL Server container '{address}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"""
            SELECT CASE WHEN o.type = 'V' THEN 'VIEW' ELSE 'BASE TABLE' END
            FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
            WHERE s.name={Dialect.Parameter(0)} AND o.name={Dialect.Parameter(1)} AND o.type IN ('U','V')
            """,
            SqlParameters.Positional([schema, address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"SQL Server container '{address}' does not exist on source '{route.Source}'.");
        return ContainerReference(schema, address.Name, kind);
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT s.name, o.name, CASE WHEN o.type = 'V' THEN 'VIEW' ELSE 'BASE TABLE' END
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 AND o.name <> {Dialect.Parameter(2)}
        ORDER BY s.name, o.name OFFSET {Dialect.Parameter(1)} ROWS FETCH NEXT {Dialect.Parameter(0)} ROWS ONLY
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)));

    protected override Task<DbConnection> Open(CancellationToken ct) =>
        connector.Open(route, ConnectionUse.ReadOnly, ct).AsTask();
}
