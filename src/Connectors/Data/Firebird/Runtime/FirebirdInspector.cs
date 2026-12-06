using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Connector.Firebird.Runtime;

internal sealed class FirebirdInspector(FirebirdRoute route, IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Policy.Access == DataSourceAccess.ReadWrite)
{
    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"Firebird container '{address}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var found = await AdoCommands.ExecuteScalar(
            connection,
            $"""
            SELECT 1 FROM RDB$RELATIONS r
            WHERE r.RDB$SYSTEM_FLAG = 0 AND r.RDB$VIEW_BLR IS NULL AND TRIM(r.RDB$RELATION_NAME) = {Dialect.Parameter(0)}
            """,
            SqlParameters.Positional([address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) is not null;
        return found
            ? ContainerReference(null, address.Name, "BASE TABLE")
            : throw new KeyNotFoundException($"Firebird container '{address}' does not exist on source '{route.Source}'.");
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT TRIM(r.RDB$RELATION_NAME)
        FROM RDB$RELATIONS r
        WHERE r.RDB$SYSTEM_FLAG = 0 AND r.RDB$VIEW_BLR IS NULL AND TRIM(r.RDB$RELATION_NAME) <> {Dialect.Parameter(2)}
        ORDER BY 1
        ROWS {Dialect.Parameter(1)} + 1 TO {Dialect.Parameter(1)} + {Dialect.Parameter(0)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (null, reader.GetString(0), "BASE TABLE"));

    protected override Task<DbConnection> Open(CancellationToken ct) =>
        OpenConnection(new FbConnection(route.ConnectionString), ct);
}
