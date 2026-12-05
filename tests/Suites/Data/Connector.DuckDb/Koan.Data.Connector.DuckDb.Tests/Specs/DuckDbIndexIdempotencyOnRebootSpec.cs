using DuckDB.NET.Data;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Connector.DuckDb.Runtime;
using Koan.Testing.Integration;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// Verifies that DuckDB index equivalence (<see cref="DuckDbDdlExecutor"/>) recognizes DuckDB's re-serialized
/// <c>duckdb_indexes().sql</c> AST output across all Koan index shapes so subsequent boots are zero-rebuild no-ops,
/// while genuine semantic drift (<c>Unique</c> flag, JSON path case) still triggers a single rebuild.
/// </summary>
public sealed class DuckDbIndexIdempotencyOnRebootSpec
{
    private const string SourceName = "IndexReboot";

    private const string ScalarTable = "idx_reboot_scalar";
    private const string ScalarIndex = "IX_idx_reboot_scalar_sku";

    private const string CompositeTable = "idx_reboot_composite";
    private const string CompositeIndex = "IX_idx_reboot_composite_cat_sku";

    private const string UniqueTable = "idx_reboot_unique";
    private const string UniqueIndex = "IX_idx_reboot_unique_code";

    private const string DottedTable = "App.Order#v1";
    private const string DottedIndex = "IX_App.Order#v1_ref";

    private const string DocTextTable = "idx_reboot_expr_text";
    private const string DocTextSkuIndex = "IX_idx_reboot_expr_text_sku";
    private const string DocTextCorrIndex = "IX_idx_reboot_expr_text_tag";

    private const string DocTypedTable = "idx_reboot_expr_typed";
    private const string DocTypedRankIndex = "IX_idx_reboot_expr_typed_rank";
    private const string DocTypedScoreIndex = "IX_idx_reboot_expr_typed_score";
    private const string DocTypedActiveIndex = "IX_idx_reboot_expr_typed_active";
    private const string DocumentEntityTable = "idx_reboot_doc_entity";

