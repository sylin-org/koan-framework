using System.Globalization;
using Koan.Benchmarks.Data;
using Koan.Benchmarks.Harness;
using Koan.Benchmarks.Hosting;
using Koan.Benchmarks.Model;
using Koan.Data.Core;
using Microsoft.Data.Sqlite;

namespace Koan.Benchmarks.Scenarios;

/// <summary>
/// (b) What a projection saves. The same filtered query runs as full Entity hydration and as
/// <c>Where(...).Select(...)</c>, whose analyzed field list is pushed to the store; and both run over the same rows in
/// Koan's Document layout and in the Columns layout over a raw-SQL-seeded table, in one SQLite file.
/// </summary>
internal sealed class QueryProjectionScenario : IBenchmarkScenario
{
    private static readonly BenchmarkCase DocumentFull = new("query-projection/document-full", "Document layout: Where(category && active) hydrating full Entities");
    private static readonly BenchmarkCase DocumentSelect = new("query-projection/document-select", "Document layout: Where(category && active).Select(new CatalogRow(Id, Title))");
    private static readonly BenchmarkCase ColumnsFull = new("query-projection/columns-full", "Columns layout: Where(category && active) hydrating full Entities");
    private static readonly BenchmarkCase ColumnsSelect = new("query-projection/columns-select", "Columns layout: Where(category && active).Select(new CatalogRow(Id, Title))");

    public string Group => BenchmarkConstants.Groups.QueryProjection;

    public string Description =>
        $"Entity.Where(...).Select(...) projection pushdown versus full hydration on SQLite, Document layout versus Columns layout " +
        $"({BenchmarkConstants.Query.Rows:N0} identical rows per layout, {BenchmarkConstants.Query.Categories} categories).";

    public IReadOnlyList<BenchmarkCase> Cases { get; } = [DocumentFull, DocumentSelect, ColumnsFull, ColumnsSelect];

    public async Task Run(ScenarioRun run, CancellationToken ct)
    {
        var settings = BenchHostSettings.Sqlite(run.Workspace, "query-projection.db");
        var descriptions = SyntheticData.CatalogDescriptions(BenchmarkConstants.Query.Rows);

        ConsoleReport.Setup($"seeding {BenchmarkConstants.Query.Rows:N0} Columns rows with raw SQL");
        await SeedColumns(settings.ConnectionString, descriptions, ct);

        await using var host = await BenchHost.StartKoan(settings, ct);
        using var scope = host.Enter();

        ConsoleReport.Setup($"seeding {BenchmarkConstants.Query.Rows:N0} Document rows through Koan");
        await CatalogDocument.UpsertMany(Documents(descriptions), ct);

        // Rotate through every category so the measured loop never answers from one hot page.
        var categories = Enumerable.Range(0, BenchmarkConstants.Query.Categories)
            .Select(SyntheticData.CatalogCategory)
            .ToArray();
        string Category(int i) => categories[i % categories.Length];

        // Captured as a local, the way application code captures a value: the filter reads one closure member.
        var probe = categories[0];
        var documentRows = (await CatalogDocument.Where(item => item.Category == probe && item.Active)).Count;
        var documentProjected = (await CatalogDocument.Where(item => item.Category == probe && item.Active)
            .Select(item => new CatalogRow(item.Id, item.Title))).Count;
        var columnsRows = (await CatalogColumns.Where(item => item.Category == probe && item.Active)).Count;
        var columnsProjected = (await CatalogColumns.Where(item => item.Category == probe && item.Active)
            .Select(item => new CatalogRow(item.Id, item.Title))).Count;

        // The measured loop rotates through every category, so every category must answer the same non-zero number of
        // rows; otherwise the timings would blend different workloads (or empty answers) into one figure.
        var perCategory = categories
            .Select(category => Enumerable.Range(0, BenchmarkConstants.Query.Rows)
                .Count(i => SyntheticData.CatalogCategory(i) == category && SyntheticData.CatalogActive(i)))
            .ToArray();
        if (perCategory.Any(count => count == 0 || count != perCategory[0]))
        {
            var refusal = "the dataset answers a different number of rows per category (" +
                string.Join(", ", perCategory.Select(count => count.ToString(CultureInfo.InvariantCulture))) +
                "), so the rotating measured loop would blend unequal workloads";
            foreach (var benchmarkCase in Cases) run.Fail(benchmarkCase, refusal);
            SqliteConnection.ClearAllPools();
            return;
        }

        var expected = perCategory[0];
        var counts = new[] { documentRows, documentProjected, columnsRows, columnsProjected };
        if (counts.Any(count => count != expected))
        {
            var refusal = $"the four query shapes disagree with the dataset: expected {expected} rows, got " +
                $"document {documentRows}/{documentProjected}, columns {columnsRows}/{columnsProjected}";
            foreach (var benchmarkCase in Cases) run.Fail(benchmarkCase, refusal);
            SqliteConnection.ClearAllPools();
            return;
        }

        foreach (var benchmarkCase in Cases)
            run.Note(benchmarkCase, "rows per query", expected.ToString(CultureInfo.InvariantCulture));

        var plan = IterationPlans.Query(run.Mode);
        await run.Measure(DocumentFull, plan, async i =>
        {
            var category = Category(i);
            Consume((await CatalogDocument.Where(item => item.Category == category && item.Active)).Count);
        }, ct);

        await run.Measure(DocumentSelect, plan, async i =>
        {
            var category = Category(i);
            Consume((await CatalogDocument.Where(item => item.Category == category && item.Active)
                .Select(item => new CatalogRow(item.Id, item.Title))).Count);
        }, ct);

        await run.Measure(ColumnsFull, plan, async i =>
        {
            var category = Category(i);
            Consume((await CatalogColumns.Where(item => item.Category == category && item.Active)).Count);
        }, ct);

        await run.Measure(ColumnsSelect, plan, async i =>
        {
            var category = Category(i);
            Consume((await CatalogColumns.Where(item => item.Category == category && item.Active)
                .Select(item => new CatalogRow(item.Id, item.Title))).Count);
        }, ct);

        SqliteConnection.ClearAllPools();
    }

