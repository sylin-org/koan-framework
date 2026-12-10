using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 F11: a convention Document-layout Entity on a Managed+ReadWrite source facing an existing flat
/// table (no <c>Json</c> column) must fail with <see cref="SchemaInvestigationCodes.ForeignTable"/> and must
/// never add a <c>Json</c> column.
/// </summary>
public sealed class SqliteDocumentForeignTableSpec
{
    private const string TableName = "legacy_flat_no_json";

    [Fact]
    public async Task Convention_document_entity_refuses_existing_flat_table_without_adding_json_column()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-f11-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE "{TableName}" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "name" TEXT NOT NULL
                    );
                    INSERT INTO "{TableName}" ("Id", "name") VALUES ('1', 'Ada');
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:Default:ConnectionString"] = cs
                })
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            var thrown = (await FluentActions.Invoking(() => ForeignFlatDocument.Get("1"))
                .Should().ThrowAsync<SchemaMismatchException>()).Which;

            var finding = thrown.Findings.Should()
                .ContainSingle(f => f.Code == SchemaInvestigationCodes.ForeignTable).Which;
            finding.Detail.Should().Contain("StorageLayout.Columns").And.Contain(".Object(");

            await using var verify = new SqliteConnection(cs);
            await verify.OpenAsync(TestContext.Current.CancellationToken);
            await using var pragma = verify.CreateCommand();
            pragma.CommandText = $"PRAGMA table_info(\"{TableName}\")";
            var columns = new List<string>();
            await using var reader = await pragma.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                columns.Add(reader.GetString(1));

            columns.Should().Equal("Id", "name");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [Storage(Name = TableName)]
    private sealed class ForeignFlatDocument : Entity
    {
        public string Name { get; set; } = "";
    }
}