    [Fact(DisplayName = "DuckDb: all index shapes survive a second boot with zero creations and zero rebuilds")]
    public async Task Two_boots_across_all_index_shapes_never_rebuild_unchanged_indexes()
    {
        var ct = TestContext.Current.CancellationToken;
        var dbPath = NewDbPath("two-boot");
        try
        {
            Dictionary<string, (long Oid, string Sql)> boot1Snapshot;

            // Boot 1: fresh database provisions all 6 index shapes.
            using (DuckDbDdlExecutor.CaptureIndexMetrics(out var boot1))
            {
                await using (var host = await Boot(dbPath, ct))
                {
                    using var scope = host.Enter();
                    await new ScalarColumnsItem { Id = "s-1", Sku = "SKU-1" }.Save(ct);
                    await new CompositeColumnsItem { Id = "c-1", Category = "hardware", Sku = "SKU-1" }.Save(ct);
                    await new UniqueColumnsItem { Id = "u-1", Code = "CODE-1" }.Save(ct);
                    await new DottedColumnsItem { Id = "d-1", Reference = "REF-1" }.Save(ct);
                    await new DocumentTypedItem
                    {
                        Id = "dn-1",
                        Rank = 7,
                        Score = 98.5,
                        Active = true
                    }.Save(ct);
                }

                // Provision DuckDB-supported expression indexes directly through DuckDbDdlExecutor against the
                // real file so AST re-serialization (outer parens, quoted type names, string literal case) is exercised.
                await using (var raw = await OpenRaw(dbPath, ct))
                {
                    await Execute(raw, $"""
                        CREATE TABLE IF NOT EXISTS "{DocTypedTable}" ("Id" VARCHAR PRIMARY KEY, "Rank" INTEGER, "Score" DOUBLE, "Active" BOOLEAN);
                        CREATE TABLE IF NOT EXISTS "{DocTextTable}" ("Id" VARCHAR PRIMARY KEY, "Sku" VARCHAR, "Tag" VARCHAR);
                        """, ct);
                    var existing = await ReadAllIndexes(raw, ct);
                    foreach (var spec in ExpressionIndexSpecs())
                    {
                        if (!existing.ContainsKey(spec.IndexName))
                        {
                            var outcome = await DuckDbDdlExecutor.EnsureIndexForTest(
                                raw, spec.TableName, spec.IndexName, unique: false, spec.Expressions, ct);
                            outcome.Should().Be(DuckDbDdlExecutor.IndexOutcome.Created);
                        }
                    }

                    boot1Snapshot = await ReadAllIndexes(raw, ct);
                }

                boot1.Created.Should().BeGreaterThanOrEqualTo(6);
                boot1.Rebuilt.Should().Be(0);
            }

            boot1Snapshot.Keys.Should().Contain(
            [
                ScalarIndex,
                CompositeIndex,
                UniqueIndex,
                DottedIndex,
                DocTextSkuIndex,
                DocTextCorrIndex,
                DocTypedRankIndex,
                DocTypedScoreIndex,
                DocTypedActiveIndex
            ]);

            // Boot 2: same database must recognize DuckDB's re-serialized AST SQL with zero DDL mutations.
            Dictionary<string, (long Oid, string Sql)> boot2Snapshot;
            using (DuckDbDdlExecutor.CaptureIndexMetrics(out var boot2))
            {
                await using (var host = await Boot(dbPath, ct))
                {
                    using var scope = host.Enter();
                    (await ScalarColumnsItem.All(ct)).Should().ContainSingle();
                    (await CompositeColumnsItem.All(ct)).Should().ContainSingle();
                    (await UniqueColumnsItem.All(ct)).Should().ContainSingle();
                    (await DottedColumnsItem.All(ct)).Should().ContainSingle();
                    (await DocumentTypedItem.All(ct)).Should().ContainSingle();
                }

                await using (var raw = await OpenRaw(dbPath, ct))
                {
                    foreach (var spec in ExpressionIndexSpecs())
                    {
                        var outcome = await DuckDbDdlExecutor.EnsureIndexForTest(
                            raw, spec.TableName, spec.IndexName, unique: false, spec.Expressions, ct);
                        outcome.Should().Be(
                            DuckDbDdlExecutor.IndexOutcome.Unchanged,
                            $"index '{spec.IndexName}' re-serialized as '{boot1Snapshot[spec.IndexName].Sql}' must match Koan's DDL");
                    }

                    boot2Snapshot = await ReadAllIndexes(raw, ct);
                }

                boot2.Created.Should().Be(0);
                boot2.Rebuilt.Should().Be(0);
            }

            foreach (var (name, first) in boot1Snapshot)
            {
                boot2Snapshot.Should().ContainKey(name);
                DuckDbDdlExecutor.EquivalentForTest(boot2Snapshot[name].Sql, first.Sql).Should().BeTrue(
                    $"index '{name}' must remain semantically equivalent across reboot ('{first.Sql}' vs '{boot2Snapshot[name].Sql}')");
            }
        }
        finally
        {
            AppHost.Current = null;
            DeleteDb(dbPath);
        }
    }

