using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Npgsql;

namespace Koan.Data.Connector.Cockroach.Tests.Specs.Columns;

/// <summary>
/// CockroachDB Columns brownfield contract (DATA-0183): <c>unique_rowid()</c> generated keys and skipping
/// Cockroach's hidden <c>rowid</c> system column in <c>DescribeCatalog</c>.
/// </summary>
public sealed class CockroachColumnsBrownfieldSpec(CockroachFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<CockroachFixture>(fixture, output)
{
    private const string UniqueRowidTable = "crdb_unique_rowid_accounts";
    private const string ExplicitPkTable = "crdb_explicit_pk_items";

    [Fact(DisplayName = "Cockroach Columns: unique_rowid() generates keys and updates in place")]
    public async Task Unique_rowid_generates_keys_and_updates_in_place()
    {
        RequireBackingStore();

        await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS "{UniqueRowidTable}";
                CREATE TABLE "{UniqueRowidTable}" (
                    "id" bigint PRIMARY KEY DEFAULT unique_rowid(),
                    "display_name" text NOT NULL,
                    "tier" integer NOT NULL,
                    "tags" jsonb NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:CrdbCols:Adapter"] = "cockroach",
            ["Koan:Data:Sources:CrdbCols:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:CrdbCols:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:CrdbCols:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("CrdbCols"))
        {
            var created = await new CrdbAccount
            {
                DisplayName = "Ada Lovelace",
                Tier = CrdbTier.Pro,
                Tags = ["crdb", "columns"]
            }.Save();
            created.Id.Should().BeGreaterThan(0L, "unique_rowid() assigns a positive 64-bit id");

            created.DisplayName = "Ada King";
            await created.Save();
            (await CrdbAccount.Get(created.Id))!.DisplayName.Should().Be("Ada King");

            await PushdownGuard.NothingFallsBack(host.Services, "Cockroach Columns pushdown", async () =>
            {
                (await CrdbAccount.Where(a => a.Tier == CrdbTier.Pro)).Should().ContainSingle();
                (await CrdbAccount.Where(a => a.Tags.Contains("crdb"))).Should().ContainSingle();
            });
        }
    }

    [Fact(DisplayName = "Cockroach Columns: hidden rowid is skipped in catalog description")]
    public async Task Hidden_rowid_is_skipped_in_catalog_description()
    {
        RequireBackingStore();

        await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS "{ExplicitPkTable}";
                CREATE TABLE "{ExplicitPkTable}" (
                    "id" text PRIMARY KEY,
                    "label" text NOT NULL
                );
                INSERT INTO "{ExplicitPkTable}" ("id", "label") VALUES ('k1', 'ok');
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:CrdbCols:Adapter"] = "cockroach",
            ["Koan:Data:Sources:CrdbCols:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:CrdbCols:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:CrdbCols:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("CrdbCols"))
        {
            var report = await CrdbExplicitItem.Schema.Investigate();
            report.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
            report.Columns.Select(c => c.Name).Should().NotContain("rowid");
            report.Findings.Should().NotContain(f => f.Code == SchemaInvestigationCodes.ColumnUnmapped);
            (await CrdbExplicitItem.Get("k1"))!.Label.Should().Be("ok");
        }
    }

    private enum CrdbTier { Free = 0, Pro = 1 }

    [Storage(Name = UniqueRowidTable, Layout = StorageLayout.Columns)]
    private sealed class CrdbAccount : Entity<long>
    {
        public string DisplayName { get; set; } = "";
        public CrdbTier Tier { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    [Storage(Name = ExplicitPkTable, Layout = StorageLayout.Columns)]
    private sealed class CrdbExplicitItem : Entity
    {
        public string Label { get; set; } = "";
    }
}
