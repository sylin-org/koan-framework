using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183: a Columns entity declared <c>[Storage(ReadOnly = true)]</c> refuses writes with
/// <see cref="StorageReadOnlyException"/> leaving the raw SQLite table byte-identical; setting
/// <c>Koan:Data:Sources:Default:ReadOnly=false</c> overrides the entity declaration and permits saves.
/// </summary>
public sealed class SqliteColumnsReadOnlySpec
{
    private const string TableName = "ro_countries";

    [Fact]
    public async Task ReadOnly_entity_refuses_save_until_source_ReadOnly_false_loosens_it()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-ro-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE {TableName} (
                        id TEXT NOT NULL PRIMARY KEY,
                        name TEXT NOT NULL
                    );
                    INSERT INTO {TableName} (id, name) VALUES ('US', 'United States');
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            // 1. Default source settings: [Storage(ReadOnly = true)] refuses Save before SQL
            await using (var lockedHost = await StartHost(cs, sourceReadOnly: null))
            {
                using var scope = lockedHost.Enter();

                (await ReadOnlyCountry.Get("US"))!.Name.Should().Be("United States");

                var thrown = (await FluentActions.Invoking(() => new ReadOnlyCountry { Id = "US", Name = "Tampered" }.Save())
                    .Should().ThrowAsync<StorageReadOnlyException>()).Which;
                thrown.ReasonCode.Should().Be(StoragePolicyCodes.ReadOnlyEntity);

                (await ScalarString(cs, $"SELECT name FROM {TableName} WHERE id = 'US'")).Should().Be("United States");
                (await ScalarLong(cs, $"SELECT COUNT(*) FROM {TableName}")).Should().Be(1);
            }

            // 2. Koan:Data:Sources:Default:ReadOnly=false loosens the entity overlay
            await using (var openHost = await StartHost(cs, sourceReadOnly: "false"))
            {
                using var scope = openHost.Enter();

                Data<ReadOnlyCountry, string>.StoragePolicy.ReadOnly.Should().BeFalse();
                Data<ReadOnlyCountry, string>.StoragePolicy.ReadOnlyReason.Should().Be(StoragePolicyCodes.WritableSource);

                await new ReadOnlyCountry { Id = "US", Name = "USA" }.Save();
                await new ReadOnlyCountry { Id = "FR", Name = "France" }.Save();

                (await ScalarString(cs, $"SELECT name FROM {TableName} WHERE id = 'US'")).Should().Be("USA");
                (await ScalarLong(cs, $"SELECT COUNT(*) FROM {TableName}")).Should().Be(2);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static Task<IntegrationHost> StartHost(string connectionString, string? sourceReadOnly)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = connectionString,
            ["Koan:Data:Sources:Default:StorageLifecycle"] = StorageLifecycle.External.ToString()
        };
        if (sourceReadOnly is not null)
            settings["Koan:Data:Sources:Default:ReadOnly"] = sourceReadOnly;

        return KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
    }

    private static async Task<long> ScalarLong(string connectionString, string sql)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<string?> ScalarString(string connectionString, string sql)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns, ReadOnly = true)]
    private sealed class ReadOnlyCountry : Entity
    {
        public string Name { get; set; } = "";
    }
}
