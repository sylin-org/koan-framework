using System.Globalization;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class VectorFilteringSpec
{
    [VectorAdapter("v6-unfiltered")]
    public sealed class UnfilteredDoc : Entity { }

    [VectorAdapter("v6-eq-only")]
    public sealed class EqOnlyDoc : Entity { }

    [VectorAdapter("v6-in-shortcircuit")]
    public sealed class ShortCircuitDoc : Entity { }

    [VectorAdapter("v6-scoped-plain")]
    public sealed class ScopedPlainDoc : Entity { }

    [VectorAdapter("v6-scoped-eq")]
    public sealed class ScopedEqDoc : Entity { }

    [VectorAdapter("v6-canonical")]
    public sealed class CanonicalDoc : Entity { }

    private static (string Id, Dictionary<string, object?> Meta)[] BuildCorpus() =>
    [
        ("c-legal-hi", new() { ["Category"] = "legal", ["Priority"] = 5L, ["Tags"] = new[] { "x", "y" } }),
        ("c-legal-lo", new() { ["Category"] = "legal", ["Priority"] = 1L, ["Tags"] = new[] { "y" } }),
        ("c-fin-mid", new() { ["Category"] = "finance", ["Priority"] = 3L, ["Tags"] = new[] { "x", "z" } }),
        ("c-fin-hi", new() { ["Category"] = "fintech", ["Priority"] = 4L, ["Tags"] = new[] { "w", "z" } }),
        ("c-null-cat", new() { ["Category"] = null, ["Priority"] = 2L, ["Tags"] = Array.Empty<string>() }),
        ("c-missing", new() { ["Priority"] = 3L, ["Tags"] = new[] { "x" } })
    ];

    private static (string Name, Filter Filter)[] ConvergenceCases() =>
    [
        ("Eq", Filter.Eq("Category", "legal")),
        ("Eq(null)", Filter.Eq("Category", null)),
        ("Ne", Filter.On(FieldPath.Of("Category"), FilterOperator.Ne, FilterValue.Of("legal"))),
        ("Gt", Filter.On(FieldPath.Of("Priority"), FilterOperator.Gt, FilterValue.Of(3L))),
        ("Gte", Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(3L))),
        ("Lt", Filter.On(FieldPath.Of("Priority"), FilterOperator.Lt, FilterValue.Of(3L))),
        ("Lte", Filter.On(FieldPath.Of("Priority"), FilterOperator.Lte, FilterValue.Of(3L))),
        ("In", Filter.In("Category", ["legal", "finance"])),
        ("In(empty)", Filter.On(FieldPath.Of("Category"), FilterOperator.In, FilterValue.Many(Array.Empty<object?>()))),
        ("Nin", Filter.On(FieldPath.Of("Category"), FilterOperator.Nin, FilterValue.Many(["legal"]))),
        ("Between", Filter.All(
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(2L)),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Lte, FilterValue.Of(4L)))),
        ("Has", Filter.On(FieldPath.Of("Tags"), FilterOperator.Has, FilterValue.Of("x"))),
        ("HasAny", Filter.On(FieldPath.Of("Tags"), FilterOperator.HasAny, FilterValue.Many(["z", "x"]))),
        ("HasAll", Filter.On(FieldPath.Of("Tags"), FilterOperator.HasAll, FilterValue.Many(["x", "y"]))),
        ("HasNone", Filter.On(FieldPath.Of("Tags"), FilterOperator.HasNone, FilterValue.Many(["x"]))),
        ("Size", Filter.On(FieldPath.Of("Tags"), FilterOperator.Size, FilterValue.Of(2))),
        ("Exists(true)", Filter.On(FieldPath.Of("Category"), FilterOperator.Exists, FilterValue.Of(true))),
        ("Exists(false)", Filter.On(FieldPath.Of("Category"), FilterOperator.Exists, FilterValue.Of(false))),
        ("StartsWith", Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("fin"))),
        ("And", Filter.All(
            Filter.Eq("Category", "legal"),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(3L)))),
        ("Or", Filter.Any(
            Filter.Eq("Category", "finance"),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Lte, FilterValue.Of(1L)))),
        ("Not", Filter.Negate(Filter.Eq("Category", "legal")))
    ];

    [Fact]
    public async Task FilterConvergence_matches_dictionary_oracle_with_IFilteredNearest_hidden()
    {
        var store = new PlainVectorStore();
        var factory = new TestVectorFactory(
            "v6-unfiltered",
            store,
            new StoreProfile(),
            new VectorProfile(maxSearchCandidates: 64, accuracy: VectorSearchAccuracy.Exact, reportsWriteOutcomes: true));

        await using var sp = Build<UnfilteredDoc>("unfiltered", factory);
        using (AppHost.PushScope(sp))
        {
            foreach (var (id, meta) in BuildCorpus())
                await Vector<UnfilteredDoc>.Save(id, [1f, 0f], VectorMetadata.FromDictionary(meta));

            foreach (var (name, filter) in ConvergenceCases())
            {
                var oracle = BuildCorpus()
                    .Where(c => DictionaryFilterEvaluator.Compile(filter)(c.Meta))
                    .Select(static c => c.Id)
                    .ToHashSet(StringComparer.Ordinal);

                var result = await Vector<UnfilteredDoc>.Search([1f, 0f], q => q.Top(20).Where(filter));
                var actual = result.Items.Select(static x => x.Id).ToHashSet(StringComparer.Ordinal);
                actual.Should().BeEquivalentTo(oracle, $"hidden IFilteredNearest must match oracle for '{name}'");
                result.Execution.Accuracy.Should().Be(VectorSearchAccuracy.Approximate);
                result.Execution.CandidatesConsidered.Should().Be(oracle.Count);
            }
        }
    }

    [Fact]
    public async Task FilterConvergence_with_Eq_only_spelling_pushes_Eq_and_evaluates_residuals_with_widening()
    {
        var store = new EqOnlyFilteredStore();
        var factory = new TestVectorFactory(
            "v6-eq-only",
            store,
            new StoreProfile(),
            new VectorProfile(maxSearchCandidates: 32, accuracy: VectorSearchAccuracy.Exact, reportsWriteOutcomes: true));

        await using var sp = Build<EqOnlyDoc>("eqonly", factory);
        using (AppHost.PushScope(sp))
        {
            foreach (var (id, meta) in BuildCorpus())
                await Vector<EqOnlyDoc>.Save(id, [1f, 0f], VectorMetadata.FromDictionary(meta));

            foreach (var (name, filter) in ConvergenceCases())
            {
                var oracle = BuildCorpus()
                    .Where(c => DictionaryFilterEvaluator.Compile(filter)(c.Meta))
                    .Select(static c => c.Id)
                    .ToHashSet(StringComparer.Ordinal);

                var result = await Vector<EqOnlyDoc>.Search([1f, 0f], q => q.Top(20).Where(filter));
                var actual = result.Items.Select(static x => x.Id).ToHashSet(StringComparer.Ordinal);
                actual.Should().BeEquivalentTo(oracle, $"Eq-only IFilteredNearest must match oracle for '{name}'");
            }

            // Pure Eq pushes cleanly with zero residual => Exact receipt and filtered Nearest invoked.
            store.FilteredNearestCount = 0;
            store.UnfilteredNearestCount = 0;
            var pureEq = await Vector<EqOnlyDoc>.Search([1f, 0f], q => q.Top(5).Where(Filter.Eq("Category", "legal")));
            pureEq.Execution.Accuracy.Should().Be(VectorSearchAccuracy.Exact);
            pureEq.Items.Select(static x => x.Id).Should().BeEquivalentTo(["c-legal-hi", "c-legal-lo"]);
            store.FilteredNearestCount.Should().Be(1);
            store.UnfilteredNearestCount.Should().Be(0);

            // And(Eq, Gte) splits: Eq goes native, Gte stays residual => Approximate receipt.
            store.FilteredNearestCount = 0;
            var splitAnd = await Vector<EqOnlyDoc>.Search([1f, 0f], q => q.Top(5).Where(Filter.All(
                Filter.Eq("Category", "legal"),
                Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(4L)))));
            splitAnd.Execution.Accuracy.Should().Be(VectorSearchAccuracy.Approximate);
            splitAnd.Items.Select(static x => x.Id).Should().Equal("c-legal-hi");
            store.FilteredNearestCount.Should().Be(1);
        }
    }

    [Fact]
    public async Task Residual_widening_doubles_candidates_until_top_survive_or_MaxSearchCandidates_reached()
    {
        var store = new EqOnlyFilteredStore();
        var factory = new TestVectorFactory(
            "v6-eq-only",
            store,
            new StoreProfile(),
            new VectorProfile(maxSearchCandidates: 10, accuracy: VectorSearchAccuracy.Exact, reportsWriteOutcomes: true));

        await using var sp = Build<EqOnlyDoc>("widen", factory);
        using (AppHost.PushScope(sp))
        {
            // Insert 6 matching Group=wanted rows; the 2 lowest-scored (nearest would only be seen once widened) carry Rank=10.
            await Vector<EqOnlyDoc>.Save("p1", [1.0f, 0.0f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p2", [0.99f, 0.14f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p3", [0.98f, 0.20f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p4", [0.97f, 0.24f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p5", [0.90f, 0.44f], new { Group = "wanted", Rank = 10L });
            await Vector<EqOnlyDoc>.Save("p6", [0.85f, 0.52f], new { Group = "wanted", Rank = 10L });
            await Vector<EqOnlyDoc>.Save("other", [1.0f, 0.0f], new { Group = "other", Rank = 10L });

            // Top(2) + Eq(Group=wanted) pushed + Gte(Rank, 10) residual -> starts at 4, doubles to 8.
            store.RequestedCandidates.Clear();
            var widened = await Vector<EqOnlyDoc>.Search([1f, 0f], q => q.Top(2).Where(Filter.All(
                Filter.Eq("Group", "wanted"),
                Filter.On(FieldPath.Of("Rank"), FilterOperator.Gte, FilterValue.Of(10L)))));
            widened.Items.Select(static x => x.Id).Should().Equal("p5", "p6");
            widened.Execution.Accuracy.Should().Be(VectorSearchAccuracy.Approximate);
            widened.Execution.CandidatesConsidered.Should().Be(2);
            store.RequestedCandidates.Should().ContainInOrder(4, 8);

            // Top(5) capped at MaxSearchCandidates=10 when fewer than 5 survive.
            await Vector<EqOnlyDoc>.Save("p7", [0.80f, 0.60f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p8", [0.75f, 0.66f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p9", [0.70f, 0.71f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p10", [0.65f, 0.76f], new { Group = "wanted", Rank = 1L });
            await Vector<EqOnlyDoc>.Save("p11", [0.60f, 0.80f], new { Group = "wanted", Rank = 1L });

            store.RequestedCandidates.Clear();
            var capped = await Vector<EqOnlyDoc>.Search([1f, 0f], q => q.Top(5).Where(
                Filter.On(FieldPath.Of("Rank"), FilterOperator.Gte, FilterValue.Of(10L))));
            capped.Items.Select(static x => x.Id).Should().Equal("other", "p5", "p6");
            store.RequestedCandidates.Should().Equal(10);
        }
    }

    [Fact]
    public async Task MatchesNone_empty_In_short_circuits_without_hitting_store()
    {
        var store = new InSupportingFilteredStore();
        var factory = new TestVectorFactory(
            "v6-in-shortcircuit",
            store,
            new StoreProfile(),
            new VectorProfile(maxSearchCandidates: 16, accuracy: VectorSearchAccuracy.Exact));

        await using var sp = Build<ShortCircuitDoc>("shortcircuit", factory);
        using (AppHost.PushScope(sp))
        {
            await Vector<ShortCircuitDoc>.Save("a", [1f, 0f], new { Category = "legal" });

            var empty = Filter.On(FieldPath.Of("Category"), FilterOperator.In, FilterValue.Many(Array.Empty<object?>()));
            var result = await Vector<ShortCircuitDoc>.Search([1f, 0f], q => q.Top(5).Where(empty));
            result.Items.Should().BeEmpty();
            result.Execution.CandidatesConsidered.Should().Be(0);
            store.NearestCalls.Should().Be(0);
        }
    }

    [Fact]
    public async Task Compose_refuses_non_identity_scope_predicate_that_store_cannot_push()
    {
        var nonMemoryProfile = new StoreProfile(memoryResident: false);
        var plainFactory = new TestVectorFactory("v6-scoped-plain", new PlainVectorStore(), nonMemoryProfile, new VectorProfile());
        var eqFactory = new TestVectorFactory("v6-scoped-eq", new EqOnlyFilteredStore(), nonMemoryProfile, new VectorProfile());

        // Plain non-memory store with active non-identity Ne contributor refuses at compose.
        await using (var sp = Build<ScopedPlainDoc>("plain-scope", plainFactory, s =>
            s.AddSingleton<IReadFilterContributor>(new StaticScopeContributor(typeof(ScopedPlainDoc),
                Filter.On(FieldPath.Of("vis"), FilterOperator.Ne, FilterValue.Of("hidden"))))))
        {
            var act = () => sp.GetRequiredService<IVectorService>().TryGetRepository<ScopedPlainDoc, string>();
            act.Should().Throw<NotSupportedException>();
        }

        // Eq-only store with Ne contributor refuses at compose.
        await using (var sp = Build<ScopedEqDoc>("eq-scope-ne", eqFactory, s =>
            s.AddSingleton<IReadFilterContributor>(new StaticScopeContributor(typeof(ScopedEqDoc),
                Filter.On(FieldPath.Of("vis"), FilterOperator.Ne, FilterValue.Of("hidden"))))))
        {
            var act = () => sp.GetRequiredService<IVectorService>().TryGetRepository<ScopedEqDoc, string>();
            act.Should().Throw<NotSupportedException>();
        }

        // Eq-only store with Eq contributor composes and pushes natively.
        var eqStore = new EqOnlyFilteredStore();
        var pushableFactory = new TestVectorFactory("v6-scoped-eq", eqStore, nonMemoryProfile, new VectorProfile());
        await using (var sp = Build<ScopedEqDoc>("eq-scope-eq", pushableFactory, s =>
            s.AddSingleton<IReadFilterContributor>(new StaticScopeContributor(typeof(ScopedEqDoc),
                Filter.Eq("vis", "public")))))
        {
            using (AppHost.PushScope(sp))
            {
                await Vector<ScopedEqDoc>.Save("h1", [1f, 0f], new { vis = "hidden" });
                await Vector<ScopedEqDoc>.Save("p1", [0f, 1f], new { vis = "public" });

                var result = await Vector<ScopedEqDoc>.Search([1f, 0f], q => q.Top(5));
                result.Items.Select(static x => x.Id).Should().Equal("p1");
                eqStore.FilteredNearestCount.Should().Be(1);
                eqStore.UnfilteredNearestCount.Should().Be(0);
            }
        }

        // OperationSourced managed-field predicate is excluded by CombineWriteStamped and does NOT fail compose.
        await using (var sp = Build<ScopedPlainDoc>("op-sourced", plainFactory, s =>
            s.AddSingleton<IReadFilterContributor>(new StaticScopeContributor(typeof(ScopedPlainDoc),
                Filter.Eq("__v6_archived", "live"))),
            declare: () => ManagedFieldRegistry.Register(new ManagedFieldDescriptor(
                StorageName: "__v6_archived",
                ClrType: typeof(bool),
                AppliesTo: t => t == typeof(ScopedPlainDoc)))))
        using (AppHost.PushScope(sp))
        {
            // The managed field is this host's declaration, so the compose reads it while this host is bound.
            sp.GetRequiredService<IVectorService>().TryGetRepository<ScopedPlainDoc, string>().Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Scoped_Clear_routes_through_IFilteredNearest_and_unscoped_Clear_calls_store_Clear()
    {
        var scopedStore = new EqOnlyFilteredStore();
        var scopedFactory = new TestVectorFactory("v6-scoped-eq", scopedStore, new StoreProfile(memoryResident: false), new VectorProfile());

        await using (var sp = Build<ScopedEqDoc>("scoped-clear", scopedFactory, s =>
            s.AddSingleton<IReadFilterContributor>(new StaticScopeContributor(typeof(ScopedEqDoc),
                Filter.Eq("vis", "public")))))
        {
            using (AppHost.PushScope(sp))
            {
                await Vector<ScopedEqDoc>.Save("h1", [1f, 0f], new { vis = "hidden" });
                await Vector<ScopedEqDoc>.Save("p1", [0f, 1f], new { vis = "public" });

                await Vector<ScopedEqDoc>.Clear();

                scopedStore.FilteredClearCount.Should().Be(1);
                scopedStore.UnfilteredClearCount.Should().Be(0);
                scopedStore.StoredKeys.Should().Equal("h1");
            }
        }

        var unscopedStore = new EqOnlyFilteredStore();
        var unscopedFactory = new TestVectorFactory("v6-eq-only", unscopedStore, new StoreProfile(), new VectorProfile());
        await using (var sp = Build<EqOnlyDoc>("unscoped-clear", unscopedFactory))
        {
            using (AppHost.PushScope(sp))
            {
                await Vector<EqOnlyDoc>.Save("p1", [1f, 0f], new { vis = "public" });
                await Vector<EqOnlyDoc>.Clear();

                unscopedStore.UnfilteredClearCount.Should().Be(1);
                unscopedStore.FilteredClearCount.Should().Be(0);
                unscopedStore.StoredKeys.Should().BeEmpty();
            }
        }
    }

    [Fact]
    public async Task CanonicalString_IndexedValueForm_formats_filter_leaf_values()
    {
        var store = new CanonicalRecordingStore();
        var factory = new TestVectorFactory(
            "v6-canonical",
            store,
            new StoreProfile(),
            new VectorProfile(indexedValueForm: IndexedValueForm.CanonicalString));

        var when = new DateTimeOffset(2026, 12, 6, 22, 30, 0, TimeSpan.Zero);
        await using var sp = Build<CanonicalDoc>("canonical", factory);
        using (AppHost.PushScope(sp))
        {
            await Vector<CanonicalDoc>.Save("a", [1f, 0f], new { Active = true, Count = 42, When = when });

            _ = await Vector<CanonicalDoc>.Search([1f, 0f], q => q.Top(5).Where(Filter.All(
                Filter.Eq("Active", true),
                Filter.On(FieldPath.Of("Count"), FilterOperator.Gt, FilterValue.Of(42)),
                Filter.Eq("When", when))));
        }

        store.ObservedLeaves.Should().Contain(("Active", "true"));
        store.ObservedLeaves.Should().Contain(("Count", "42"));
        store.ObservedLeaves.Should().Contain(("When", when.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task Rebuilt_pipeline_search_validates_hybrid_and_continuation_without_VectorCaps()
    {
        var store = new PlainVectorStore();
        var factory = new TestVectorFactory("v6-unfiltered", store, new StoreProfile(), new VectorProfile());
        await using var sp = Build<UnfilteredDoc>("caps-free", factory);
        using (AppHost.PushScope(sp))
        {
            await Vector<UnfilteredDoc>.Save("a", [1f, 0f], new { Group = "x" });

            var hybridAct = () => Vector<UnfilteredDoc>.Search([1f, 0f], q => q.Top(5).Text("hello"));
            (await hybridAct.Should().ThrowAsync<NotSupportedException>())
                .Which.Message.Should().Contain("lexical or hybrid search");

            var contAct = () => Vector<UnfilteredDoc>.Search([1f, 0f], q => q.Top(5).After("cursor"));
            (await contAct.Should().ThrowAsync<NotSupportedException>())
                .Which.Message.Should().Contain("continuation");
        }
    }

    private static ServiceProvider Build<TEntity>(
        string spaceName,
        IVectorStoreFactory factory,
        Action<IServiceCollection>? configure = null,
        Action? declare = null)
        where TEntity : class, IEntity<string>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoan(koan =>
        {
            koan.Data.Source("Default").Vector<TEntity>(s => s.Name(spaceName).Dimensions(2));
            declare?.Invoke();
        });
        services.RemoveAll<IVectorAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(factory);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class StaticScopeContributor(Type targetType, Filter predicate) : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input) => input.Entity.EntityType == targetType ? predicate : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool AppliesTo(Type entityType) => entityType == targetType;
        public bool ExcludesFromCache(Type entityType) => entityType == targetType;
    }

    private sealed class TestVectorFactory(
        string provider,
        IVectorStore<string> store,
        StoreProfile storeProfile,
        VectorProfile vectorProfile) : IVectorStoreFactory, IDataSourceNodeFactory
    {
        public string Provider { get; } = provider;
        public StoreProfile StoreProfile { get; } = storeProfile;
        public VectorProfile VectorProfile { get; } = vectorProfile;

        public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan) =>
            new() { Profile = new AdapterProfile { Names = ((INamingProvider)this).Names } };

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => (IVectorStore<TKey>)(object)store;
    }

    private class PlainVectorStore : IVectorStore<string>
    {
        protected readonly Dictionary<string, (StoredVector Stored, VectorSpace Space)> Points = new(StringComparer.Ordinal);

        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            var outcomes = new WriteOutcome[batch.Items.Count];
            for (var i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                var existed = Points.ContainsKey(item.Id.Value);
                Points[item.Id.Value] = (new StoredVector(item.Id, item.Embedding.ToArray(), VectorMetadata.Clone(item.Metadata)), space);
                outcomes[i] = existed ? WriteOutcome.Updated : WriteOutcome.Inserted;
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<StoredVector?>>(ids
                .Select(id => Points.TryGetValue(id.Value, out var entry) ? entry.Stored : null)
                .ToArray());

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<bool>>(ids.Select(id => Points.Remove(id.Value)).ToArray());

        public virtual Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
            => Task.FromResult(NearestCore(request, null));

        public virtual Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            long count = Points.Count;
            Points.Clear();
            return Task.FromResult<long?>(count);
        }

        protected IReadOnlyList<NativeHit> NearestCore(
            NearestRequest request,
            Func<IReadOnlyDictionary<string, object?>, bool>? predicate)
        {
            var query = request.Embedding.Span;
            var scored = new List<(StoredVector Item, double Score)>();
            foreach (var (stored, _) in Points.Values)
            {
                if (predicate is not null && !predicate(VectorCanonicalValues.ToMetadataBag(stored.Metadata)))
                    continue;
                var score = Cosine(query, stored.Embedding.Span);
                scored.Add((stored, score));
            }
            scored.Sort(static (l, r) =>
            {
                var cmp = r.Score.CompareTo(l.Score);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(l.Item.Id.Value, r.Item.Id.Value);
            });
            return scored.Take(request.Candidates)
                .Select(static x => new NativeHit(x.Item.Id, x.Score, VectorMetadata.Clone(x.Item.Metadata)))
                .ToArray();
        }

        private static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            double dot = 0, na = 0, nb = 0;
            for (var i = 0; i < a.Length; i++)
            {
                dot += a[i] * b[i];
                na += a[i] * a[i];
                nb += b[i] * b[i];
            }
            return na > 0 && nb > 0 ? dot / (Math.Sqrt(na) * Math.Sqrt(nb)) : 0d;
        }
    }

    private sealed class EqOnlyFilteredStore :
        PlainVectorStore,
        IFilteredNearest<Func<IReadOnlyDictionary<string, object?>, bool>>
    {
        public int FilteredNearestCount { get; set; }
        public int UnfilteredNearestCount { get; set; }
        public int FilteredClearCount { get; set; }
        public int UnfilteredClearCount { get; set; }
        public List<int> RequestedCandidates { get; } = [];
        public IReadOnlyCollection<string> StoredKeys => Points.Values.Select(static x => x.Stored.Id.LogicalKey).ToArray();

        public FilterSupport Support { get; } = FilterSupport.Uniform(
            nestedPaths: false,
            ignoreCase: false,
            FilterOperator.Eq) with { SupportsNegation = false };

        public Func<IReadOnlyDictionary<string, object?>, bool> And(IReadOnlyList<Func<IReadOnlyDictionary<string, object?>, bool>> operands)
            => bag => operands.All(op => op(bag));

        public Func<IReadOnlyDictionary<string, object?>, bool> Or(IReadOnlyList<Func<IReadOnlyDictionary<string, object?>, bool>> operands)
            => bag => operands.Any(op => op(bag));

        public Func<IReadOnlyDictionary<string, object?>, bool> Not(Func<IReadOnlyDictionary<string, object?>, bool> operand)
            => bag => !operand(bag);

        public Func<IReadOnlyDictionary<string, object?>, bool> Eq(FilterField field, object? value, bool ignoreCase)
            => bag => DictionaryFilterEvaluator.Compile(Filter.On(field.Path, FilterOperator.Eq, FilterValue.Of(value)))(bag);

        public override Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            UnfilteredNearestCount++;
            RequestedCandidates.Add(request.Candidates);
            return base.Nearest(request, space, ct);
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(
            NearestRequest request,
            Func<IReadOnlyDictionary<string, object?>, bool> filter,
            VectorSpace space,
            CancellationToken ct)
        {
            FilteredNearestCount++;
            RequestedCandidates.Add(request.Candidates);
            return Task.FromResult(NearestCore(request, filter));
        }

        public override Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            UnfilteredClearCount++;
            return base.Clear(space, ct);
        }

        public Task<long?> Clear(
            VectorSpace space,
            Func<IReadOnlyDictionary<string, object?>, bool> scope,
            CancellationToken ct)
        {
            FilteredClearCount++;
            var toRemove = Points
                .Where(kv => scope(VectorCanonicalValues.ToMetadataBag(kv.Value.Stored.Metadata)))
                .Select(static kv => kv.Key)
                .ToArray();
            foreach (var key in toRemove) Points.Remove(key);
            return Task.FromResult<long?>(toRemove.Length);
        }
    }

    private sealed class InSupportingFilteredStore : PlainVectorStore, IFilteredNearest<string>
    {
        public int NearestCalls { get; private set; }
        public FilterSupport Support { get; } = FilterSupport.Uniform(nestedPaths: false, ignoreCase: false, FilterOperator.Eq, FilterOperator.In);
        public string And(IReadOnlyList<string> operands) => "AND";
        public string Or(IReadOnlyList<string> operands) => "OR";
        public string Not(string operand) => "NOT";
        public string Eq(FilterField field, object? value, bool ignoreCase) => "EQ";
        public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => "IN";

        public override Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            NearestCalls++;
            return base.Nearest(request, space, ct);
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, string filter, VectorSpace space, CancellationToken ct)
        {
            NearestCalls++;
            return base.Nearest(request, space, ct);
        }

        public Task<long?> Clear(VectorSpace space, string scope, CancellationToken ct) => base.Clear(space, ct);
    }

    private sealed class CanonicalRecordingStore : PlainVectorStore, IFilteredNearest<string>
    {
        public List<(string Path, string? Value)> ObservedLeaves { get; } = [];
        public FilterSupport Support { get; } = FilterSupport.Uniform(
            nestedPaths: false,
            ignoreCase: false,
            FilterOperator.Eq,
            FilterOperator.Gt);

        public string And(IReadOnlyList<string> operands) => "AND";
        public string Or(IReadOnlyList<string> operands) => "OR";
        public string Not(string operand) => "NOT";

        public string Eq(FilterField field, object? value, bool ignoreCase)
        {
            ObservedLeaves.Add((field.Path.ToString(), value?.ToString()));
            return "EQ";
        }

        public string Gt(FilterField field, object? value)
        {
            ObservedLeaves.Add((field.Path.ToString(), value?.ToString()));
            return "GT";
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, string filter, VectorSpace space, CancellationToken ct)
            => base.Nearest(request, space, ct);

        public Task<long?> Clear(VectorSpace space, string scope, CancellationToken ct)
            => base.Clear(space, ct);
    }
}
