using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

public sealed class DictionaryPathFilterAndColumnsInvestigateSpec
{
    [Fact]
    public async Task Dictionary_path_filters_and_linq_indexers_push_down_and_match_in_memory_oracle()
    {
        var dbPath = TempDb();
        try
        {
            await using var host = await StartHost($"Data Source={dbPath};Pooling=False");
            using var scope = host.Enter();

            GpuNode[] corpus =
            [
                new() { Id = "n1", Specs = new() { ["vram"] = 16.0 }, Meta = new() { ["tier"] = "gold" } },
                new() { Id = "n2", Specs = new() { ["vram"] = 24.0 }, Meta = new() { ["tier"] = "silver" } },
                new() { Id = "n3", Specs = new(), Meta = new() }
            ];
            await GpuNode.UpsertMany(corpus);

            var byPath = Filter.Path("Specs.vram", FilterOperator.Lte, 16.0);
            var byEq = Filter.PathEq("Meta.tier", "silver");
            var byLinq = LinqFilterCompiler.Compile<GpuNode>(e => e.Meta["tier"] == "gold");

            await PushdownGuard.NothingFallsBack(host.Services, "dictionary path filters", async () =>
            {
                (await Data<GpuNode, string>.All(QueryDefinition.All.Where(byPath))).Select(e => e.Id).Should().Equal("n1");
                (await GpuNode.Where(e => e.Meta["tier"] == "gold")).Select(e => e.Id).Should().Equal("n1");
                (await Data<GpuNode, string>.All(QueryDefinition.All.Where(byEq))).Select(e => e.Id).Should().Equal("n2");
            });

            InMemoryFilterEvaluator.Apply(corpus, byPath).Select(e => e.Id).Should().Equal("n1");
            InMemoryFilterEvaluator.Apply(corpus, byLinq).Select(e => e.Id).Should().Equal("n1");
            InMemoryFilterEvaluator.Apply(corpus, byEq).Select(e => e.Id).Should().Equal("n2");
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task Dictionary_key_holding_a_control_character_is_refused_before_any_sql_runs()
    {
        var dbPath = TempDb();
        try
        {
            await using var host = await StartHost($"Data Source={dbPath};Pooling=False");
            using var scope = host.Enter();
            await GpuNode.UpsertMany([new() { Id = "n1", Specs = new(), Meta = new() { ["tier"] = "gold" } }]);

            // Quotes and backslashes are escaped and addressed (DictionaryKeyConvergence proves that on every store).
            // A control character is what escaping cannot make safe: a NUL can end the statement text early.
            foreach (var control in new[] { (char)0, (char)10, (char)27 })
            {
                var hostile = Filter.On(FieldPath.Of("Meta", "ti" + control + "er"), FilterOperator.Eq, FilterValue.Of("none"));
                await FluentActions.Invoking(() => Data<GpuNode, string>.All(QueryDefinition.All.Where(hostile)))
                    .Should().ThrowAsync<NotSupportedException>().WithMessage("*control character*");
            }
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task Schema_investigate_emits_key_not_primary_with_composite_key_and_omits_insert_refusal_when_read_only()
    {
        var dbPath = TempDb();
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE comp_items (tenant_id TEXT NOT NULL, item_id TEXT NOT NULL, id TEXT NOT NULL, name TEXT NOT NULL, PRIMARY KEY (tenant_id, item_id));
                CREATE TABLE ro_items (id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, req_col TEXT NOT NULL);
                """);
            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            var comp = await CompItem.Schema.Investigate();
            comp.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.CompositeKey);
            comp.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.KeyNotPrimary);

            var ro = await RoItem.Schema.Investigate();
            ro.Findings.Should().ContainSingle(f => f.Code == SchemaInvestigationCodes.ColumnUnmapped && f.Subject == "req_col")
                .Which.Detail.Should().NotContain("inserts are refused");
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task IgnoreAmbientPartition_allows_columns_entity_inside_ambient_partition_without_breaking_default_refusal()
    {
        var dbPath = TempDb();
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE shared_ref (id TEXT NOT NULL PRIMARY KEY, label TEXT NOT NULL);
                INSERT INTO shared_ref (id, label) VALUES ('r1', 'Global');
                """);
            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            using (EntityContext.Partition("tenant-1"))
            {
                (await SharedRef.Get("r1"))!.Label.Should().Be("Global");
                (await SharedRef.Schema.Investigate()).ReadsServiceable.Should().BeTrue();
                await FluentActions.Invoking(() => StrictRef.Get("r1"))
                    .Should().ThrowAsync<NotSupportedException>()
                    .WithMessage($"{SchemaInvestigationCodes.PartitionUnsupported}:*");
            }
        }
        finally { Cleanup(dbPath); }
    }

    private static string TempDb() => Path.Combine(Path.GetTempPath(), $"koan-sqlite-v4a-{Guid.CreateVersion7():n}.db");
    private static void Cleanup(string dbPath) { SqliteConnection.ClearAllPools(); KoanTestFolder.DeleteDatabase(dbPath); }

    private static Task<IntegrationHost> StartHost(string cs) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = cs
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private static async Task Execute(string cs, string sql)
    {
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private sealed class GpuNode : Entity
    {
        public Dictionary<string, double> Specs { get; set; } = new();
        public Dictionary<string, string> Meta { get; set; } = new();
    }

    [Storage(Name = "comp_items", Layout = StorageLayout.Columns)]
    private sealed class CompItem : Entity { public string Name { get; set; } = ""; }
    [Storage(Name = "ro_items", Layout = StorageLayout.Columns, ReadOnly = true)]
    private sealed class RoItem : Entity { public string Name { get; set; } = ""; }
    [Storage(Name = "shared_ref", Layout = StorageLayout.Columns, IgnoreAmbientPartition = true)]
    private sealed class SharedRef : Entity { public string Label { get; set; } = ""; }
    [Storage(Name = "shared_ref", Layout = StorageLayout.Columns)]
    private sealed class StrictRef : Entity { public string Label { get; set; } = ""; }
}
