using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 write fences &amp; trap 8:
/// <list type="bullet">
/// <item>unmapped <c>NOT NULL</c> column without default: updates preserve it, inserts throw W3, and <c>WritesServiceable == false</c>;</item>
/// <item>store-computed only non-key column: <c>Save</c> throws W6 before SQL and <c>ReplaceIf</c> throws W6 before SQL leaving the row byte-identical;</item>
/// <item><c>UpsertMany</c> with one default integral key refuses W1 before opening/writing any row.</item>
/// </list>
/// </summary>
public sealed class SqliteColumnsWriteFenceSpec
{
    [Fact]
    public async Task Unmapped_required_column_preserves_on_update_refuses_insert_W3_and_reports_unserviceable_writes()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-fence-req-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE fenced_customers (
                    id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL,
                    region TEXT NOT NULL
                );
                INSERT INTO fenced_customers (id, name, region) VALUES ('c1', 'Ada', 'EU');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            var report = await FencedCustomer.Schema.Investigate();
            report.ReadsServiceable.Should().BeTrue();
            report.WritesServiceable.Should().BeFalse();

            // Update preserves unmapped NOT NULL column
            var loaded = (await FencedCustomer.Get("c1"))!;
            loaded.Name = "Ada King";
            await loaded.Save();
            (await ScalarString(cs, "SELECT region FROM fenced_customers WHERE id = 'c1'")).Should().Be("EU");

            // Insert refuses W3 before SQL
            await FluentActions.Invoking(() => new FencedCustomer { Id = "c2", Name = "Grace" }.Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.UnmappedRequiredColumn}:*region*");
            (await ScalarLong(cs, "SELECT COUNT(*) FROM fenced_customers")).Should().Be(1);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Store_computed_only_non_key_column_refuses_W6_on_save_and_replace_if_before_sql()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-fence-comp-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE computed_only (
                    id TEXT PRIMARY KEY,
                    code TEXT GENERATED ALWAYS AS (upper(id)) VIRTUAL
                );
                INSERT INTO computed_only (id) VALUES ('abc');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            var loaded = (await ComputedOnlyRow.Get("abc"))!;
            loaded.Code.Should().Be("ABC");

            // Save on new row -> W6 via RouteOf
            await FluentActions.Invoking(() => new ComputedOnlyRow { Id = "xyz", Code = "XYZ" }.Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.NoWritableColumn}:*");
            (await ScalarLong(cs, "SELECT COUNT(*) FROM computed_only")).Should().Be(1);

            // ReplaceIf on existing row -> W6 via ReplaceCore guard (bypasses RouteOf)
            await FluentActions.Invoking(() => Data<ComputedOnlyRow, string>.ReplaceIf(
                    new ComputedOnlyRow { Id = "abc", Code = "TAMPER" },
                    x => x.Id == "abc"))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.NoWritableColumn}:*");
            (await ScalarString(cs, "SELECT code FROM computed_only WHERE id = 'abc'")).Should().Be("ABC");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task UpsertMany_with_one_default_integral_key_refuses_W1_before_writing_any_row()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-fence-bulk-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE manual_bulk (
                    id INTEGER PRIMARY KEY,
                    label TEXT NOT NULL
                ) WITHOUT ROWID;
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            var batch = new[]
            {
                new ManualBulkRow { Id = 1, Label = "one" },
                new ManualBulkRow { Id = 2, Label = "two" },
                new ManualBulkRow { Id = 0, Label = "default-zero" }
            };

            await FluentActions.Invoking(() => ManualBulkRow.UpsertMany(batch))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.DefaultKey}:*");

            (await ScalarLong(cs, "SELECT COUNT(*) FROM manual_bulk"))
                .Should().Be(0, "the pre-check must refuse the entire UpsertMany before any row is written");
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
                ["Koan:Data:Sources:Fence:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Fence:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:Fence:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                ["Koan:Data:Sources:Fence:Access"] = DataSourceAccess.ReadWrite.ToString()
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

    private static async Task<string?> ScalarString(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }

    [DataSource("Fence")]
    [Storage(Name = "fenced_customers", Layout = StorageLayout.Columns)]
    private sealed class FencedCustomer : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataSource("Fence")]
    [Storage(Name = "computed_only", Layout = StorageLayout.Columns)]
    private sealed class ComputedOnlyRow : Entity
    {
        public string Code { get; set; } = "";
    }

    [DataSource("Fence")]
    [Storage(Name = "manual_bulk", Layout = StorageLayout.Columns)]
    private sealed class ManualBulkRow : Entity<long>
    {
        public string Label { get; set; } = "";
    }
}