    [Fact(DisplayName = "DuckDb: stale Unique flag or JSON path case mismatch triggers exactly one rebuild")]
    public async Task Stale_index_differences_trigger_single_rebuild_on_real_duckdb()
    {
        var ct = TestContext.Current.CancellationToken;
        var uniqueDbPath = NewDbPath("stale-unique");
        var jsonCaseDbPath = NewDbPath("stale-json-case");
        try
        {
            // 1. Pre-create a NON-unique index when UniqueColumnsItem requires Unique = true.
            long initialUniqueOid;
            await using (var raw = await OpenRaw(uniqueDbPath, ct))
            {
                await Execute(raw, $"""
                    CREATE TABLE "{UniqueTable}" ("Id" VARCHAR PRIMARY KEY, "Code" VARCHAR);
                    CREATE INDEX "{UniqueIndex}" ON "{UniqueTable}" ("Code");
                    """, ct);
                var initial = await ReadAllIndexes(raw, ct);
                initialUniqueOid = initial[UniqueIndex].Oid;
                initial[UniqueIndex].Sql.ToUpperInvariant().Should().NotContain("CREATE UNIQUE");
            }

            using (DuckDbDdlExecutor.CaptureIndexMetrics(out var rebuildMetrics))
            {
                await using var host = await Boot(uniqueDbPath, ct);
                using var scope = host.Enter();
                await new UniqueColumnsItem { Id = "u-1", Code = "CODE-1" }.Save(ct);
                rebuildMetrics.Rebuilt.Should().Be(1);
            }

            await using (var raw = await OpenRaw(uniqueDbPath, ct))
            {
                var updated = await ReadAllIndexes(raw, ct);
                updated[UniqueIndex].Oid.Should().NotBe(initialUniqueOid);
                updated[UniqueIndex].Sql.ToUpperInvariant().Should().Contain("CREATE UNIQUE");
            }

            using (DuckDbDdlExecutor.CaptureIndexMetrics(out var stableMetrics))
            {
                await using var host = await Boot(uniqueDbPath, ct);
                using var scope = host.Enter();
                (await UniqueColumnsItem.All(ct)).Should().ContainSingle();
                stableMetrics.Created.Should().Be(0);
                stableMetrics.Rebuilt.Should().Be(0);
            }

            // 2. Pre-create an expression index with lower-case string literal 'sku' when entity expects 'Sku'.
            const string staleTable = "idx_stale_doc";
            const string staleIndex = "IX_idx_stale_doc_Sku";
            var expectedExpr = $"coalesce({DuckDbProvider.QuoteIdentifier("Sku")}, 'Sku')";
            long initialCaseOid;

            await using (var raw = await OpenRaw(jsonCaseDbPath, ct))
            {
                await Execute(raw, $"""
                    CREATE TABLE "{staleTable}" ("Id" VARCHAR PRIMARY KEY, "Sku" VARCHAR);
                    CREATE INDEX "{staleIndex}" ON "{staleTable}" (coalesce("Sku", 'sku'));
                    """, ct);
                var initial = await ReadAllIndexes(raw, ct);
                initialCaseOid = initial[staleIndex].Oid;
                initial[staleIndex].Sql.Should().Contain("sku");

                using (DuckDbDdlExecutor.CaptureIndexMetrics(out var jsonRebuild))
                {
                    var outcome = await DuckDbDdlExecutor.EnsureIndexForTest(
                        raw, staleTable, staleIndex, unique: false, [expectedExpr], ct);
                    outcome.Should().Be(DuckDbDdlExecutor.IndexOutcome.Rebuilt);
                    jsonRebuild.Created.Should().Be(0);
                    jsonRebuild.Rebuilt.Should().Be(1);
                }

                var afterRebuild = await ReadAllIndexes(raw, ct);
                afterRebuild[staleIndex].Oid.Should().NotBe(initialCaseOid);
                afterRebuild[staleIndex].Sql.Should().Contain("'Sku'");
                afterRebuild[staleIndex].Sql.Should().NotContain("'sku'");

                using (DuckDbDdlExecutor.CaptureIndexMetrics(out var jsonStable))
                {
                    var outcome = await DuckDbDdlExecutor.EnsureIndexForTest(
                        raw, staleTable, staleIndex, unique: false, [expectedExpr], ct);
                    outcome.Should().Be(DuckDbDdlExecutor.IndexOutcome.Unchanged);
                    jsonStable.Created.Should().Be(0);
                    jsonStable.Rebuilt.Should().Be(0);
                }
            }
        }
        finally
        {
            AppHost.Current = null;
            DeleteDb(uniqueDbPath);
            DeleteDb(jsonCaseDbPath);
        }
    }

