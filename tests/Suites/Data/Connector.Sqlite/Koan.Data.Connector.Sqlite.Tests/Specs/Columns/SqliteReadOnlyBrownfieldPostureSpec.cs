using System.Security.Cryptography;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// Frontier dogfood #35: a pre-existing brownfield SQLite database configured with <c>Access=ReadOnly</c> and
/// <c>StorageLifecycle=External</c> (without <c>Mode=ReadOnly</c> in the connection string) must open read-only,
/// never upgrade the journal mode to WAL or create <c>-wal</c>/<c>-shm</c> sidecars, and leave the database file
/// byte-identical (SHA-256 unchanged).
/// </summary>
public sealed class SqliteReadOnlyBrownfieldPostureSpec
{
    private const string TableName = "legacy_notes";
    private const string SourceName = "LegacyNotes";

    [Fact]
    public async Task ReadOnly_external_brownfield_database_reads_cleanly_and_leaves_file_byte_identical()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-ro-brownfield-{Guid.CreateVersion7():n}.db");
        var rawConnectionString = $"Data Source={dbPath};Pooling=False";
        try
        {
            await using (var conn = new SqliteConnection(rawConnectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    PRAGMA journal_mode = DELETE;
                    CREATE TABLE {TableName} (
                        id TEXT PRIMARY KEY,
                        body TEXT NOT NULL
                    );
                    INSERT INTO {TableName} (id, body) VALUES
                        ('n1', 'First legacy note'),
                        ('n2', 'Second legacy note');
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
            SqliteConnection.ClearAllPools();

            File.Exists(dbPath + "-wal").Should().BeFalse("seeding in DELETE mode must leave no -wal sidecar");
            File.Exists(dbPath + "-shm").Should().BeFalse("seeding in DELETE mode must leave no -shm sidecar");

            var beforeBytes = File.ReadAllBytes(dbPath);
            var beforeHash = SHA256.HashData(beforeBytes);

            await using (var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    [$"Koan:Data:Sources:{SourceName}:Adapter"] = "sqlite",
                    [$"Koan:Data:Sources:{SourceName}:ConnectionString"] = $"Data Source={dbPath}",
                    [$"Koan:Data:Sources:{SourceName}:Access"] = DataSourceAccess.ReadOnly.ToString(),
                    [$"Koan:Data:Sources:{SourceName}:StorageLifecycle"] = StorageLifecycle.External.ToString()
                })
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken))
            {
                using var scope = host.Enter();

                var all = (await LegacyNote.All()).OrderBy(static n => n.Id, StringComparer.Ordinal).ToArray();
                all.Should().HaveCount(2);
                all[0].Id.Should().Be("n1");
                all[0].Body.Should().Be("First legacy note");
                all[1].Id.Should().Be("n2");
                all[1].Body.Should().Be("Second legacy note");

                var single = await LegacyNote.Get("n2");
                single.Should().NotBeNull();
                single!.Body.Should().Be("Second legacy note");
            }

            SqliteConnection.ClearAllPools();

            File.Exists(dbPath + "-wal").Should().BeFalse("reading a ReadOnly External source must never create a -wal file");
            File.Exists(dbPath + "-shm").Should().BeFalse("reading a ReadOnly External source must never create a -shm file");

            var afterBytes = File.ReadAllBytes(dbPath);
            var afterHash = SHA256.HashData(afterBytes);
            afterHash.Should().Equal(beforeHash, "the database file SHA-256 must remain identical");
            afterBytes.Should().Equal(beforeBytes, "the database file header and bytes must remain untouched");
            (await ReadJournalMode(dbPath)).Should().Be("delete");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { dbPath, dbPath + "-wal", dbPath + "-shm", dbPath + "-journal" })
                KoanTestFolder.DeleteDatabase(file);
        }
    }

    private static async Task<string?> ReadJournalMode(string dbPath)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        return await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }

    [DataSource(SourceName)]
    [Storage(Name = TableName, Layout = StorageLayout.Columns, ReadOnly = true)]
    private sealed class LegacyNote : Entity
    {
        public string Body { get; set; } = "";
    }
}
