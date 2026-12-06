using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Npgsql;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Runtime;

internal sealed class PostgresInspector(
    PostgresRoute route,
    NpgsqlConnector connector,
    IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Plan.Access == DataSourceAccess.ReadWrite),
    IDataSourceStatusInspector
{
    public override IDataSourceNativeInspector Native => this;

    public async Task<DataSourceStorageState> Status(CancellationToken ct = default)
    {
        try
        {
            await using var connection = await Open(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return new DataSourceStorageState(
                DataSourceStorageStatus.Ready,
                Infrastructure.Constants.StorageStatus.Ready);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return new DataSourceStorageState(
                DataSourceStorageStatus.Unavailable,
                Infrastructure.Constants.StorageStatus.Timeout);
        }
        catch (NpgsqlException)
        {
            return new DataSourceStorageState(
                DataSourceStorageStatus.Unavailable,
                Infrastructure.Constants.StorageStatus.Unavailable);
        }
        catch
        {
            return new DataSourceStorageState(
                DataSourceStorageStatus.Unavailable,
                Infrastructure.Constants.StorageStatus.Unavailable);
        }
    }

    public override async Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var schema = address.Namespace.LastOrDefault() ?? route.SearchPath;
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"PostgreSQL container '{address}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"SELECT table_type FROM information_schema.tables WHERE table_schema={Dialect.Parameter(0)} AND table_name={Dialect.Parameter(1)}",
            SqlParameters.Positional([schema, address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"PostgreSQL container '{address}' does not exist on source '{route.Source}'.");
        return ContainerReference(schema, address.Name, kind);
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT table_schema, table_name, table_type
        FROM information_schema.tables
        WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_name <> {Dialect.Parameter(2)}
        ORDER BY table_schema, table_name
        LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)));

    protected override async Task<DbConnection> Open(CancellationToken ct) =>
        await connector.Open(route.Relational, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
}
