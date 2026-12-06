using System.Data.Common;
using DuckDB.NET.Data;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Connector.DuckDb.Runtime;

internal sealed class DuckDbInspector(DuckDbRoute route, DuckDbConnections connections, IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Policy.Access == DataSourceAccess.ReadWrite),
    IDataSourceStatusInspector
{
    public override IDataSourceNativeInspector Native => this;

    public async Task<DataSourceStorageState> Status(CancellationToken ct = default)
    {
        var (path, isMemory) = connections.DescribeSource(route.ConnectionString);
        if (!isMemory && !string.IsNullOrWhiteSpace(path) &&
            !path.Contains("://", StringComparison.Ordinal) &&
            !File.Exists(connections.AnchorDataSource(path)))
            return new DataSourceStorageState(DataSourceStorageStatus.Missing, "file-missing");

        try
        {
            await using var connection = await Open(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return new DataSourceStorageState(DataSourceStorageStatus.Ready, "ready");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (DuckDBException error)
        {
            return new DataSourceStorageState(
                DataSourceStorageStatus.Unavailable,
                $"duckdb-{error.Message.GetHashCode()}");
        }
        catch
        {
            return new DataSourceStorageState(DataSourceStorageStatus.Unavailable, "open-failed");
        }
    }

    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace.Count > 1 || address.Namespace.Count == 1 &&
            !string.Equals(address.Namespace[0], "main", StringComparison.OrdinalIgnoreCase))
            throw new KeyNotFoundException($"DuckDB container address '{address}' is outside the main database.");
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"DuckDB container '{address.Name}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"SELECT table_type FROM information_schema.tables WHERE table_schema = 'main' AND table_name = {Dialect.Parameter(0)} AND table_type IN ('BASE TABLE', 'VIEW')",
            SqlParameters.Positional([address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"DuckDB container '{address.Name}' does not exist on source '{route.Source}'.");
        return ContainerReference(null, address.Name, Kind(kind));
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT table_name, table_type
        FROM information_schema.tables
        WHERE table_schema = 'main' AND table_type IN ('BASE TABLE', 'VIEW') AND table_name <> {Dialect.Parameter(2)}
        ORDER BY table_name
        LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (null, reader.GetString(0), Kind(reader.GetString(1))));

    protected override Task<DbConnection> Open(CancellationToken ct) =>
        OpenConnection(connections.Create(route.ConnectionString, route.Source, nonCreating: true), ct);

    private static string Kind(string providerKind) =>
        providerKind.Equals("VIEW", StringComparison.OrdinalIgnoreCase) ? "view" : "table";
}
