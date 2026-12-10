using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Routing;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183: runs the shared <see cref="FilterConvergence"/> oracle under <c>Default:Layout=Columns</c> and
/// <c>StorageLifecycle=External</c> over pre-existing raw SQLite tables. Verifies enum integer storage
/// (<c>typeof("tier") = 'integer'</c>), zero residual fallback, and byte-identical <c>sqlite_master</c>.
/// </summary>
public sealed class SqliteColumnsFilterConvergenceSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    [Fact(DisplayName = "Sqlite Columns: every filter converges with the in-memory oracle over raw tables")]
    public async Task Columns_adapter_converges_with_oracle_across_raw_tables()
    {
        RequireBackingStore();

        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-cols-conv-{Guid.CreateVersion7():n}.db");
        var connectionString = $"Data Source={dbPath};Pooling=False";
        try
        {
            await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sqlite:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:Default:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:Default:Layout"] = nameof(StorageLayout.Columns),
                ["Koan:Data:Sources:Default:StorageLifecycle"] = "External"
            });

            var widgetTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("sqlite")!.ResolveStorage(typeof(ConvergenceWidget), null, host.Services);
            var probeTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("sqlite")!.ResolveStorage(typeof(HasContainsProbe), null, host.Services);

            await SeedRawTables(connectionString, widgetTable, probeTable);
            var masterBefore = await SnapshotSqliteMaster(connectionString);

            await FilterConvergence.AssertPushesDown(host.Services);

            var masterAfter = await SnapshotSqliteMaster(connectionString);
            masterAfter.Should().Equal(masterBefore, "Columns layout must never alter sqlite_master");

            await using var verify = new SqliteConnection(connectionString);
            await verify.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = verify.CreateCommand();
            cmd.CommandText = $"SELECT DISTINCT typeof(\"tier\") FROM \"{widgetTable}\"";
            var tierTypes = new List<string>();
            await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                tierTypes.Add(reader.GetString(0));

            tierTypes.Should().Equal(["integer"], "foreign Columns plans skip EncodeScalar and write native enum integers");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static async Task SeedRawTables(string connectionString, string widgetTable, string probeTable)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE "{widgetTable}" (
                "id" TEXT NOT NULL PRIMARY KEY,
                "name" TEXT NOT NULL,
                "level" INTEGER NOT NULL,
                "score" INTEGER NULL,
                "tier" INTEGER NOT NULL,
                "tags" TEXT NOT NULL
            );
            CREATE TABLE "{probeTable}" (
                "id" TEXT NOT NULL PRIMARY KEY,
                "name" TEXT NOT NULL,
                "ingredients" TEXT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string[]> SnapshotSqliteMaster(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT type || ':' || name || ':' || coalesce(sql, '') FROM sqlite_master ORDER BY type, name";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            rows.Add(reader.GetString(0));
        return rows.ToArray();
    }
}
