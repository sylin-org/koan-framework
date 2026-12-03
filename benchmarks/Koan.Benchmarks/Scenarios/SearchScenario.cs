using System.Globalization;
using System.Numerics.Tensors;
using Koan.Benchmarks.Data;
using Koan.Benchmarks.Harness;
using Koan.Benchmarks.Hosting;
using Koan.Benchmarks.Model;
using Koan.Core.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Search;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Benchmarks.Scenarios;

/// <summary>
/// (c) Lexical and vector search. Over the same 10,000 articles: <c>[Searchable]</c> on SQLite (native FTS5 BM25),
/// Koan's portable <c>Bm25Scorer</c> ranking the corpus in process, and the portable tier end to end (an Entity without
/// <c>[Searchable]</c>, so every query reads the candidates and scores them). Then exact k-NN over 10,000 unit vectors
/// of 1,536 dimensions: Koan's InMemory vector connector against a hand-written <c>TensorPrimitives</c> scan.
/// </summary>
internal sealed class SearchScenario : IBenchmarkScenario
{
    private static readonly BenchmarkCase Fts = new("search/fts5-bm25", "[Searchable] Article.Search(query, 20) on SQLite: native FTS5 BM25 tier");
    private static readonly BenchmarkCase Scorer = new("search/portable-bm25-scorer", "Bm25Scorer.Score over the 10,000 articles already in memory (ranking cost only)");
    private static readonly BenchmarkCase Portable = new("search/portable-search-end-to-end", "ArticlePlain.Search(query, 20) without [Searchable]: portable tier reads and ranks every row");
    private static readonly BenchmarkCase VectorKoan = new("search/vector-knn-koan-inmemory", "Vector<T>.Search top 10 over 10,000 x 1,536-dim points, InMemory vector connector");
    private static readonly BenchmarkCase VectorBaseline = new("search/vector-knn-baseline", "Hand-written TensorPrimitives cosine scan + top 10 over the same points (no Koan)");

    public string Group => BenchmarkConstants.Groups.Search;

    public string Description =>
        $"[Searchable] SQLite FTS5 BM25 versus the portable Bm25Scorer over {BenchmarkConstants.Search.Rows:N0} articles, and exact " +
        $"k-NN over {BenchmarkConstants.Search.VectorPoints:N0} x {BenchmarkConstants.Search.VectorDimensions:N0}-dimension vectors " +
        "(Koan InMemory vector connector versus a raw TensorPrimitives scan).";

    public IReadOnlyList<BenchmarkCase> Cases { get; } = [Fts, Scorer, Portable, VectorKoan, VectorBaseline];

    public async Task Run(ScenarioRun run, CancellationToken ct)
    {
        await RunLexical(run, ct);
        await RunVector(run, ct);
    }

