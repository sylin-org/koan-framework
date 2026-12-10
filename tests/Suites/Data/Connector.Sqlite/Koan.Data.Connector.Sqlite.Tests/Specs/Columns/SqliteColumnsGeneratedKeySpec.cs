using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 trap 5 &amp; trap 8: SQLite <c>INTEGER PRIMARY KEY</c> (with or without <c>AUTOINCREMENT</c>) is
/// store-generated, <c>WITHOUT ROWID</c> integer keys are application-supplied (W1 on 0), <c>[Range]</c> on Id
/// validates on generated inserts (<c>_storeGeneratedId</c> alignment), and a key-only table refuses W6 before SQL.
/// </summary>
public sealed class SqliteColumnsGeneratedKeySpec
{
    [Fact]
    public async Task Autoincrement_and_plain_integer_pk_generate_on_zero_update_existing_and_refuse_absent_or_explicit_insert()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-genkey-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE auto_items (id INTEGER PRIMARY KEY AUTOINCREMENT, label TEXT NOT NULL);
                CREATE TABLE rowid_items (id INTEGER PRIMARY KEY, label TEXT NOT NULL);
                CREATE TABLE manual_items (id INTEGER PRIMARY KEY, label TEXT NOT NULL) WITHOUT ROWID;
                CREATE TABLE ranged_items (id INTEGER PRIMARY KEY, label TEXT NOT NULL);
                CREATE TABLE key_only_items (id INTEGER PRIMARY KEY);
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            // 1. AUTOINCREMENT
            var auto = await new AutoItem { Label = "first" }.Save();
            auto.Id.Should().BeGreaterThan(0);
            auto.Label = "updated";
            await auto.Save();
            (await AutoItem.Get(auto.Id))!.Label.Should().Be("updated");

            // 2. Plain INTEGER PRIMARY KEY (rowid alias, no AUTOINCREMENT)
            var rowid = await new RowidItem { Label = "plain-rowid" }.Save();
            rowid.Id.Should().BeGreaterThan(0);
            rowid.Label = "plain-updated";
            await rowid.Save();
            (await RowidItem.Get(rowid.Id))!.Label.Should().Be("plain-updated");

            // Absent non-zero Id on generated key -> W2 before insert, count unchanged
            await FluentActions.Invoking(() => new RowidItem { Id = 999_999, Label = "ghost" }.Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.GeneratedKeyAbsent}:*");
            (await RowidItem.Count.Exact()).Should().Be(1);

            // Insert with explicit non-zero Id -> W4
            await FluentActions.Invoking(() => RowidItem.Insert(new RowidItem { Id = 42, Label = "explicit" }))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.GeneratedKeyExplicit}:*");

            // 3. WITHOUT ROWID integer key is application-supplied -> Save with Id=0 throws W1
            await FluentActions.Invoking(() => new ManualItem { Label = "missing-id" }.Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.DefaultKey}:*");
            var manual = await new ManualItem { Id = 10, Label = "supplied" }.Save();
            (await ManualItem.Get(manual.Id))!.Label.Should().Be("supplied");

            // 4. [Range(1, long.MaxValue)] on Id skips validation when store generates the key
            var ranged = await new RangedItem { Label = "ranged-gen" }.Save();
            ranged.Id.Should().BeGreaterThan(0);

            // 5. Key-only table (no writable non-key column) -> Save and Insert both throw W6 before SQL
            await FluentActions.Invoking(() => new KeyOnlyItem().Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.NoWritableColumn}:*");
            await FluentActions.Invoking(() => KeyOnlyItem.Insert(new KeyOnlyItem()))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.NoWritableColumn}:*");
            (await ScalarLong(cs, "SELECT COUNT(*) FROM key_only_items")).Should().Be(0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static Task<IntegrationHost> StartHost(string connectionString) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Gen:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Gen:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:Gen:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                ["Koan:Data:Sources:Gen:Access"] = DataSourceAccess.ReadWrite.ToString()
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> ScalarLong(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [DataSource("Gen")]
    [Storage(Name = "auto_items", Layout = StorageLayout.Columns)]
    private sealed class AutoItem : Entity<long>
    {
        public string Label { get; set; } = "";
    }

    [DataSource("Gen")]
    [Storage(Name = "rowid_items", Layout = StorageLayout.Columns)]
    private sealed class RowidItem : Entity<long>
    {
        public string Label { get; set; } = "";
    }

    [DataSource("Gen")]
    [Storage(Name = "manual_items", Layout = StorageLayout.Columns)]
    private sealed class ManualItem : Entity<long>
    {
        public string Label { get; set; } = "";
    }

    [DataSource("Gen")]
    [Storage(Name = "ranged_items", Layout = StorageLayout.Columns)]
    private sealed class RangedItem : Entity<long>
    {
        [Range(1, long.MaxValue)]
        public override long Id { get; set; }

        public string Label { get; set; } = "";
    }

    [DataSource("Gen")]
    [Storage(Name = "key_only_items", Layout = StorageLayout.Columns)]
    private sealed class KeyOnlyItem : Entity<long>;
}