    [Theory(DisplayName = "DuckDb: Equivalent canonicalizes AST rewrites and preserves JSON key case sensitivity")]
    [InlineData(
        "CREATE INDEX IX_A ON Widget (Sku);",
        "CREATE INDEX \"IX_A\" ON \"Widget\" (\"Sku\")",
        true)]
    [InlineData(
        "CREATE INDEX IX_A ON main.Widget (Sku);",
        "CREATE INDEX IF NOT EXISTS \"IX_A\" ON \"Widget\" (\"Sku\")",
        true)]
    [InlineData(
        "CREATE INDEX \"IX_App.Order#v1_Ref\" ON main.\"App.Order#v1\" (Ref);",
        "CREATE INDEX \"IX_App.Order#v1_Ref\" ON \"App.Order#v1\" (\"Ref\")",
        true)]
    [InlineData(
        "CREATE INDEX IX_B ON \"My.Widget#p1\" ((Json ->> '$.\"Sku\"'));",
        "CREATE INDEX \"IX_B\" ON \"My.Widget#p1\" ((\"Json\" ->> '$.\"Sku\"'))",
        true)]
    [InlineData(
        "CREATE INDEX IX_B ON \"My.Widget#p1\" (Json ->> '$.\"Sku\"');",
        "CREATE INDEX \"IX_B\" ON \"My.Widget#p1\" ((\"Json\" ->> '$.\"Sku\"'))",
        true)]
    [InlineData(
        "CREATE UNIQUE INDEX IX_C ON Widget (CAST((Json -> '$.\"Score\"') AS DOUBLE));",
        "CREATE UNIQUE INDEX \"IX_C\" ON \"Widget\" (CAST(\"Json\" -> '$.\"Score\"' AS DOUBLE))",
        true)]
    [InlineData(
        "CREATE INDEX IX_D ON Widget (CAST((Json -> '$.\"Active\"') AS BOOLEAN), (Json ->> '$.\"Tag\"'));",
        "CREATE INDEX \"IX_D\" ON \"Widget\" (CAST(\"Json\" -> '$.\"Active\"' AS BOOLEAN), (\"Json\" ->> '$.\"Tag\"'))",
        true)]
    [InlineData(
        "CREATE INDEX \"Order\" ON \"Order\" (\"User\", \"Index\");",
        "CREATE INDEX \"Order\" ON \"Order\" (\"User\", \"Index\")",
        true)]
    [InlineData(
        "CREATE INDEX IX_B ON Widget ((Json ->> '$.\"sku\"'));",
        "CREATE INDEX \"IX_B\" ON \"Widget\" ((\"Json\" ->> '$.\"Sku\"'))",
        false)]
    [InlineData(
        "CREATE INDEX IX_C ON Widget (Sku);",
        "CREATE UNIQUE INDEX \"IX_C\" ON \"Widget\" (\"Sku\")",
        false)]
    [InlineData(
        "CREATE INDEX IX_Comp ON Widget (Sku, Category);",
        "CREATE INDEX \"IX_Comp\" ON \"Widget\" (\"Category\", \"Sku\")",
        false)]
    [InlineData(
        "CREATE INDEX IX_T ON Widget (CAST((Json -> '$.\"Score\"') AS BOOLEAN));",
        "CREATE INDEX \"IX_T\" ON \"Widget\" (CAST(\"Json\" -> '$.\"Score\"' AS DOUBLE))",
        false)]
    [InlineData(
        "CREATE INDEX IX_Op ON Widget ((Json -> '$.\"Sku\"'));",
        "CREATE INDEX \"IX_Op\" ON \"Widget\" ((\"Json\" ->> '$.\"Sku\"'))",
        false)]
    public void Equivalent_canonicalizes_duckdb_ast_variants_and_rejects_semantic_changes(
        string actual,
        string expected,
        bool shouldMatch)
    {
        DuckDbDdlExecutor.EquivalentForTest(actual, expected).Should().Be(shouldMatch);
    }