    private static async Task RunLexical(ScenarioRun run, CancellationToken ct)
    {
        var settings = BenchHostSettings.Sqlite(run.Workspace, "search.db");
        var corpus = SyntheticData.Articles(BenchmarkConstants.Search.Rows);
        var queries = SyntheticData.SearchQueries;
        string Query(int i) => queries[i % queries.Length];

        await using var host = await BenchHost.StartKoan(settings, ct);
        using var scope = host.Enter();

        ConsoleReport.Setup($"seeding {BenchmarkConstants.Search.Rows:N0} [Searchable] articles (FTS5 triggers index each row)");
        foreach (var batch in Batches(corpus.Count))
            await Article.UpsertMany(batch.Select(i => new Article { Id = SyntheticData.ArticleId(i), Title = corpus[i].Title, Body = corpus[i].Body }), ct);

        ConsoleReport.Setup($"seeding {BenchmarkConstants.Search.Rows:N0} plain articles");
        foreach (var batch in Batches(corpus.Count))
            await ArticlePlain.UpsertMany(batch.Select(i => new ArticlePlain { Id = SyntheticData.ArticleId(i), Title = corpus[i].Title, Body = corpus[i].Body }), ct);

        var limit = BenchmarkConstants.Search.Limit;
        foreach (var benchmarkCase in new[] { Fts, Scorer, Portable })
        {
            run.Note(benchmarkCase, "corpus", $"{BenchmarkConstants.Search.Rows:N0} articles");
            run.Note(benchmarkCase, "queries", string.Join(" | ", queries));
        }

        // Native FTS5: prove the tier before timing it.
        var ftsHits = await Article.Search(queries[0], limit, ct);
        var ftsTier = ElectedSearchTier(host.Services, nameof(Article));
        if (ftsHits.Count == 0)
            run.Fail(Fts, $"Article.Search(\"{queries[0]}\") found nothing; the FTS5 index is empty or unreachable");
        else if (ftsTier is null)
            run.Fail(Fts, $"no {BenchmarkConstants.Search.SearchModeFactCode} fact was recorded for search:{nameof(Article)}; the tier is unproven");
        else if (!string.Equals(ftsTier, BenchmarkConstants.Search.NativeFtsMode, StringComparison.OrdinalIgnoreCase))
            run.Fail(Fts, $"Koan elected the '{ftsTier}' search tier for Article, not '{BenchmarkConstants.Search.NativeFtsMode}'");
        else
        {
            run.Note(Fts, "elected tier", ftsTier);
            run.Note(Fts, "hits for first query", ftsHits.Count.ToString(CultureInfo.InvariantCulture));
            await run.Measure(Fts, IterationPlans.NativeSearch(run.Mode), async i =>
            {
                if ((await Article.Search(Query(i), limit, ct)).Count == 0)
                    throw new InvalidOperationException($"FTS5 search for '{Query(i)}' returned nothing during measurement.");
            }, ct);
        }

        // Portable scorer alone: the corpus is loaded once; each operation parses the query and ranks every article.
        var loaded = await Article.All(ct);
        if (Koan.Data.Core.Model.EntityDescriptor.For(typeof(Article)).Search?.Fields is not { Count: > 0 } fields)
            run.Fail(Scorer, "Article declares no [Searchable] fields at runtime");
        else if (loaded.Count != BenchmarkConstants.Search.Rows)
            run.Fail(Scorer, $"expected {BenchmarkConstants.Search.Rows} articles in memory, loaded {loaded.Count}");
        else
        {
            var scoredHits = Bm25Scorer.Score(loaded, fields, SearchQueryParser.Parse(queries[0]), limit);
            run.Note(Scorer, "hits for first query", scoredHits.Count.ToString(CultureInfo.InvariantCulture));
            run.MeasureSync(Scorer, IterationPlans.PortableScorer(run.Mode), i =>
            {
                if (Bm25Scorer.Score(loaded, fields, SearchQueryParser.Parse(Query(i)), limit).Count == 0)
                    throw new InvalidOperationException($"Bm25Scorer found nothing for '{Query(i)}' during measurement.");
            }, ct);
        }

        // Portable tier end to end: what an Entity without [Searchable] pays per query.
        var portableHits = await ArticlePlain.Search(queries[0], limit, ct);
        var portableTier = ElectedSearchTier(host.Services, nameof(ArticlePlain));
        if (portableHits.Count == 0)
            run.Fail(Portable, $"ArticlePlain.Search(\"{queries[0]}\") found nothing");
        else if (portableTier is null)
            run.Fail(Portable, $"no {BenchmarkConstants.Search.SearchModeFactCode} fact was recorded for search:{nameof(ArticlePlain)}; the tier is unproven");
        else if (!string.Equals(portableTier, BenchmarkConstants.Search.PortableMode, StringComparison.OrdinalIgnoreCase))
            run.Fail(Portable, $"Koan elected the '{portableTier}' search tier for ArticlePlain, not '{BenchmarkConstants.Search.PortableMode}'");
        else
        {
            run.Note(Portable, "elected tier", portableTier);
            run.Note(Portable, "hits for first query", portableHits.Count.ToString(CultureInfo.InvariantCulture));
            await run.Measure(Portable, IterationPlans.PortableSearch(run.Mode), async i =>
            {
                if ((await ArticlePlain.Search(Query(i), limit, ct)).Count == 0)
                    throw new InvalidOperationException($"Portable search for '{Query(i)}' returned nothing during measurement.");
            }, ct);
        }

        SqliteConnection.ClearAllPools();
    }

