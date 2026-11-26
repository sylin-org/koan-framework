using System.Reflection;
using System.Text.RegularExpressions;
using Koan.Core;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Connector.DuckDb.Initialization;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

public sealed partial class DuckDbAnalyticsProjectionSinkSpec
{
    private static readonly Type SinkType = typeof(DuckDbModule).Assembly
        .GetType("Koan.Data.Connector.DuckDb.Runtime.DuckDbAnalyticsProjectionSink", throwOnError: true)!;

    private static readonly MethodInfo ProjectionTableMethod = SinkType
        .GetMethod("ProjectionTable", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo StagingTableMethod = SinkType
        .GetMethod("StagingTable", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static string ProjectionTable(string recipe) => (string)ProjectionTableMethod.Invoke(null, [recipe])!;
    private static string StagingTable(string recipe) => (string)StagingTableMethod.Invoke(null, [recipe])!;

    [GeneratedRegex("^mat_[a-z0-9_]+_[0-9a-f]{12}$")]
    private static partial Regex StemAndHashPattern();

    [GeneratedRegex("^mat_[0-9a-f]{12}$")]
    private static partial Regex HashOnlyPattern();

    [Fact]
    public void ProjectionTable_is_injective_across_separators_casing_long_names_and_empty_stems()
    {
        var variants = new[]
        {
            "orders-by-status",
            "orders.by.status",
            "orders_by_status",
            "Orders_By_Status",
            "orders/by/status",
            "orders by status"
        };

        var tables = variants.Select(ProjectionTable).ToArray();
        tables.Should().OnlyHaveUniqueItems("every separator and case variant must hash to its own table");
        foreach (var table in tables)
            StemAndHashPattern().IsMatch(table).Should().BeTrue($"'{table}' should match mat_<stem>_<12hex>");

        // Empty-stem recipes fall back to mat_<12hex> and remain distinct.
        var emptyStemA = ProjectionTable("---");
        var emptyStemB = ProjectionTable("!!!");
        var emptyStemC = ProjectionTable("📊");
        HashOnlyPattern().IsMatch(emptyStemA).Should().BeTrue();
        HashOnlyPattern().IsMatch(emptyStemB).Should().BeTrue();
        HashOnlyPattern().IsMatch(emptyStemC).Should().BeTrue();
        new[] { emptyStemA, emptyStemB, emptyStemC }.Should().OnlyHaveUniqueItems();

        // Long names (> 40 chars) bound the stem to 40 chars while still distinguishing suffixes via SHA-256.
        var longA = new string('a', 45) + "-one";
        var longB = new string('a', 45) + "-two";
        var tableA = ProjectionTable(longA);
        var tableB = ProjectionTable(longB);
        tableA.Should().NotBe(tableB);
        tableA.Length.Should().Be("mat_".Length + 40 + 1 + 12);
    }

    [Fact]
    public void StagingTable_never_collides_with_recipe_suffixed_with_staging()
    {
        var fooTable = ProjectionTable("foo");
        var fooStaging = StagingTable("foo");
        var fooStagingRecipeTable = ProjectionTable("foo_staging");
        var fooStagingRecipeStaging = StagingTable("foo_staging");

        fooStaging.Should().Be("stg_" + fooTable[4..]);
        fooStaging.Should().NotBe(fooStagingRecipeTable);
        fooStaging.Should().NotBe(fooStagingRecipeStaging);
        fooTable.Should().NotBe(fooStagingRecipeTable);
    }

    [Fact]
    public async Task Sink_isolates_rows_and_staging_drops_across_colliding_recipe_names()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-duckdb-sink-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(root);
        var matPath = Path.Combine(root, "mat.duckdb");
        var dbPath = Path.Combine(root, "main.duckdb");

        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", $"Data Source={dbPath}")
                .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={matPath}")
                .ConfigureServices(services => services.AddKoan())
                .StartAsync(TestContext.Current.CancellationToken);

            var sink = host.Services.GetRequiredService<IAnalyticsProjectionSink>();
            var cols = new[]
            {
                new AnalyticsProjectionColumn("label", typeof(string)),
                new AnalyticsProjectionColumn("count", typeof(long))
            };
            var now = DateTimeOffset.UtcNow;

            var recipes = new[]
            {
                "orders-by-status",
                "orders.by.status",
                "orders_by_status",
                "Orders_By_Status",
                "foo_staging",
                "foo"
            };

            for (var i = 0; i < recipes.Length; i++)
            {
                var recipe = recipes[i];
                await sink.EnsureAsync(recipe, cols, TestContext.Current.CancellationToken);
                await sink.WriteRowsAsync(
                    recipe,
                    cols,
                    [new Dictionary<string, object?>(StringComparer.Ordinal) { ["label"] = recipe, ["count"] = (long)(i + 1) }],
                    now,
                    durationMs: 1,
                    trigger: "test",
                    TestContext.Current.CancellationToken);
            }

            // Re-writing "foo" drops StagingTable("foo") and must not disturb "foo_staging" or any separator/case sibling.
            await sink.WriteRowsAsync(
                "foo",
                cols,
                [new Dictionary<string, object?>(StringComparer.Ordinal) { ["label"] = "foo-updated", ["count"] = 99L }],
                now.AddSeconds(1),
                durationMs: 1,
                trigger: "test",
                TestContext.Current.CancellationToken);

            for (var i = 0; i < recipes.Length; i++)
            {
                var recipe = recipes[i];
                var rows = await sink.ReadRowsAsync(recipe, 10, 0, null, TestContext.Current.CancellationToken);
                rows.Should().ContainSingle();
                rows[0]["label"].Should().Be(recipe == "foo" ? "foo-updated" : recipe);
                Convert.ToInt64(rows[0]["count"]).Should().Be(recipe == "foo" ? 99L : i + 1L);
            }
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