    private static IEnumerable<CatalogDocument> Documents(IReadOnlyList<string> descriptions)
    {
        for (var i = 0; i < BenchmarkConstants.Query.Rows; i++)
        {
            yield return new CatalogDocument
            {
                Id = SyntheticData.CatalogId(i),
                Title = $"Catalog item {i:D5}",
                Category = SyntheticData.CatalogCategory(i),
                Quantity = SyntheticData.CatalogQuantity(i),
                Active = SyntheticData.CatalogActive(i),
                Description = descriptions[i],
            };
        }
    }

    private static async Task SeedColumns(string connectionString, IReadOnlyList<string> descriptions, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = $"""
                CREATE TABLE {BenchmarkConstants.Query.ColumnsTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    title TEXT NOT NULL,
                    category TEXT NOT NULL,
                    quantity INTEGER NOT NULL,
                    active INTEGER NOT NULL,
                    description TEXT NOT NULL
                );
                """;
            await create.ExecuteNonQueryAsync(ct);
        }

        using var transaction = connection.BeginTransaction();
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            $"INSERT INTO {BenchmarkConstants.Query.ColumnsTable} (id, title, category, quantity, active, description) " +
            "VALUES ($id, $title, $category, $quantity, $active, $description)";
        var id = insert.Parameters.Add("$id", SqliteType.Text);
        var title = insert.Parameters.Add("$title", SqliteType.Text);
        var category = insert.Parameters.Add("$category", SqliteType.Text);
        var quantity = insert.Parameters.Add("$quantity", SqliteType.Integer);
        var active = insert.Parameters.Add("$active", SqliteType.Integer);
        var description = insert.Parameters.Add("$description", SqliteType.Text);
        for (var i = 0; i < BenchmarkConstants.Query.Rows; i++)
        {
            id.Value = SyntheticData.CatalogId(i);
            title.Value = $"Catalog item {i:D5}";
            category.Value = SyntheticData.CatalogCategory(i);
            quantity.Value = SyntheticData.CatalogQuantity(i);
            active.Value = SyntheticData.CatalogActive(i) ? 1 : 0;
            description.Value = descriptions[i];
            await insert.ExecuteNonQueryAsync(ct);
        }

        transaction.Commit();
    }

    /// <summary>Keeps the result count observable so no step of the query can be optimized away.</summary>
    private static void Consume(int count)
    {
        if (count < 0) throw new InvalidOperationException("A query returned a negative row count.");
    }
}