    private static IReadOnlyList<(string TableName, string IndexName, string[] Expressions)> ExpressionIndexSpecs() =>
    [
        (DocTextTable, DocTextSkuIndex, [$"lower({DuckDbProvider.QuoteIdentifier("Sku")})"]),
        (DocTextTable, DocTextCorrIndex, [$"coalesce({DuckDbProvider.QuoteIdentifier("Tag")}, 'TagLiteral')"]),
        (DocTypedTable, DocTypedRankIndex, [$"CAST({DuckDbProvider.QuoteIdentifier("Rank")} AS DOUBLE)"]),
        (DocTypedTable, DocTypedScoreIndex, [$"CAST({DuckDbProvider.QuoteIdentifier("Score")} AS DOUBLE)"]),
        (DocTypedTable, DocTypedActiveIndex, [$"CAST({DuckDbProvider.QuoteIdentifier("Active")} AS BOOLEAN)"])
    ];

    private static Task<IntegrationHost> Boot(string dbPath, CancellationToken ct) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                [$"Koan:Data:Sources:{SourceName}:Adapter"] = "duckdb",
                [$"Koan:Data:Sources:{SourceName}:ConnectionString"] = $"Data Source={dbPath};Pooling=True"
            })
            .ConfigureServices(static services => services.AddKoan(koan => koan
                .Data.Source(SourceName)
                .Map<ScalarColumnsItem>(map => map
                    .Container(ScalarTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Sku).Name("Sku"))
                .Map<CompositeColumnsItem>(map => map
                    .Container(CompositeTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Category).Name("Category")
                    .Property(item => item.Sku).Name("Sku"))
                .Map<UniqueColumnsItem>(map => map
                    .Container(UniqueTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Code).Name("Code"))
                .Map<DottedColumnsItem>(map => map
                    .Container(DottedTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Reference).Name("Reference"))))
            .Start(ct);

    private static async Task<DuckDBConnection> OpenRaw(string dbPath, CancellationToken ct)
    {
        var connection = new DuckDBConnection($"Data Source={dbPath}");
        await connection.OpenAsync(ct);
        return connection;
    }

    private static async Task Execute(DuckDBConnection raw, string sql, CancellationToken ct)
    {
        await using var command = raw.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Dictionary<string, (long Oid, string Sql)>> ReadAllIndexes(
        DuckDBConnection raw,
        CancellationToken ct)
    {
        var result = new Dictionary<string, (long Oid, string Sql)>(StringComparer.OrdinalIgnoreCase);
        await using var command = raw.CreateCommand();
        command.CommandText = "SELECT index_name, index_oid, sql FROM duckdb_indexes() WHERE schema_name = 'main'";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            var oid = Convert.ToInt64(reader.GetValue(1));
            var sql = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            result[name] = (oid, sql);
        }
        return result;
    }

    private static string NewDbPath(string label) =>
        Path.Combine(Path.GetTempPath(), $"koan-duckdb-idx-{label}-{Guid.CreateVersion7():N}.duckdb");

    private static void DeleteDb(string dbPath)
    {
        foreach (var file in new[] { dbPath, dbPath + ".wal" })
            if (File.Exists(file)) File.Delete(file);
    }

    [DataSource(SourceName)]
    private sealed class ScalarColumnsItem : Entity
    {
        [Index(Name = ScalarIndex)]
        public string Sku { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class CompositeColumnsItem : Entity
    {
        [Index(Name = CompositeIndex, Order = 0)]
        public string Category { get; set; } = "";

        [Index(Name = CompositeIndex, Order = 1)]
        public string Sku { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class UniqueColumnsItem : Entity
    {
        [Index(Name = UniqueIndex, Unique = true)]
        public string Code { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class DottedColumnsItem : Entity
    {
        [Index(Name = DottedIndex)]
        public string Reference { get; set; } = "";
    }

    [DataSource(SourceName)]
    [Storage(Name = DocumentEntityTable, Layout = StorageLayout.Document)]
    private sealed class DocumentTypedItem : Entity
    {
        public int Rank { get; set; }

        public double Score { get; set; }

        public bool Active { get; set; }
    }
}