    private static async Task RunVector(ScenarioRun run, CancellationToken ct)
    {
        var dimensions = BenchmarkConstants.Search.VectorDimensions;
        var top = BenchmarkConstants.Search.VectorTop;
        ConsoleReport.Setup($"generating {BenchmarkConstants.Search.VectorPoints:N0} x {dimensions:N0} unit vectors");
        var points = SyntheticData.UnitVectors(BenchmarkConstants.Search.VectorPoints, dimensions, seedOffset: 3);
        var queries = SyntheticData.UnitVectors(BenchmarkConstants.Search.VectorQueries, dimensions, seedOffset: 4);
        float[] QueryVector(int i) => queries[i % queries.Length];

        foreach (var benchmarkCase in new[] { VectorKoan, VectorBaseline })
        {
            run.Note(benchmarkCase, "points", $"{points.Length:N0} x {dimensions:N0} dims, cosine, top {top}");
            run.Note(benchmarkCase, "queries", $"{queries.Length} rotating unit vectors");
        }

        var baselineFirst = BruteForceTop(points, queries[0], top);
        var settings = BenchHostSettings.InMemory(run.Workspace, "bench-vector");
        await using (var host = await BenchHost.StartKoan(settings, koan => koan.Data
            .Source(BenchmarkConstants.DefaultSource)
            .Vector<EmbeddedPassage>(space => space
                .Name(BenchmarkConstants.Search.VectorSpace)
                .Dimensions(dimensions)
                .Metric(VectorMetric.Cosine)
                .Visibility(VectorVisibility.Session)), ct))
        {
            using var scope = host.Enter();
            ConsoleReport.Setup($"saving {points.Length:N0} points into the InMemory vector space");
            foreach (var batch in Batches(points.Length))
            {
                await Vector<EmbeddedPassage>.Save(
                    batch.Select(i => (SyntheticData.PassageId(i), points[i], (object?)null)).ToArray(), ct);
            }

            var first = await Vector<EmbeddedPassage>.Search(queries[0], static query => query.Top(BenchmarkConstants.Search.VectorTop), ct);
            // Both sides are exact cosine scans over the same unit vectors, so they must name the same top-k points in the
            // same order; a disagreement is a correctness defect, and a wrong answer is never timed against a right one.
            var expectedIds = baselineFirst.Select(SyntheticData.PassageId).ToArray();
            var actualIds = first.Items.Select(static item => item.Id).ToArray();
            if (first.Items.Count != top)
                run.Fail(VectorKoan, $"Vector<T>.Search returned {first.Items.Count} matches, expected {top}");
            else if (!actualIds.SequenceEqual(expectedIds, StringComparer.Ordinal))
                run.Fail(VectorKoan, $"Vector<T>.Search disagrees with the exact baseline top {top}: expected [{string.Join(", ", expectedIds)}], got [{string.Join(", ", actualIds)}]");
            else
            {
                run.Note(VectorKoan, $"top-{top} agrees with baseline", "yes (same ids, same order)");
                run.Note(VectorKoan, "execution", $"{first.Execution.Accuracy}, {first.Execution.Metric}");
                await run.Measure(VectorKoan, IterationPlans.VectorSearch(run.Mode), async i =>
                {
                    var result = await Vector<EmbeddedPassage>.Search(QueryVector(i), static query => query.Top(BenchmarkConstants.Search.VectorTop), ct);
                    if (result.Items.Count != BenchmarkConstants.Search.VectorTop)
                        throw new InvalidOperationException($"Vector search returned {result.Items.Count} matches during measurement.");
                }, ct);
            }
        }

        run.MeasureSync(VectorBaseline, IterationPlans.VectorSearch(run.Mode), i =>
        {
            if (BruteForceTop(points, QueryVector(i), top)[top - 1] < 0)
                throw new InvalidOperationException("The baseline scan found fewer than top-k points.");
        }, ct);
    }

    /// <summary>The selected tier Koan records as a runtime fact when it serves a search; null when no fact was recorded.</summary>
    private static string? ElectedSearchTier(IServiceProvider services, string entityName)
    {
        var facts = services.GetService<IKoanRuntimeFacts>()?.Current.Facts;
        if (facts is null) return null;
        var subject = $"search:{entityName}";
        return facts
            .LastOrDefault(fact =>
                string.Equals(fact.Code, BenchmarkConstants.Search.SearchModeFactCode, StringComparison.Ordinal) &&
                string.Equals(fact.Subject, subject, StringComparison.OrdinalIgnoreCase))
            ?.ReasonCode;
    }

    /// <summary>Exact cosine top-k: one similarity per point and an insertion into a k-slot ranking.</summary>
    private static int[] BruteForceTop(float[][] points, float[] query, int k)
    {
        var best = new int[k];
        var scores = new float[k];
        Array.Fill(best, -1);
        Array.Fill(scores, float.NegativeInfinity);
        for (var i = 0; i < points.Length; i++)
        {
            var score = TensorPrimitives.CosineSimilarity(points[i], query);
            if (score <= scores[k - 1]) continue;
            var slot = k - 1;
            while (slot > 0 && scores[slot - 1] < score)
            {
                scores[slot] = scores[slot - 1];
                best[slot] = best[slot - 1];
                slot--;
            }

            scores[slot] = score;
            best[slot] = i;
        }

        return best;
    }

    private static IEnumerable<IEnumerable<int>> Batches(int count)
    {
        const int batchSize = 1_000;
        for (var start = 0; start < count; start += batchSize)
            yield return Enumerable.Range(start, Math.Min(batchSize, count - start));
    }
}
