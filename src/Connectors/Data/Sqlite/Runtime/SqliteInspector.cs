using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Runtime;

internal sealed class SqliteInspector(SqliteRoute route, SqliteConnections connections, IRelationalDialect dialect) :
    RelationalInspector(dialect, route.Source, route.Policy.Access == DataSourceAccess.ReadWrite),
    IDataSourceStatusInspector
{
    public override IDataSourceNativeInspector Native => this;

    public async Task<DataSourceStorageState> Status(CancellationToken ct = default)
    {
        SqliteConnectionStringBuilder builder;
        try
        {
            builder = connections.Parse(route.ConnectionString);
        }
        catch
        {
            return new DataSourceStorageState(DataSourceStorageStatus.Unavailable, "connection-invalid");
        }

        var memory = builder.Mode == SqliteOpenMode.Memory ||
                     string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase);
        var uri = builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
        if (!memory && !uri && !File.Exists(connections.AnchorDataSource(builder.DataSource)))
            return new DataSourceStorageState(DataSourceStorageStatus.Missing, "file-missing");

        try
        {
            await using var connection = await Open(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            return string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase)
                ? new DataSourceStorageState(DataSourceStorageStatus.Ready, "ready")
                : new DataSourceStorageState(DataSourceStorageStatus.Unavailable, "integrity-check-failed");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SqliteException error)
        {
            return new DataSourceStorageState(
                DataSourceStorageStatus.Unavailable,
                $"sqlite-{error.SqliteErrorCode}");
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
            throw new KeyNotFoundException($"SQLite container address '{address}' is outside the main database.");
        if (StoreMarker.Is(address.Name))
            throw new KeyNotFoundException($"SQLite container '{address.Name}' is Koan's store marker, not an entity set.");
        await using var connection = await Open(ct).ConfigureAwait(false);
        var kind = await AdoCommands.ExecuteScalar(
            connection,
            $"SELECT type FROM sqlite_schema WHERE name={Dialect.Parameter(0)} AND type IN ('table', 'view')",
            SqlParameters.Positional([address.Name]),
            tx: null,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false) as string
            ?? throw new KeyNotFoundException($"SQLite container '{address.Name}' does not exist on source '{route.Source}'.");
        return ContainerReference(null, address.Name, kind);
    }

    protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
        $"""
        SELECT name, type
        FROM sqlite_schema
        WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' AND name <> {Dialect.Parameter(2)} COLLATE NOCASE
        ORDER BY name
        LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}
        """,
        SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
        static reader => (null, reader.GetString(0), reader.GetString(1)));

    protected override async Task<DbConnection> Open(CancellationToken ct) =>
        await connections.Open(route.ConnectionString, route.Source, ct, nonCreating: true).ConfigureAwait(false);
}
