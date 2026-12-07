using System.Runtime.ExceptionServices;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.TestKit;

public abstract partial class VectorConformance<TFactory>
{
    private static readonly (string Id, Dictionary<string, object?> Meta)[] VectorFilterCorpus =
    [
        ("a", new() { ["Category"] = "legal",   ["Priority"] = 1L, ["Tags"] = new[] { "x", "y" } }),
        ("b", new() { ["Category"] = "legal",   ["Priority"] = 3L, ["Tags"] = new[] { "y", "z" } }),
        ("c", new() { ["Category"] = "finance", ["Priority"] = 2L, ["Tags"] = new[] { "x" } }),
        ("d", new() { ["Category"] = "finance", ["Priority"] = 5L }),
        ("e", new() {                            ["Priority"] = 4L, ["Tags"] = new[] { "z" } }),
    ];

    private static Filter VLeaf(string field, FilterOperator op, object? value) =>
        Filter.On(FieldPath.Of(field), op, FilterValue.Of(value));

    private static Filter VSet(string field, FilterOperator op, params object?[] values) =>
        Filter.On(FieldPath.Of(field), op, FilterValue.Many(values));

    // ==================== Vector & Data §9 mandates (never skipped) ====================

    [Fact(DisplayName = "V-M01/similarity-convergence/Family: declared metrics match reference formulas and undeclared metrics are refused")]
    public async Task SimilarityConvergence_matches_reference_formulas_per_metric()
    {
        RequireBackingStore();
        const double tolerance = 1e-3;
        using var partition = EntityContext.Partition(NewPartition("similarity-conv"));
        var failures = new List<Exception>();

        // Cosine: layer returns (c + 1) / 2
        try
        {
            await ProveMetric(VectorMetric.Cosine, async () =>
            {
                await Vector<VectorSimilarityCosineDoc>.Save("cos-same", Point(1, 0));
                await Vector<VectorSimilarityCosineDoc>.Save("cos-diag", Point(1, 1));
                await Vector<VectorSimilarityCosineDoc>.Save("cos-ortho", Point(0, 1));
                await Vector<VectorSimilarityCosineDoc>.Save("cos-opp", Point(-1, 0));
                await Settle<VectorSimilarityCosineDoc>("cos-opp", Point(1, 0));

                var cosine = await Vector<VectorSimilarityCosineDoc>.Search(Point(1, 0), q => q.Top(10));
                var cosById = cosine.Items.ToDictionary(static x => x.Id, static x => x.Similarity, StringComparer.Ordinal);
                Output.WriteLine($"Cosine: same={cosById.GetValueOrDefault("cos-same", double.NaN):F6}, diag={cosById.GetValueOrDefault("cos-diag", double.NaN):F6}, ortho={cosById.GetValueOrDefault("cos-ortho", double.NaN):F6}, opp={cosById.GetValueOrDefault("cos-opp", double.NaN):F6}");
                cosById["cos-same"].Should().BeApproximately(1.0d, tolerance);
                cosById["cos-diag"].Should().BeApproximately((Math.Sqrt(0.5d) + 1.0d) / 2.0d, tolerance);
                cosById["cos-ortho"].Should().BeApproximately(0.5d, tolerance);
                cosById["cos-opp"].Should().BeApproximately(0.0d, tolerance);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(ex);
        }

        // Euclidean: layer returns 1 / (1 + d)
        try
        {
            await ProveMetric(VectorMetric.Euclidean, async () =>
            {
                await Vector<VectorSimilarityEuclideanDoc>.Save("euc-zero", Point(0, 0));
                await Vector<VectorSimilarityEuclideanDoc>.Save("euc-unit", Point(1, 0));
                await Vector<VectorSimilarityEuclideanDoc>.Save("euc-five", Point(3, 4));
                await Settle<VectorSimilarityEuclideanDoc>("euc-five", Point(0, 0));

                var euclidean = await Vector<VectorSimilarityEuclideanDoc>.Search(Point(0, 0), q => q.Top(10));
                var eucById = euclidean.Items.ToDictionary(static x => x.Id, static x => x.Similarity, StringComparer.Ordinal);
                Output.WriteLine($"Euclidean: zero={eucById.GetValueOrDefault("euc-zero", double.NaN):F6}, unit={eucById.GetValueOrDefault("euc-unit", double.NaN):F6}, five={eucById.GetValueOrDefault("euc-five", double.NaN):F6}");
                eucById["euc-zero"].Should().BeApproximately(1.0d, tolerance);
                eucById["euc-unit"].Should().BeApproximately(0.5d, tolerance);
                eucById["euc-five"].Should().BeApproximately(1.0d / 6.0d, tolerance);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(ex);
        }

        // DotProduct: layer returns sigmoid(p) = 1 / (1 + exp(-p))
        try
        {
            await ProveMetric(VectorMetric.DotProduct, async () =>
            {
                await Vector<VectorSimilarityDotProductDoc>.Save("dot-pos", Point(2, 0));
                await Vector<VectorSimilarityDotProductDoc>.Save("dot-zero", Point(0, 1));
                await Vector<VectorSimilarityDotProductDoc>.Save("dot-neg", Point(-1, 0));
                await Settle<VectorSimilarityDotProductDoc>("dot-neg", Point(1, 0));

                var dot = await Vector<VectorSimilarityDotProductDoc>.Search(Point(1, 0), q => q.Top(10));
                var dotById = dot.Items.ToDictionary(static x => x.Id, static x => x.Similarity, StringComparer.Ordinal);
                Output.WriteLine($"DotProduct: pos={dotById.GetValueOrDefault("dot-pos", double.NaN):F6}, zero={dotById.GetValueOrDefault("dot-zero", double.NaN):F6}, neg={dotById.GetValueOrDefault("dot-neg", double.NaN):F6}");
                dotById["dot-pos"].Should().BeApproximately(1.0d / (1.0d + Math.Exp(-2.0d)), tolerance);
                dotById["dot-zero"].Should().BeApproximately(0.5d, tolerance);
                dotById["dot-neg"].Should().BeApproximately(1.0d / (1.0d + Math.Exp(1.0d)), tolerance);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(ex);
        }

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("One or more metrics failed similarity convergence.", failures);
    }

    [Fact(DisplayName = "V-M02/scoped-identity/Family: same logical key stays distinct across partitions and tenants")]
    public async Task ScopedIdentity_isolates_same_logical_key_across_spaces_and_scopes()
    {
        RequireBackingStore();
        var pA = NewPartition("sid-a");
        var pB = NewPartition("sid-b");

        using (EntityContext.Partition(pA))
            await Vector<VectorConformancePartitionDoc>.Save("shared-key", Point(1, 0));
        using (EntityContext.Partition(pB))
            await Vector<VectorConformancePartitionDoc>.Save("shared-key", Point(0, 1));

        using (EntityContext.Partition(pA))
        {
            var ptA = await Vector<VectorConformancePartitionDoc>.Get("shared-key");
            ptA.Should().NotBeNull();
            ptA!.Embedding.ToArray().Should().Equal(Point(1, 0), (l, r) => Math.Abs(l - r) <= 1e-4f);
            (await Vector<VectorConformancePartitionDoc>.Delete("shared-key")).Should().BeTrue();
        }
        using (EntityContext.Partition(pB))
        {
            var ptB = await Vector<VectorConformancePartitionDoc>.Get("shared-key");
            ptB.Should().NotBeNull();
            ptB!.Embedding.ToArray().Should().Equal(Point(0, 1), (l, r) => Math.Abs(l - r) <= 1e-4f);
        }

        using (EntityContext.Partition(NewPartition("sid-tenant")))
        {
            using (Tenant.Use("acme"))
                await Vector<VectorConformanceTenantDoc>.Save("shared-key", Point(1, 0));
            using (Tenant.Use("globex"))
                await Vector<VectorConformanceTenantDoc>.Save("shared-key", Point(0, 1));

            using (Tenant.Use("acme"))
            {
                var ptAcme = await Vector<VectorConformanceTenantDoc>.Get("shared-key");
                ptAcme.Should().NotBeNull();
                ptAcme!.Embedding.ToArray().Should().Equal(Point(1, 0), (l, r) => Math.Abs(l - r) <= 1e-4f);
                (await Vector<VectorConformanceTenantDoc>.Delete("shared-key")).Should().BeTrue();
            }
            using (Tenant.Use("globex"))
            {
                var ptGlobex = await Vector<VectorConformanceTenantDoc>.Get("shared-key");
                ptGlobex.Should().NotBeNull();
                ptGlobex!.Embedding.ToArray().Should().Equal(Point(0, 1), (l, r) => Math.Abs(l - r) <= 1e-4f);
            }
        }
    }

    [Fact(DisplayName = "V-M03/embedding-validation/Framework: wrong dimension, non-finite, and zero cosine vectors are rejected on write and query")]
    public async Task EmbeddingValidation_rejects_wrong_dimension_nonfinite_and_zero_cosine_on_write_and_query()
    {
        RequireBackingStore();
        using var partition = EntityContext.Partition(NewPartition("emb-val"));

        float[][] bad =
        [
            [],
            [1f, 0f],
            Point(float.NaN),
            Point(float.PositiveInfinity),
            Point(float.NegativeInfinity),
            Point(0f, 0f)
        ];

        foreach (var vector in bad)
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Vector<VectorConformancePartitionDoc>.Save("bad-write", vector));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Vector<VectorConformancePartitionDoc>.Search(vector, q => q.Top(5)));
        }
    }

    [Fact(DisplayName = "V-M04/filter-convergence/Family: vector metadata filters match DictionaryFilterEvaluator oracle")]
    public async Task FilterConvergence_matches_dictionary_oracle()
    {
        RequireBackingStore();
        using var partition = EntityContext.Partition(NewPartition("filter-conv"));

        foreach (var (id, meta) in VectorFilterCorpus)
        {
            await Vector<VectorConformancePartitionDoc>.Save(id, Point(1, 0), meta);
            await Settle<VectorConformancePartitionDoc>(id, Point(1, 0));
        }

        (string Name, Filter Filter)[] cases =
        [
            ("Eq", Filter.Eq("Category", "legal")),
            ("Ne", VLeaf("Category", FilterOperator.Ne, "legal")),
            ("Gt", VLeaf("Priority", FilterOperator.Gt, 3L)),
            ("Gte", VLeaf("Priority", FilterOperator.Gte, 3L)),
            ("Lt", VLeaf("Priority", FilterOperator.Lt, 3L)),
            ("Lte", VLeaf("Priority", FilterOperator.Lte, 3L)),
            ("In", Filter.In("Category", ["legal", "finance"])),
            ("Nin", VSet("Category", FilterOperator.Nin, "legal")),
            ("Between", Filter.All(VLeaf("Priority", FilterOperator.Gte, 2L), VLeaf("Priority", FilterOperator.Lte, 4L))),
            ("Has", VLeaf("Tags", FilterOperator.Has, "x")),
            ("HasAny", VSet("Tags", FilterOperator.HasAny, "z", "x")),
            ("HasAll", VSet("Tags", FilterOperator.HasAll, "x", "y")),
            ("HasNone", VSet("Tags", FilterOperator.HasNone, "x")),
            ("Size", VLeaf("Tags", FilterOperator.Size, 2)),
            ("Exists(true)", VLeaf("Category", FilterOperator.Exists, true)),
            ("Exists(false)", VLeaf("Category", FilterOperator.Exists, false)),
            ("StartsWith", VLeaf("Category", FilterOperator.StartsWith, "fin")),
            ("And", Filter.All(Filter.Eq("Category", "legal"), VLeaf("Priority", FilterOperator.Gte, 3L))),
            ("Or", Filter.Any(Filter.Eq("Category", "finance"), VLeaf("Priority", FilterOperator.Lte, 1L))),
            ("Not", Filter.Negate(Filter.Eq("Category", "legal")))
        ];

        foreach (var (name, filter) in cases)
        {
            var oracle = VectorFilterCorpus
                .Where(c => DictionaryFilterEvaluator.Compile(filter)(c.Meta))
                .Select(c => c.Id)
                .ToHashSet(StringComparer.Ordinal);

            var result = await Vector<VectorConformancePartitionDoc>.Search(
                Point(1, 0), q => q.Top(100).Where(filter));
            var actual = result.Items.Select(static item => item.Id).ToHashSet(StringComparer.Ordinal);
            actual.Should().BeEquivalentTo(oracle, $"vector filter '{name}' must match DictionaryFilterEvaluator");
        }
    }

    [Fact(DisplayName = "V-M05/read-your-writes/Adapter: writes and deletes are visible immediately without settling")]
    public async Task ReadYourWrites_observes_mutations_immediately()
    {
        RequireBackingStore();
        using var partition = EntityContext.Partition(NewPartition("ryw"));

        await Vector<VectorConformancePartitionDoc>.Save("ryw-1", Point(1, 0), new { Label = "v1" });
        (await Vector<VectorConformancePartitionDoc>.Get("ryw-1"))?.Embedding.ToArray()
            .Should().Equal(Point(1, 0), (l, r) => Math.Abs(l - r) <= 1e-4f);
        (await Vector<VectorConformancePartitionDoc>.Search(Point(1, 0), q => q.Top(10)))
            .Items.Select(static x => x.Id).Should().Contain("ryw-1");

        await Vector<VectorConformancePartitionDoc>.Save("ryw-1", Point(0, 1), new { Label = "v2" });
        (await Vector<VectorConformancePartitionDoc>.Get("ryw-1"))?.Embedding.ToArray()
            .Should().Equal(Point(0, 1), (l, r) => Math.Abs(l - r) <= 1e-4f);

        (await Vector<VectorConformancePartitionDoc>.Delete("ryw-1")).Should().BeTrue();
        (await Vector<VectorConformancePartitionDoc>.Get("ryw-1")).Should().BeNull();
        (await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), q => q.Top(10)))
            .Items.Select(static x => x.Id).Should().NotContain("ryw-1");

        var batch = Enumerable.Range(1, 5)
            .Select(i => ($"ryw-b{i}", Point(1, i * 0.1f), (object?)null))
            .ToArray();
        await Vector<VectorConformancePartitionDoc>.Save(batch);
        var ids = batch.Select(static b => b.Item1).ToArray();
        (await Vector<VectorConformancePartitionDoc>.Get(ids)).Select(static p => p?.Id).Should().Equal(ids);

        await Vector<VectorConformancePartitionDoc>.Delete(ids.Take(3));
        (await Vector<VectorConformancePartitionDoc>.Get(ids)).Select(static p => p?.Id)
            .Should().Equal([null, null, null, "ryw-b4", "ryw-b5"]);
    }

    [Fact(DisplayName = "V-M06/tenancy/Adapter: tenants are strictly isolated on reads, searches, and deletes")]
    public async Task ConformanceTenancy_isolates_vectors_across_tenants()
    {
        RequireBackingStore();
        using var partition = EntityContext.Partition(NewPartition("tenancy"));

        using (Tenant.Use("acme"))
        {
            await Vector<VectorConformanceTenantDoc>.Save("a1", PointA);
            await Vector<VectorConformanceTenantDoc>.Save("a2", Point(0.8f, 0.2f));
        }
        using (Tenant.Use("globex"))
        {
            await Vector<VectorConformanceTenantDoc>.Save("g1", PointB);
        }

        using (Tenant.Use("acme"))
        {
            var hits = await Vector<VectorConformanceTenantDoc>.Search(PointB, q => q.Top(10));
            hits.Items.Select(static i => i.Id).Should().BeEquivalentTo(["a1", "a2"]);
            (await Vector<VectorConformanceTenantDoc>.Get("g1")).Should().BeNull();
            (await Vector<VectorConformanceTenantDoc>.Delete("g1")).Should().BeFalse();
        }
        using (Tenant.Use("globex"))
        {
            var hits = await Vector<VectorConformanceTenantDoc>.Search(PointA, q => q.Top(10));
            hits.Items.Select(static i => i.Id).Should().Equal("g1");
            (await Vector<VectorConformanceTenantDoc>.Get("a1")).Should().BeNull();
            (await Vector<VectorConformanceTenantDoc>.Delete("a1")).Should().BeFalse();
        }
        using (Tenant.Use("acme"))
            (await Vector<VectorConformanceTenantDoc>.Get("a1")).Should().NotBeNull();
    }

    [Fact(DisplayName = "V-M07/managed-field/Framework: logical scope isolates without leaking managed keys")]
    public async Task ManagedFieldNoLeak_isolates_logical_scope_and_rejects_reserved_prefix()
    {
        RequireBackingStore();
        var scope = new AsyncLocal<string?>();
        try
        {
            await using var host = await Boot(koan => ConformanceScope.Logical("vmfnl", () => scope.Value, static t => t == typeof(VectorManagedFieldDoc)));
            using var partition = EntityContext.Partition(NewPartition("mfnl"));

            using (SetScope(scope, "A"))
                await Vector<VectorManagedFieldDoc>.Save("va", PointA, new { Title = "alpha" });
            using (SetScope(scope, "B"))
                await Vector<VectorManagedFieldDoc>.Save("vb", PointB, new { Title = "beta" });

            using (SetScope(scope, "A"))
            {
                (await Vector<VectorManagedFieldDoc>.Search(PointB, q => q.Top(10))).Items.Select(static i => i.Id).Should().Equal("va");
                (await Vector<VectorManagedFieldDoc>.Get("vb")).Should().BeNull();
                (await Vector<VectorManagedFieldDoc>.Delete("vb")).Should().BeFalse();
                var meta = Assert.IsType<DataObject>((await Vector<VectorManagedFieldDoc>.Get("va"))!.Metadata);
                meta.Properties.Select(static p => p.Name).Should().NotContain(ConformanceScope.StorageName("vmfnl"));
            }
            using (SetScope(scope, "B"))
                (await Vector<VectorManagedFieldDoc>.Get("vb")).Should().NotBeNull();

            using (SetScope(scope, "A"))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    Vector<VectorManagedFieldDoc>.Save("bad-reserved", PointA,
                        new Dictionary<string, object?> { ["__koan_injected"] = "x" }));
            }
        }
        finally
        {
            scope.Value = null;
        }
    }

    [Fact(DisplayName = "V-M08/failure-classification/Adapter: unreachable vector store classifies cleanly")]
    public async Task FailureClassification_classifies_unreachable_store()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        using var unreachableCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        unreachableCts.CancelAfter(TimeSpan.FromSeconds(15));
        IntegrationHost? unreachableHost = null;
        IDisposable? unreachableScope = null;
        try
        {
            var builder = KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSettings(SettingsForBoot());
            PointUnreachable(builder, ClosedPort(), "koan-fail-cred");
            builder.ConfigureServices(services => services.AddKoan(DeclareStandardSpaces));
            unreachableHost = await builder.Start(unreachableCts.Token);
            unreachableScope = unreachableHost.Enter();
            await Vector<VectorConformancePartitionDoc>.Save("unreachable-probe", Point(1, 0), ct: unreachableCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Assert.Fail("Unreachable vector store did not fail within 15s (driver retry/connection timeout is unbounded).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AdapterFailureAssertions.AssertClassifiedUnreachable(ex, unreachableHost);
        }
        finally
        {
            unreachableScope?.Dispose();
            if (unreachableHost is not null) await unreachableHost.DisposeAsync();
        }
    }

    [Fact(DisplayName = "V-M09/name-limits/Adapter: long partition names stay distinct within store grammar")]
    public async Task NameLimits_respects_store_grammar_and_isolates_long_partitions()
    {
        RequireBackingStore();
        var (longA, longB) = NameLimitsAssertions.LongPartitionPair();

        var factory = Host!.Services.GetRequiredService<IVectorAdapterFactory>();
        var namingCap = factory.GetNamingCapability(Host.Services);
        var grammar = (factory as INamingProvider)?.Names ?? NameGrammar.Unbounded;
        var variantA = StorageNameGenerator.Compose(typeof(VectorConformancePartitionDoc), longA, namingCap, grammar, source: "VectorConformance", services: Host.Services).Value;
        var variantB = StorageNameGenerator.Compose(typeof(VectorConformancePartitionDoc), longB, namingCap, grammar, source: "VectorConformance", services: Host.Services).Value;

        NameLimitsAssertions.AssertDistinctWithinGrammar(variantA, variantB, grammar);

        using (EntityContext.Partition(longA))
            await Vector<VectorConformancePartitionDoc>.Save("nl-a", PointA);
        using (EntityContext.Partition(longB))
            await Vector<VectorConformancePartitionDoc>.Save("nl-b", PointB);

        using (EntityContext.Partition(longA))
        {
            (await Vector<VectorConformancePartitionDoc>.Get("nl-a")).Should().NotBeNull();
            (await Vector<VectorConformancePartitionDoc>.Get("nl-b")).Should().BeNull();
            (await Vector<VectorConformancePartitionDoc>.Search(PointB, q => q.Top(10)))
                .Items.Select(static i => i.Id).Should().Equal("nl-a");
        }
        using (EntityContext.Partition(longB))
        {
            (await Vector<VectorConformancePartitionDoc>.Get("nl-b")).Should().NotBeNull();
            (await Vector<VectorConformancePartitionDoc>.Get("nl-a")).Should().BeNull();
            (await Vector<VectorConformancePartitionDoc>.Search(PointA, q => q.Top(10)))
                .Items.Select(static i => i.Id).Should().Equal("nl-b");
        }
    }

    // A store declares the metrics it serves (VectorProfile.Metrics): a declared metric is proved against the
    // reference formula, and an undeclared one must be refused with a correction rather than attempted.
    private async Task ProveMetric(VectorMetric metric, Func<Task> prove)
    {
        if (Host!.Services.GetRequiredService<IVectorAdapterFactory>() is not IVectorStoreFactory factory ||
            factory.VectorProfile.Metrics.Contains(metric))
        {
            await prove();
            return;
        }

        var refusal = await Assert.ThrowsAsync<NotSupportedException>(prove);
        refusal.Message.Should().Contain(metric.ToString()).And.Contain("Supported metrics");
        Output.WriteLine($"{metric} refused as declared: {refusal.Message}");
    }

    private static IDisposable SetScope(AsyncLocal<string?> slot, string value)
    {
        var previous = slot.Value;
        slot.Value = value;
        return new ScopePop(slot, previous);
    }

    private sealed class ScopePop(AsyncLocal<string?> slot, string? previous) : IDisposable
    {
        public void Dispose() => slot.Value = previous;
    }
}
