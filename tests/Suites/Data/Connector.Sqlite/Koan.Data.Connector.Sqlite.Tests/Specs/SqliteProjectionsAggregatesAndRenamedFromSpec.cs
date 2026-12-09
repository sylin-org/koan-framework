using System.Text.Json;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Sorting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// SQLite integration specs for Wave 16 (DATA-0180 / DATA-0181):
/// partial projection pushdown, scalar aggregates (<c>Exists</c>/<c>Sum</c>/<c>Avg</c>/<c>Min</c>/<c>Max</c>),
/// and <c>[RenamedFrom]</c> SQL <c>COALESCE</c> + read aliasing + <c>Schema.Backfill()</c>.
/// </summary>
public sealed class SqliteProjectionsAggregatesAndRenamedFromSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    public enum DocStatus
    {
        Draft = 0,
        Active = 1,
        Archived = 2
    }

    public sealed class DocMeta
    {
        public string Category { get; set; } = "";
        public int Priority { get; set; }
    }

    public sealed class ProjectedDoc : Entity
    {
        public string Title { get; set; } = "";
        public decimal Amount { get; set; }
        public DocStatus Status { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public bool IsPublished { get; set; }
        public DocMeta Meta { get; set; } = new();
        public List<string> Tags { get; set; } = [];
        public string? LargeUnprojectedPayload { get; set; }
    }

    [Storage(Name = "KOAN_WAVE16_RENAMED_DOC")]
    public sealed class RenamedDoc : Entity
    {
        [RenamedFrom("LegacyTitle")]
        public string Title { get; set; } = "";
        public int Version { get; set; }
    }

    [Fact(DisplayName = "Sqlite: .Select(...) pushes down scalar, enum, DateTimeOffset, and nested projections without transferring unprojected fields")]
    public async Task Projection_pushdown_roundtrips_and_avoids_unprojected_fields()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("wave16-projections"));

        var t1 = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 3, 2, 12, 30, 0, TimeSpan.FromHours(2));
        var t3 = new DateTimeOffset(2026, 3, 3, 15, 45, 0, TimeSpan.Zero);

        await ProjectedDoc.UpsertMany([
            new ProjectedDoc
            {
                Id = "d1",
                Title = "Alpha",
                Amount = 10.50m,
                Status = DocStatus.Active,
                CreatedAt = t1,
                IsPublished = true,
                Meta = new DocMeta { Category = "eng", Priority = 1 },
                Tags = ["fast", "sql"],
                LargeUnprojectedPayload = new string('A', 4096)
            },
            new ProjectedDoc
            {
                Id = "d2",
                Title = "Beta",
                Amount = 25.75m,
                Status = DocStatus.Archived,
                CreatedAt = t2,
                IsPublished = false,
                Meta = new DocMeta { Category = "ops", Priority = 2 },
                Tags = ["core"],
                LargeUnprojectedPayload = new string('B', 4096)
            },
            new ProjectedDoc
            {
                Id = "d3",
                Title = "Gamma",
                Amount = 40.00m,
                Status = DocStatus.Active,
                CreatedAt = t3,
                IsPublished = true,
                Meta = new DocMeta { Category = "eng", Priority = 3 },
                Tags = ["wave16"],
                LargeUnprojectedPayload = new string('C', 4096)
            }
        ]);

        // Direct repository check: ProjectionHandled == true and LargeUnprojectedPayload stays null (never transferred)
        var repo = (IQueryRepository<ProjectedDoc, string>)host.Services
            .GetRequiredService<IDataService>()
            .GetRepository<ProjectedDoc, string>();

        var rawResult = await repo.Query(QueryDefinition.All
            .Where(Filter.Eq(nameof(ProjectedDoc.Status), DocStatus.Active))
            .WithSort<ProjectedDoc>(s => s.OrderBy(x => x.Amount))
            .WithSelect([
                FieldPath.Of(nameof(ProjectedDoc.Id)),
                FieldPath.Of(nameof(ProjectedDoc.Title)),
                FieldPath.Of(nameof(ProjectedDoc.Amount)),
                FieldPath.Of(nameof(ProjectedDoc.Status)),
                FieldPath.Of(nameof(ProjectedDoc.CreatedAt)),
                FieldPath.Of(nameof(ProjectedDoc.IsPublished)),
                FieldPath.Of(nameof(ProjectedDoc.Meta), nameof(DocMeta.Category)),
                FieldPath.Of(nameof(ProjectedDoc.Tags))
            ]));

        rawResult.ProjectionHandled.Should().BeTrue();
        rawResult.Items.Should().HaveCount(2);
        rawResult.Items[0].Id.Should().Be("d1");
        rawResult.Items[0].Title.Should().Be("Alpha");
        rawResult.Items[0].Amount.Should().Be(10.50m);
        rawResult.Items[0].Status.Should().Be(DocStatus.Active);
        rawResult.Items[0].CreatedAt.Should().Be(t1);
        rawResult.Items[0].IsPublished.Should().BeTrue();
        rawResult.Items[0].Meta.Category.Should().Be("eng");
        rawResult.Items[0].Tags.Should().Equal("fast", "sql");
        rawResult.Items.Should().OnlyContain(item => item.LargeUnprojectedPayload == null);

        // Fluent Entity.Where(...).Select(...) across ToList, Page, First, Stream
        var list = await ProjectedDoc
            .Where(x => x.Status == DocStatus.Active)
            .Sort(s => s.OrderBy(x => x.Amount))
            .Select(x => new { x.Id, x.Title, x.Amount, x.Status, x.CreatedAt, Category = x.Meta.Category })
            .ToList();

        list.Should().HaveCount(2);
        list[0].Should().BeEquivalentTo(new
        {
            Id = "d1",
            Title = "Alpha",
            Amount = 10.50m,
            Status = DocStatus.Active,
            CreatedAt = t1,
            Category = "eng"
        });
        list[1].Id.Should().Be("d3");

        var page = await ProjectedDoc
            .Where(x => x.Amount >= 10m)
            .Sort(s => s.OrderBy(x => x.Amount))
            .Select(x => new { x.Id, x.Title, x.Amount })
            .Page(page: 2, size: 1);

        page.Should().ContainSingle();
        page[0].Should().BeEquivalentTo(new { Id = "d2", Title = "Beta", Amount = 25.75m });

        var first = await ProjectedDoc
            .Where(x => x.Status == DocStatus.Archived)
            .Select(x => new { x.Id, x.Title, x.Amount })
            .First();

        first.Should().NotBeNull();
        first!.Should().BeEquivalentTo(new { Id = "d2", Title = "Beta", Amount = 25.75m });

        var streamed = new List<(string Id, string Title, decimal Amount)>();
        await foreach (var row in ProjectedDoc
            .Where(x => x.IsPublished)
            .Sort(s => s.OrderBy(x => x.Title))
            .Select(x => new { x.Id, x.Title, x.Amount })
            .Stream())
        {
            streamed.Add((row.Id, row.Title, row.Amount));
        }
        streamed.Should().Equal(("d1", "Alpha", 10.50m), ("d3", "Gamma", 40.00m));
    }

    [Fact(DisplayName = "Sqlite: Exists, Sum, Avg, Min, and Max push down across filtered and empty sets")]
    public async Task Scalar_aggregates_and_exists_push_down()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("wave16-aggregates"));

        var baseTime = new DateTimeOffset(2026, 4, 1, 8, 0, 0, TimeSpan.Zero);

        await ProjectedDoc.UpsertMany([
            new ProjectedDoc { Id = "a1", Title = "One", Amount = 10m, Status = DocStatus.Active, CreatedAt = baseTime, IsPublished = true },
            new ProjectedDoc { Id = "a2", Title = "Two", Amount = 20m, Status = DocStatus.Active, CreatedAt = baseTime.AddHours(2), IsPublished = true },
            new ProjectedDoc { Id = "a3", Title = "Three", Amount = 60m, Status = DocStatus.Archived, CreatedAt = baseTime.AddHours(5), IsPublished = false }
        ]);

        (await ProjectedDoc.Where(x => x.Status == DocStatus.Active).Exists()).Should().BeTrue();
        (await ProjectedDoc.Where(x => x.Title == "Missing").Exists()).Should().BeFalse();

        (await ProjectedDoc.Where(x => x.Status == DocStatus.Active).Sum(x => x.Amount)).Should().Be(30m);
        (await ProjectedDoc.Where(x => x.Status == DocStatus.Active).Avg(x => x.Amount)).Should().Be(15m);
        (await ProjectedDoc.Where(x => x.Status == DocStatus.Active).Min(x => x.Amount)).Should().Be(10m);
        (await ProjectedDoc.Where(x => x.Status == DocStatus.Active).Max(x => x.Amount)).Should().Be(20m);
        (await ProjectedDoc.Where(x => x.IsPublished).Min(x => x.CreatedAt)).Should().Be(baseTime);
        (await ProjectedDoc.Where(x => x.IsPublished).Max(x => x.CreatedAt)).Should().Be(baseTime.AddHours(2));

        // Empty-set rules
        (await ProjectedDoc.Where(x => x.Title == "Missing").Sum(x => x.Amount)).Should().Be(0m);
        (await ProjectedDoc.Where(x => x.Title == "Missing").Avg(x => (decimal?)x.Amount)).Should().BeNull();
        (await ProjectedDoc.Where(x => x.Title == "Missing").Min(x => (decimal?)x.Amount)).Should().BeNull();
        (await ProjectedDoc.Where(x => x.Title == "Missing").Max(x => (decimal?)x.Amount)).Should().BeNull();
    }

    [Fact(DisplayName = "Sqlite: [RenamedFrom] resolves legacy JSON keys via SQL COALESCE, hydrates via alias, and converges on Schema.Backfill()")]
    public async Task RenamedFrom_coalesce_hydration_and_backfill()
    {
        RequireBackingStore();
        await using var host = await Boot();

        // Ensure the physical table exists and is empty
        await RenamedDoc.RemoveAll(RemoveStrategy.Fast);

        // Insert a legacy row directly with "LegacyTitle" instead of "Title"
        await using (var conn = new SqliteConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "KOAN_WAVE16_RENAMED_DOC" ("Id", "Json")
                VALUES ('legacy-1', '{"LegacyTitle":"Before Rename","Version":1}');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Canonical row alongside legacy row
        await new RenamedDoc { Id = "canon-1", Title = "After Rename", Version = 2 }.Save();

        // SQL COALESCE query matches the un-backfilled legacy row
        var matched = await RenamedDoc.Where(x => x.Title == "Before Rename").ToList();
        matched.Should().ContainSingle();
        matched[0].Id.Should().Be("legacy-1");
        matched[0].Title.Should().Be("Before Rename");

        // Point Get hydrates legacy alias into Title
        var loaded = await RenamedDoc.Get("legacy-1");
        loaded.Should().NotBeNull();
        loaded!.Title.Should().Be("Before Rename");
        loaded.Version.Should().Be(1);

        // Schema.Backfill() rewrites legacy JSON rows to the canonical property name
        await RenamedDoc.Schema.Backfill();

        await using (var verify = new SqliteConnection(Fixture.ConnectionString))
        {
            await verify.OpenAsync();
            await using var read = verify.CreateCommand();
            read.CommandText = """SELECT "Json" FROM "KOAN_WAVE16_RENAMED_DOC" WHERE "Id" = 'legacy-1';""";
            var json = (string)(await read.ExecuteScalarAsync())!;
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.TryGetProperty("Title", out var titleProp).Should().BeTrue();
            titleProp.GetString().Should().Be("Before Rename");
            doc.RootElement.TryGetProperty("LegacyTitle", out _).Should().BeFalse();
        }
    }
}
