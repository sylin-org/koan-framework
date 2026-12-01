using Koan.Core;
using Koan.Core.Composition;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Pipeline;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 ruling Q4 &amp; 03b P5: on a <c>Managed</c> + <c>ReadWrite</c> source (where legacy provisioning
/// readiness is active), <c>Schema.Investigate()</c> performs zero row I/O, never triggers readiness/DDL,
/// returns refusals as findings, handles absent files/tables without creating them, works under a managed
/// scope, and leaves the readiness memo untouched.
/// </summary>
public sealed class SqliteSchemaInvestigationSpec : IDisposable
{
    public void Dispose() => ManagedFieldRegistry.Reset();

    [Fact]
    public async Task Columns_and_document_reports_succeed_with_zero_row_io_and_no_readiness_on_managed_readwrite()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-inv-{Guid.CreateVersion7():n}.db");
        var absentDbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-inv-absent-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        var absentCs = $"Data Source={absentDbPath};Pooling=False";

        try
        {
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE inv_customers (
                        id TEXT NOT NULL PRIMARY KEY,
                        display_name TEXT NOT NULL,
                        tier INTEGER NOT NULL,
                        legacy_flag TEXT NULL,
                        region TEXT NOT NULL
                    );
                    -- Undecodable value 'X' for enum-integer column 'tier': any row read would fail.
                    INSERT INTO inv_customers (id, display_name, tier, legacy_flag, region)
                    VALUES ('bad-1', 'Ada', 'X', NULL, 'EU');

                    CREATE TABLE inv_doc_table (
                        Id TEXT NOT NULL PRIMARY KEY,
                        Json TEXT NOT NULL,
                        extra_col TEXT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:Default:ConnectionString"] = cs,
                    ["Koan:Data:Sources:Absent:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:Absent:ConnectionString"] = absentCs
                })
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    using var _ = KoanCompositionScope.Enter(services);
                    ManagedFieldRegistry.Register(new ManagedFieldDescriptor(
                        StorageName: "__tenant",
                        ClrType: typeof(string),
                        ValueProvider: () => "tenant-a",
                        AppliesTo: t => t == typeof(ScopedDocumentEntity),
                        RequiredCapability: DataCaps.Isolation.RowScoped));
                })
                .StartAsync(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            // 1. Columns report succeeds despite undecodable row ('X' in tier)
            var colsReport = await InvCustomer.Schema.Investigate();
            colsReport.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
            colsReport.Layout.Should().Be(SchemaInvestigationCodes.LayoutColumns);
            colsReport.ContainerExists.Should().BeTrue();
            colsReport.PrimaryKey.Should().Equal("id");
            colsReport.ReadsServiceable.Should().BeTrue();
            colsReport.WritesServiceable.Should().BeFalse("unmapped NOT NULL column 'region' refuses inserts");
            colsReport.Columns.Where(c => c.BoundTo is null).Select(c => c.Name)
                .Should().BeEquivalentTo(["legacy_flag", "region"]);
            colsReport.Columns.Single(c => c.Name == "legacy_flag").SuggestedProperty.Should().NotBeNullOrWhiteSpace();
            colsReport.SuggestedEntitySource.Should().Contain("StorageLayout.Columns");

            // 2. Document report on existing document table with unowned column
            var docReport = await ExistingDocEntity.Schema.Investigate();
            docReport.Paradigm.Should().Be(SchemaParadigm.RelationalDocument);
            docReport.Layout.Should().Be(SchemaInvestigationCodes.LayoutDocument);
            docReport.ReadsServiceable.Should().BeTrue();
            docReport.Properties.Should().ContainSingle(p => p.State == SchemaBindingState.InDocument);
            docReport.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.UnownedColumns);

            // 3. Document report on flat table -> dry run
            var dryRun = await DryRunDocEntity.Schema.Investigate();
            dryRun.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
            dryRun.ReadsServiceable.Should().BeFalse();
            dryRun.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.LayoutDetectedColumns);
            dryRun.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.DryRun);
            dryRun.SuggestedEntitySource.Should().NotBeNullOrWhiteSpace();

            // 4. Absent DB file on Managed+ReadWrite -> Absent and creates no file
            var absentFileReport = await AbsentFileEntity.Schema.Investigate();
            absentFileReport.Paradigm.Should().Be(SchemaParadigm.Absent);
            absentFileReport.ContainerExists.Should().BeFalse();
            File.Exists(absentDbPath).Should().BeFalse("Investigate must not create an absent DB file");

            // 5. Document entity whose table is absent from existing DB -> Absent, sqlite_master unchanged, readiness memo untouched
            var masterBefore = await SnapshotSqliteMaster(cs);
            var absentTableReport = await MissingDocEntity.Schema.Investigate();
            absentTableReport.Paradigm.Should().Be(SchemaParadigm.Absent);
            absentTableReport.ContainerExists.Should().BeFalse();
            absentTableReport.ReadsServiceable.Should().BeTrue();
            (await SnapshotSqliteMaster(cs)).Should().Equal(masterBefore, "Investigate must not provision the absent table");

            // Subsequent Save still provisions the table via readiness (proving the readiness memo was untouched)
            await new MissingDocEntity { Id = "m1", Title = "provisioned-later" }.Save();
            (await MissingDocEntity.Get("m1"))!.Title.Should().Be("provisioned-later");

            // 6. Columns entity with B14 refusal returns Refusal finding instead of throwing SchemaMismatchException
            var refusedReport = await UnresolvedColumnsEntity.Schema.Investigate();
            refusedReport.ReadsServiceable.Should().BeFalse();
            refusedReport.WritesServiceable.Should().BeFalse();
            refusedReport.Findings.Should().Contain(f =>
                f.Code == SchemaInvestigationCodes.UnresolvedProperty &&
                f.Severity == SchemaFindingSeverity.Refusal);

            // 7. Tenant-scoped entity answers Schema.Investigate() without failing the scope guard
            var scopedReport = await ScopedDocumentEntity.Schema.Investigate();
            scopedReport.Paradigm.Should().Be(SchemaParadigm.RelationalDocument);
            scopedReport.ReadsServiceable.Should().BeTrue();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
            if (File.Exists(absentDbPath)) File.Delete(absentDbPath);
        }
    }

    private static async Task<string[]> SnapshotSqliteMaster(string connectionString)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT type || ':' || name || ':' || coalesce(sql, '') FROM sqlite_master ORDER BY type, name";
        var rows = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            rows.Add(reader.GetString(0));
        return rows.ToArray();
    }

    private enum InvTier { Free = 0, Pro = 1 }

    [Storage(Name = "inv_customers", Layout = StorageLayout.Columns)]
    private sealed class InvCustomer : Entity
    {
        public string DisplayName { get; set; } = "";
        public InvTier Tier { get; set; }
    }

    [Storage(Name = "inv_doc_table")]
    private sealed class ExistingDocEntity : Entity { public string Title { get; set; } = ""; }

    [Storage(Name = "inv_customers")]
    private sealed class DryRunDocEntity : Entity { public string DisplayName { get; set; } = ""; }

    [DataSource("Absent")]
    [Storage(Name = "inv_customers", Layout = StorageLayout.Columns)]
    private sealed class AbsentFileEntity : Entity { public string DisplayName { get; set; } = ""; }

    [Storage(Name = "missing_doc_table")]
    private sealed class MissingDocEntity : Entity { public string Title { get; set; } = ""; }

    [Storage(Name = "inv_customers", Layout = StorageLayout.Columns)]
    private sealed class UnresolvedColumnsEntity : Entity
    {
        public string DisplayName { get; set; } = "";
        public string MissingProperty { get; set; } = "";
    }

    [Storage(Name = "inv_doc_table")]
    private sealed class ScopedDocumentEntity : Entity { public string Title { get; set; } = ""; }
}
