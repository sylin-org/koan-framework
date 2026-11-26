using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Conformance;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.TestKit;

/// <summary>
/// The reusable vector AODB conformance suite (ARCH-0103 §6), the vector-plane twin of the record-plane
/// <c>AodbConformanceSpecsBase</c>. Each adapter subclasses this with a real <c>AddKoan()</c> host (the adapter
/// configured + tenancy + the discoverable <see cref="VectorConformanceShardAxis"/>); the base proves, end-to-end, that
/// the vector plane realizes ALL THREE AODB isolation modes — and that the <see cref="ScopedVectorRepository"/> decorator
/// <b>declares</b> the matching capability tokens.
/// <para>
/// This binds each token to its proof (ARCH-0094, co-defined): the decorator declares
/// <see cref="DataCaps.Isolation.ContainerScoped"/>/<see cref="DataCaps.Isolation.DatabaseScoped"/> (the name-mangling
/// floor) always and <see cref="DataCaps.Isolation.RowScoped"/> when the inner adapter announces metadata filtering — an
/// adapter that declares a mode but does not realize it fails the matching behavioral cell; one that realizes but does
/// not declare fails <see cref="Declares_realized_isolation_modes"/>. Over-claim and under-claim both go red.
/// </para>
/// <para>
/// Note the vector Database mode is the <b>name-fold floor</b> (routed source → distinct collection name) on HTTP
/// adapters and a per-source physical store on the in-process adapters — distinct-source isolation is uniform, but
/// (unlike the record plane) there is no fail-closed-on-unconfigured-source: a name-fold adapter just names a new
/// collection. The Database cell therefore proves distinct-source isolation, not the record plane's external-only throw.
/// </para>
/// </summary>
public abstract class VectorAodbConformanceSpecsBase : IAsyncLifetime
{
    /// <summary>The two routed sources the Database cell drives (the ambient shard values).</summary>
    protected const string SourceA = "vshard_a";
    protected const string SourceB = "vshard_b";

    private static readonly float[] PointA = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
    private static readonly float[] PointB = [0f, 1f, 0f, 0f, 0f, 0f, 0f, 0f];

    protected IntegrationHost? Host { get; private set; }
    private string? _skip;
    private IDisposable? _hostScope;

    /// <summary>
    /// Boot the adapter's <c>AddKoan()</c> conformance host (tenancy + the shard axis discovered). Return a skip reason
    /// (e.g. Docker/backend unavailable) instead of a host to skip the whole suite. The base sets
    /// a flow-owned <see cref="AppHost"/> scope and tears the host down.
    /// </summary>
    protected abstract Task<(IntegrationHost? host, string? skip)> BootHostAsync();

    /// <summary>
    /// Hook for adapters whose vector store needs read-your-writes coaxing after a save (e.g. an async index with no
    /// synchronous-refresh knob — Weaviate's HNSW). Called after EACH save with the just-saved <paramref name="id"/> and
    /// its embedding <paramref name="query"/>, in the entity's current ambient scope, so an override can poll the
    /// own-scope search until that id is queryable. Default no-op — the in-process and synchronous-refresh adapters
    /// (RefreshMode/ConsistencyLevel) are immediately consistent.
    /// </summary>
    protected virtual Task SettleAsync<TEntity>(string id, float[] query) where TEntity : class, IEntity<string>
        => Task.CompletedTask;

    /// <summary>
    /// Hook to tear down an external backend (e.g. a Testcontainers container) a subclass started in
    /// <see cref="BootHostAsync"/>. Called by <see cref="DisposeAsync"/> AFTER the host is disposed. Default no-op — the
    /// in-process adapters (InMemoryVector, SqliteVec) have nothing external to stop.
    /// </summary>
    protected virtual ValueTask DisposeBackendAsync() => ValueTask.CompletedTask;

    public async ValueTask InitializeAsync()
    {
        var (host, skip) = await BootHostAsync().ConfigureAwait(false);
        Host = host;
        _skip = skip;
        if (host is not null) _hostScope = AppHost.PushScope(host.Services);
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        try
        {
            _hostScope?.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        try
        {
            if (Host is not null) await Host.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        try
        {
            await DisposeBackendAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Vector AODB host and backend teardown failed.", failures);
    }

    private void SkipIfUnavailable() => Assert.SkipWhen(_skip is not null, _skip ?? "");

    // Probe whether the adapter supports by-id vector retrieval (GetEmbedding). SearchEngine (ElasticSearch/OpenSearch)
    // and Milvus throw NotSupportedException — for them the kNN Search proves isolation alone and the stronger by-id
    // physical-separation check is skipped. Qdrant/Weaviate/InMemoryVector/SqliteVec support it and get the by-id proof.
    private static async Task<bool> SupportsGetEmbedding<TEntity>(string probeId) where TEntity : class, IEntity<string>
    {
        try { await Vector<TEntity>.GetEmbedding(probeId); return true; }
        catch (NotSupportedException) { return false; }
    }

    private IVectorSearchRepository<VectorConformanceTenantDoc, string> ResolveScopedRepo()
    {
        var vectors = (IVectorService)Host!.Services.GetRequiredService(typeof(IVectorService));
        return vectors.TryGetRepository<VectorConformanceTenantDoc, string>()
            ?? throw new InvalidOperationException("No vector adapter resolved for the conformance entity.");
    }

    /// <summary>The AODB isolation modules the vector decorator gates (ARCH-0094 Phase 1). Container + Database are the
    /// universal name-fold floor (<see cref="UnclaimedDisposition.Required"/>); RowScoped is
    /// <see cref="UnclaimedDisposition.FailClosed"/> — co-defined behaviorally by <see cref="Shared_tenant_overlay_isolates"/>
    /// (declared ⇒ the overlay isolates a kNN; under-claimed ⇒ a scoped read fails closed), so an honest pure-KNN store
    /// (e.g. SqliteVec) under-claims it without over-claiming.</summary>
    private static readonly (Capability Token, UnclaimedDisposition Disposition)[] Modules =
    {
        (DataCaps.Isolation.RowScoped, UnclaimedDisposition.FailClosed),
        (DataCaps.Isolation.ContainerScoped, UnclaimedDisposition.Required),
        (DataCaps.Isolation.DatabaseScoped, UnclaimedDisposition.Required),
    };

    /// <summary>The vector decorator's announced capabilities, read off the resolved <c>ScopedVectorRepository</c>
    /// (which merges the inner adapter's set with the framework isolation guarantees).</summary>
    private CapabilitySet ResolveCaps() => DataCaps.Describe(ResolveScopedRepo(), "scoped-vector");

    protected virtual bool RejectsZeroVectorForCosine => true;
    protected virtual VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Approximate;
    protected virtual int? ExpectedCandidatesConsidered => null;
    protected virtual bool? ExpectedBulkCapabilities => null;
    protected virtual bool ExpectsAtomicBatch => false;
    protected virtual bool SupportsBackendRestart => false;
    protected virtual Task RestartBackendAsync() => Task.CompletedTask;
    protected virtual int WarmPathIterations => 16;
    protected virtual TimeSpan WarmPathBudget => TimeSpan.FromSeconds(15);

    protected static float[] Point(float x, float y = 0f) => [x, y, 0f, 0f, 0f, 0f, 0f, 0f];

    protected IVectorSearchRepository<VectorConformancePartitionDoc, string> Repository() =>
        Host!.Services.GetRequiredService<IVectorService>()
            .TryGetRepository<VectorConformancePartitionDoc, string>()
        ?? throw new InvalidOperationException("Vector conformance repository did not resolve.");

    protected static object? Value(DataObject value, string name) =>
        Assert.Single(value.Properties, property => property.Name == name).Value;

    protected static void Space<TEntity>(
        VectorSpaceBuilder<TEntity> space,
        string name,
        VectorMetric metric = VectorMetric.Cosine)
        where TEntity : class, IEntity<string> => space
        .Name(name)
        .Dimensions(8)
        .Metric(metric)
        .Visibility(VectorVisibility.Session);

    protected sealed class FloatToleranceComparer(float tolerance) : IEqualityComparer<float>
    {
        public bool Equals(float left, float right) => Math.Abs(left - right) <= tolerance;
        public int GetHashCode(float value) => 0;
    }

    protected static async Task AssertReadOnlySourcePolicyAsync<TEntity>()
        where TEntity : class, IEntity<string>
    {
        using (EntityContext.Source("VectorReadOnly"))
        {
            await Vector<TEntity>.Sync();
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.Save("blocked", Point(1)));
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.Clear());
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.EnsureCreated());
        }
    }

    protected static async Task AssertExternalSourcePolicyAsync<TEntity>()
        where TEntity : class, IEntity<string>
    {
        using (EntityContext.Source("VectorExternal"))
        {
            Assert.Null(await Vector<TEntity>.Get("missing"));
            await Assert.ThrowsAsync<DataSourcePolicyException>(() => Vector<TEntity>.EnsureCreated());
        }
    }

    protected virtual Task ProveVectorAnnexCellAsync(string acceptanceId, string proof)
    {
        SkipIfUnavailable();
        return acceptanceId switch
        {
            "V-01" => ProveV01SpacePlanAsync(),
            "V-02" => ProveV02EmbeddingBoundariesAsync(),
            "V-03" => ProveV03UpsertAsync(),
            "V-04" => ProveV04DeleteAsync(),
            "V-05" => ProveV05GetManyAsync(),
            "V-06" => ProveV06MetadataAsync(),
            "V-07" => ProveV07SearchOrderAsync(),
            "V-08" => ProveV08SimilarityAsync(),
            "V-09" => ProveV09SpaceIntegrityAsync(),
            "V-10" => ProveV10ExecutionTruthAsync(),
            "V-11" => ProveV11SessionVisibilityAsync(),
            "V-12" => ProveV12EventualDeclineAsync(),
            "V-13" => ProveV13FilterAsync(),
            "V-14" => ProveV14HybridDeclineAsync(),
            "V-15" => ProveV15NamedSpaceDeclineAsync(),
            "V-16" => ProveV16ContinuationDeclineAsync(),
            "V-17" => ProveV17BulkAsync(),
            "V-18" => ProveV18AtomicityAsync(),
            "V-19" => ProveV19ExportDeclineAsync(),
            "V-20" => ProveV20LifecyclePolicyAsync(),
            "V-21" => ProveV21IsolationAsync(),
            "V-22" => ProveV22CoordinationAsync(),
            "V-23" => ProveV23FailureLifecycleAsync(),
            "V-24" => ProveV24WarmPathAsync(),
            _ => SkipUnregisteredAnnexCell(acceptanceId, proof)
        };
    }

    private Task SkipUnregisteredAnnexCell(string acceptanceId, string proof)
    {
        Assert.Skip($"{acceptanceId} provider proof seam is registered but not yet supplied: {proof}.");
        return Task.CompletedTask;
    }

    protected virtual async Task ProveV01SpacePlanAsync()
    {
        Assert.True(Vector<VectorConformancePartitionDoc>.IsAvailable);
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("bad-plan", [1f, 0f]));
        Assert.Contains("requires 8", error.Message, StringComparison.Ordinal);
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("bad-plan"));
    }

    protected virtual async Task ProveV02EmbeddingBoundariesAsync()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Vector<VectorConformancePartitionDoc>.Save("empty", []));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("nan", Point(float.NaN)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("infinite", Point(float.PositiveInfinity)));
        if (RejectsZeroVectorForCosine)
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Vector<VectorConformancePartitionDoc>.Save("zero", Point(0)));
        }
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("nan"));
    }

    protected virtual async Task ProveV03UpsertAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(2), new { Version = 1 });
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(0, 3), new { Version = 2 });
        await SettleAsync<VectorConformancePartitionDoc>("same", Point(0, 3));
        var point = Assert.IsType<VectorPoint<string>>(await Vector<VectorConformancePartitionDoc>.Get("same"));
        Assert.Equal(Point(0, 3), point.Embedding.ToArray(), new FloatToleranceComparer(0.00001f));
        Assert.Equal(2L, Convert.ToInt64(Value(Assert.IsType<DataObject>(point.Metadata), "Version")));
        Assert.Single((await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), query => query.Top(10))).Items);
    }

    protected virtual async Task ProveV04DeleteAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("delete", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("delete", Point(1));
        Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("delete"));
        Assert.False(await Vector<VectorConformancePartitionDoc>.Delete("delete"));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vector<VectorConformancePartitionDoc>.Delete("delete", canceled.Token));
    }

    protected virtual async Task ProveV05GetManyAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("one", Point(1));
        var points = await Vector<VectorConformancePartitionDoc>.Get(["one", "missing", "one"]);
        Assert.Equal(3, points.Count);
        Assert.Equal("one", points[0]!.Id);
        Assert.Null(points[1]);
        Assert.Equal("one", points[2]!.Id);
    }

    protected virtual async Task ProveV06MetadataAsync()
    {
        var bytes = new byte[] { 1, 2, 3 };
        await Vector<VectorConformancePartitionDoc>.Save("meta", Point(1), new
        {
            Title = "neutral",
            Detail = new { Count = 2 },
            Tags = new[] { "a", "b" },
            Blob = bytes
        });
        await SettleAsync<VectorConformancePartitionDoc>("meta", Point(1));
        bytes[0] = 9;
        var metadata = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta"))!.Metadata);
        Assert.Equal("neutral", Value(metadata, "Title"));
        Assert.Equal(2L, Convert.ToInt64(Value(Assert.IsType<DataObject>(Value(metadata, "Detail")), "Count")));
        Assert.Equal(2, Assert.IsType<DataArray>(Value(metadata, "Tags")).Items.Count);
        Assert.Equal([1, 2, 3], Assert.IsType<byte[]>(Value(metadata, "Blob")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("reserved", Point(1),
                new Dictionary<string, object?> { ["__koan_user"] = "collision" }));
    }

    protected virtual async Task ProveV07SearchOrderAsync()
    {
        foreach (var id in new[] { "c", "a", "b" })
        {
            await Vector<VectorConformancePartitionDoc>.Save(id, Point(1));
            await SettleAsync<VectorConformancePartitionDoc>(id, Point(1));
        }
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(2));
        Assert.Equal(["a", "b"], result.Items.Select(item => item.Id));
        Assert.Equal(2, result.Items.Select(item => item.Id).Distinct().Count());
        Assert.All(result.Items, item => Assert.InRange(item.Similarity, 0d, 1d));
        Assert.True(result.Items[0].Similarity >= result.Items[1].Similarity);
    }

    protected virtual async Task ProveV08SimilarityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("orthogonal", Point(0, 1));
        await Vector<VectorConformancePartitionDoc>.Save("opposite", Point(-1));
        await SettleAsync<VectorConformancePartitionDoc>("same", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("orthogonal", Point(0, 1));
        await SettleAsync<VectorConformancePartitionDoc>("opposite", Point(-1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(3));
        Assert.All(result.Items, item => Assert.InRange(item.Similarity, 0d, 1d));
        Assert.Equal(["same", "orthogonal", "opposite"], result.Items.Select(item => item.Id));
        Assert.True(result.Items[0].Similarity > result.Items[1].Similarity);
        Assert.True(result.Items[1].Similarity > result.Items[2].Similarity);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
    }

    protected virtual async Task ProveV09SpaceIntegrityAsync()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Space("other")));
        Assert.Contains("Available space: partition", error.Message, StringComparison.Ordinal);
    }

    protected virtual async Task ProveV10ExecutionTruthAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("two", Point(0, 1));
        await SettleAsync<VectorConformancePartitionDoc>("one", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("two", Point(0, 1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        Assert.Equal(ExpectedSearchAccuracy, result.Execution.Accuracy);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
        Assert.Equal(ExpectedCandidatesConsidered, result.Execution.CandidatesConsidered);
        Assert.Null(result.Continuation);
    }

    protected virtual async Task ProveV11SessionVisibilityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("visible", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("visible", Point(1));
        Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.Contains((await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10))).Items,
            item => item.Id == "visible");
        Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("visible"));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.DoesNotContain((await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10))).Items,
            item => item.Id == "visible");
    }

    protected virtual Task ProveV12EventualDeclineAsync()
    {
        var factory = Host!.Services.GetRequiredService<IVectorAdapterFactory>();
        var plan = new VectorSpacePlan("eventual", "events", 8, VectorMetric.Cosine, VectorVisibility.Eventual);
        Assert.Throws<NotSupportedException>(() =>
            factory.Create<VectorConformancePartitionDoc, string>(Host.Services, plan));
        return Task.CompletedTask;
    }

    protected virtual async Task ProveV13FilterAsync()
    {
        if (!Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters))
        {
            await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
                Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Where(Filter.Eq("Group", "wanted"))));
            return;
        }

        await Vector<VectorConformancePartitionDoc>.Save("near-excluded", Point(1), new { Group = "other" });
        await Vector<VectorConformancePartitionDoc>.Save("far-included", Point(0, 1), new { Group = "wanted" });
        await SettleAsync<VectorConformancePartitionDoc>("near-excluded", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("far-included", Point(0, 1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query
            .Top(1)
            .Where(Filter.Eq("Group", "wanted")));
        Assert.Equal("far-included", Assert.Single(result.Items).Id);
    }

    protected virtual async Task ProveV14HybridDeclineAsync()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Hybrid));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Text("words").SemanticWeight(.5)));
    }

    protected virtual async Task ProveV15NamedSpaceDeclineAsync()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.MultiVectorPerEntity));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Space("undeclared")));
    }

    protected virtual async Task ProveV16ContinuationDeclineAsync()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.NativeContinuation));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.After("not-a-snapshot")));
    }

    protected virtual async Task ProveV17BulkAsync()
    {
        if (ExpectedBulkCapabilities is { } expectedBulk)
        {
            var caps = Vector<VectorConformancePartitionDoc>.GetCapabilities();
            Assert.Equal(expectedBulk, caps.Has(VectorCaps.BulkUpsert));
            Assert.Equal(expectedBulk, caps.Has(VectorCaps.BulkDelete));
        }

        await Vector<VectorConformancePartitionDoc>.Save("a", Point(1));
        var saved = await Repository().Save([
            new VectorPoint<string>("a", Point(0, 1), null),
            new VectorPoint<string>("b", Point(1), null)
        ], VectorScope.Unscoped);
        Assert.Equal([MutationOutcome.Updated, MutationOutcome.Inserted], saved.Items.Select(item => item.Outcome));
        if (!Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.AtomicBatch))
            Assert.Equal(BatchAtomicity.NotGuaranteed, saved.Atomicity);

        var deleted = await Repository().Delete(["b", "missing", "a"], VectorScope.Unscoped);
        Assert.Equal([MutationOutcome.Deleted, MutationOutcome.Missing, MutationOutcome.Deleted],
            deleted.Items.Select(item => item.Outcome));
    }

    protected virtual async Task ProveV18AtomicityAsync()
    {
        Assert.Equal(ExpectsAtomicBatch, Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.AtomicBatch));
        var repository = Repository();
        await Assert.ThrowsAsync<ArgumentException>(() => repository.Save([
            new VectorPoint<string>("valid", Point(1), null),
            new VectorPoint<string>("invalid", new float[] { 1f }, null)
        ], VectorScope.Unscoped));
        Assert.Null(await repository.Get("valid", VectorScope.Unscoped));
        var result = await repository.Save([new VectorPoint<string>("accepted", Point(1), null)], VectorScope.Unscoped);
        Assert.Equal(ExpectsAtomicBatch ? BatchAtomicity.Atomic : BatchAtomicity.NotGuaranteed, result.Atomicity);
    }

    protected virtual Task ProveV19ExportDeclineAsync()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.StreamingResults));
        Assert.Throws<NotSupportedException>(() => Repository().ExportAll());
        return Task.CompletedTask;
    }

    protected virtual async Task ProveV20LifecyclePolicyAsync()
    {
        await Vector<VectorConformancePartitionDoc>.EnsureCreated();
        await Vector<VectorConformancePartitionDoc>.Sync();
        await Vector<VectorConformancePartitionDoc>.Save("clear", Point(1));
        await SettleAsync<VectorConformancePartitionDoc>("clear", Point(1));
        await Vector<VectorConformancePartitionDoc>.Clear();
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("clear"));
        await ProveV20SourcePoliciesAsync();
    }

    protected virtual Task ProveV20SourcePoliciesAsync() => Task.CompletedTask;

    protected virtual async Task ProveV21IsolationAsync()
    {
        using (EntityContext.Partition("alpha")) await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        using (EntityContext.Partition("beta")) await Vector<VectorConformancePartitionDoc>.Save("same", Point(0, 1));
        using (EntityContext.Partition("alpha"))
        {
            Assert.Equal(Point(1), (await Vector<VectorConformancePartitionDoc>.Get("same"))!.Embedding.ToArray(),
                new FloatToleranceComparer(0.00001f));
            Assert.Contains((await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10))).Items,
                item => item.Id == "same");
            Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("same"));
        }
        using (EntityContext.Partition("beta"))
            Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("same"));
    }

    protected virtual async Task ProveV22CoordinationAsync()
    {
        using (EntityContext.Transaction("vector-annex"))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Vector<VectorConformancePartitionDoc>.SaveWithVector(
                    new VectorConformancePartitionDoc { Id = "coordinated" }, Point(1)));
            Assert.Contains("does not claim cross-store transaction atomicity", error.Message, StringComparison.Ordinal);
        }
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("coordinated"));
    }

    protected virtual async Task ProveV23FailureLifecycleAsync()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("canceled", Point(1), ct: canceled.Token));

        if (SupportsBackendRestart)
        {
            await Vector<VectorConformancePartitionDoc>.Save("durable", Point(1));
            await SettleAsync<VectorConformancePartitionDoc>("durable", Point(1));
            await RestartBackendAsync();
            Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("durable"));
        }

        await AssertDisposedRepositoryThrowsAsync();
    }

    protected virtual async Task AssertDisposedRepositoryThrowsAsync()
    {
        var factory = Host!.Services.GetRequiredService<IVectorAdapterFactory>();
        var repository = factory.Create<VectorConformancePartitionDoc, string>(Host.Services,
            new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session));
        if (repository is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            repository.Save(new VectorPoint<string>("x", Point(1), null), VectorScope.Unscoped));
    }

    protected virtual async Task ProveV24WarmPathAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("warm", Point(1));
        _ = await Vector<VectorConformancePartitionDoc>.Get("warm");
        _ = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var timer = Stopwatch.StartNew();
        for (var index = 0; index < WarmPathIterations; index++)
        {
            await Vector<VectorConformancePartitionDoc>.Save($"warm-{index}", Point(1));
            _ = await Vector<VectorConformancePartitionDoc>.Get("warm");
            _ = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(4));
        }
        timer.Stop();
        var delta = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        Assert.True(delta < 64 * 1024 * 1024,
            $"{WarmPathIterations} warm cycles allocated {delta:N0} bytes.");
        Assert.True(timer.Elapsed < WarmPathBudget,
            $"{WarmPathIterations} warm cycles took {timer.Elapsed}.");
    }

    // Each provider supplies these focused vector behaviors through its existing live fixture. Missing proofs remain
    // loud skips, and the Forge runner reports any skipped suite as inconclusive.

    [Fact(DisplayName = "V-01/space-plan/Framework: immutable vector space plan is bound before provider I/O")]
    public Task Vector_space_plan_proof_seam() => ProveVectorAnnexCellAsync("V-01", "compiled source and space plan");

    [Fact(DisplayName = "V-02/embedding-boundaries/Framework: embedding shape and values validate before mutation")]
    public Task Embedding_boundary_proof_seam() => ProveVectorAnnexCellAsync("V-02", "dimension and finite-value oracle");

    [Fact(DisplayName = "V-03/upsert/Adapter: repeated identity atomically replaces one vector point")]
    public Task Vector_upsert_proof_seam() => ProveVectorAnnexCellAsync("V-03", "provider upsert oracle");

    [Fact(DisplayName = "V-04/delete-outcome/Adapter: vector delete reports existing missing and failure honestly")]
    public Task Vector_delete_proof_seam() => ProveVectorAnnexCellAsync("V-04", "delete outcome and injected failure");

    [Fact(DisplayName = "V-05/get-many/Framework: vector get-many preserves positional missing slots")]
    public Task Vector_get_many_proof_seam() => ProveVectorAnnexCellAsync("V-05", "positional retrieval oracle");

    [Fact(DisplayName = "V-06/metadata/Framework: vector metadata uses the neutral value algebra")]
    public Task Vector_metadata_proof_seam() => ProveVectorAnnexCellAsync("V-06", "neutral metadata materializer");

    [Fact(DisplayName = "V-07/search-order/Framework: vector search is bounded unique and deterministically ordered")]
    public Task Vector_search_order_proof_seam() => ProveVectorAnnexCellAsync("V-07", "bounded rank oracle");

    [Fact(DisplayName = "V-08/similarity/Family: similarity normalization is finite monotonic and higher-is-closer")]
    public Task Vector_similarity_proof_seam() => ProveVectorAnnexCellAsync("V-08", "metric normalization oracle and native plan");

    [Fact(DisplayName = "V-09/space-integrity/Framework: vector queries cannot mix source space metric or model")]
    public Task Vector_space_integrity_proof_seam() => ProveVectorAnnexCellAsync("V-09", "cross-space negative matrix");

    [Fact(DisplayName = "V-10/execution-truth/Adapter: exact approximate and candidate facts report actual work")]
    public Task Vector_execution_truth_proof_seam() => ProveVectorAnnexCellAsync("V-10", "native execution receipt");

    [Fact(DisplayName = "V-11/session-visibility/Adapter: awaited mutations are visible in Session mode")]
    public Task Vector_session_visibility_proof_seam() => ProveVectorAnnexCellAsync("V-11", "read-your-writes oracle without sleeps");

    [Fact(DisplayName = "V-12/eventual-sync/Adapter: Sync is a bounded visibility barrier for Eventual mode")]
    public Task Vector_eventual_sync_proof_seam() => ProveVectorAnnexCellAsync("V-12", "settling and cancellation fixture");

    [Fact(DisplayName = "V-13/native-prefilter/Family: metadata Where filters candidates before ranking or fails closed")]
    public Task Vector_filter_proof_seam() => ProveVectorAnnexCellAsync("V-13", "filter oracle and captured native plan");

    [Fact(DisplayName = "V-14/hybrid/Adapter: hybrid weighting has portable endpoints and normalized rank")]
    public Task Vector_hybrid_proof_seam() => ProveVectorAnnexCellAsync("V-14", "lexical and semantic endpoint oracle");

    [Fact(DisplayName = "V-15/named-spaces/Adapter: named vector spaces preserve independent immutable shape")]
    public Task Vector_named_spaces_proof_seam() => ProveVectorAnnexCellAsync("V-15", "named-space shape and ambiguity matrix");

    [Fact(DisplayName = "V-16/continuation/Adapter: vector continuation is opaque source-bound and gap-free")]
    public Task Vector_continuation_proof_seam() => ProveVectorAnnexCellAsync("V-16", "snapshot continuation oracle");

    [Fact(DisplayName = "V-17/native-bulk/Adapter: vector bulk preserves per-item outcomes guards and isolation")]
    public Task Vector_bulk_proof_seam() => ProveVectorAnnexCellAsync("V-17", "bulk dispatch and partial-failure fixture");

    [Fact(DisplayName = "V-18/atomic-batch/Adapter: claimed vector atomic batch is all-or-nothing under fault")]
    public Task Vector_atomic_batch_proof_seam() => ProveVectorAnnexCellAsync("V-18", "mid-batch fault oracle");

    [Fact(DisplayName = "V-19/export/Adapter: vector export is provider-bounded complete and cancellable")]
    public Task Vector_export_proof_seam() => ProveVectorAnnexCellAsync("V-19", "bounded export fixture");

    [Fact(DisplayName = "V-20/lifecycle-policy/Framework: vector ensure validate clear and sync obey source policy")]
    public Task Vector_lifecycle_proof_seam() => ProveVectorAnnexCellAsync("V-20", "lifecycle and access-policy matrix");

    [Fact(DisplayName = "V-21/isolation/Adapter: vector isolation protects every read and mutation surface")]
    public Task Vector_isolation_proof_seam() => ProveVectorAnnexCellAsync("V-21", "cross-scope vector surface matrix");

    [Fact(DisplayName = "V-22/coordination/Framework: entity vector coordination reports partial commit truth")]
    public Task Vector_coordination_proof_seam() => ProveVectorAnnexCellAsync("V-22", "stage-fault coordination matrix");

    [Fact(DisplayName = "V-23/failure-lifecycle/Adapter: vector failures and disposal use shared safe semantics")]
    public Task Vector_failure_lifecycle_proof_seam() => ProveVectorAnnexCellAsync("V-23", "failure taxonomy and disposal fixture");

    [Fact(DisplayName = "V-24/warm-path/Adapter: vector warm paths reuse one compiled plan within pinned budgets")]
    public Task Vector_warm_path_proof_seam() => ProveVectorAnnexCellAsync("V-24", "provider-relative benchmark and allocation evidence");

    // ==================== The co-definition: the decorator declares the modes it realizes ====================

    [Fact(DisplayName = "G-09/declarations/Adapter: vector isolation claims are mandatory and executable")]
    [Trait("Category", "Integration")]
    public void Declares_realized_isolation_modes()
    {
        SkipIfUnavailable();
        // Single-adapter convention: the host must register EXACTLY the adapter under test, so the no-[VectorAdapter]
        // conformance entities cannot silently resolve to a different elected adapter (the misroute hole).
        Host!.Services.GetServices<IVectorAdapterFactory>().Should().HaveCount(1,
            "the conformance host must register exactly one vector adapter (the one under test)");

        // Container + Database are Required (the universal name-fold floor, realized by EVERY vector adapter); RowScoped
        // is FailClosed — NOT asserted here, co-defined BEHAVIORALLY by the Shared cell below (declared ⇒ the overlay
        // isolates; under-claimed ⇒ a scoped read fails closed), so an honest pure-KNN store is not forced to over-claim.
        CapabilityConformanceGate.AssertRequiredDeclared(ResolveCaps(), Modules);
    }

    // ==================== Shared (FieldFilter → __koan_tenant overlay stamp + read-filter) ====================

    [Fact(DisplayName = "G-09/row/Adapter: vector row scope isolates or fails closed")]
    [Trait("Category", "Integration")]
    public async Task Shared_tenant_overlay_isolates()
    {
        SkipIfUnavailable();
        var caps = ResolveCaps();

        // The write-stamp persists the managed discriminator regardless of filter support; only the READ filter needs it.
        using (Tenant.Use("acme")) { await Vector<VectorConformanceTenantDoc>.Save("a1", PointA); await SettleAsync<VectorConformanceTenantDoc>("a1", PointA); }
        using (Tenant.Use("globex")) { await Vector<VectorConformanceTenantDoc>.Save("g1", PointB); await SettleAsync<VectorConformanceTenantDoc>("g1", PointB); }

        await CapabilityConformanceGate.RunCell(caps, Modules, DataCaps.Isolation.RowScoped,
            realize: async () =>
            {
                // Declared ⇒ the overlay must isolate the kNN (the other tenant's vector is excluded even when nearer).
                using (Tenant.Use("acme"))
                    (await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10)))
                        .Matches.Select(m => m.Id).Should().Equal("a1");
                using (Tenant.Use("globex"))
                    (await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointA, TopK: 10)))
                        .Matches.Select(m => m.Id).Should().Equal("g1");
            },
            failClosed: async () =>
            {
                // Under-claimed (the inner cannot filter metadata) ⇒ a scoped read must FAIL CLOSED, never silently leak the
                // other tenant's vector. This is the honest path for a pure-KNN store (e.g. SqliteVec).
                Func<Task> scopedRead = async () =>
                {
                    using (Tenant.Use("acme"))
                        await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10));
                };
                await scopedRead.Should().ThrowAsync<NotSupportedException>();
            });
    }

    // ==================== Container (Particle → distinct physical container per partition) ====================

    [Fact(DisplayName = "G-09/container/Adapter: each vector partition resolves to an isolated container")]
    [Trait("Category", "Integration")]
    public async Task Container_partition_isolates()
    {
        SkipIfUnavailable();
        await CapabilityConformanceGate.RunCell(ResolveCaps(), Modules,
            DataCaps.Isolation.ContainerScoped,
            realize: async () =>
        {
            var pA = "vcc-" + Guid.CreateVersion7().ToString("n");
            var pB = "vcc-" + Guid.CreateVersion7().ToString("n");
            using (EntityContext.Partition(pA)) { await Vector<VectorConformancePartitionDoc>.Save("p1", PointA); await SettleAsync<VectorConformancePartitionDoc>("p1", PointA); }
            using (EntityContext.Partition(pB)) { await Vector<VectorConformancePartitionDoc>.Save("p2", PointB); await SettleAsync<VectorConformancePartitionDoc>("p2", PointB); }

            bool byId;
            using (EntityContext.Partition(pA))
            {
                byId = await SupportsGetEmbedding<VectorConformancePartitionDoc>("p1");
                if (byId)
                {
                    // Physical separation (by-id): p2 was written under pB, so it is ABSENT from pA's physical container.
                    (await Vector<VectorConformancePartitionDoc>.GetEmbedding("p1")).Should().NotBeNull();
                    (await Vector<VectorConformancePartitionDoc>.GetEmbedding("p2")).Should().BeNull();
                }
                // kNN: a search in pA returns only pA's vector even when pB's vector is nearer the query.
                (await Vector<VectorConformancePartitionDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10)))
                    .Matches.Select(m => m.Id).Should().Equal("p1");
            }
            using (EntityContext.Partition(pB))
            {
                if (byId) (await Vector<VectorConformancePartitionDoc>.GetEmbedding("p1")).Should().BeNull();
                (await Vector<VectorConformancePartitionDoc>.Search(new VectorQueryOptions(Query: PointA, TopK: 10)))
                    .Matches.Select(m => m.Id).Should().Equal("p2");
            }
        });
    }

    // ==================== Database (Moniker → per-source physical isolation) ====================

    [Fact(DisplayName = "G-09/database/Adapter: each vector shard resolves to an isolated source")]
    [Trait("Category", "Integration")]
    public async Task Database_shard_isolates()
    {
        SkipIfUnavailable();
        await CapabilityConformanceGate.RunCell(ResolveCaps(), Modules,
            DataCaps.Isolation.DatabaseScoped,
            realize: async () =>
        {
            using (VectorConformanceShardAmbient.Use(SourceA)) { await Vector<VectorConformanceShardedDoc>.Save("s1", PointA); await SettleAsync<VectorConformanceShardedDoc>("s1", PointA); }
            using (VectorConformanceShardAmbient.Use(SourceB)) { await Vector<VectorConformanceShardedDoc>.Save("s2", PointB); await SettleAsync<VectorConformanceShardedDoc>("s2", PointB); }

            bool byId;
            using (VectorConformanceShardAmbient.Use(SourceA))
            {
                byId = await SupportsGetEmbedding<VectorConformanceShardedDoc>("s1");
                if (byId)
                {
                    // Physical separation (by-id): s2 was written under shard B, so it is ABSENT from shard A's physical store.
                    (await Vector<VectorConformanceShardedDoc>.GetEmbedding("s1")).Should().NotBeNull();
                    (await Vector<VectorConformanceShardedDoc>.GetEmbedding("s2")).Should().BeNull();
                }
                // kNN: a search in shard A returns only shard A's vector even when shard B's vector is nearer the query.
                (await Vector<VectorConformanceShardedDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10)))
                    .Matches.Select(m => m.Id).Should().Equal("s1");
            }
            using (VectorConformanceShardAmbient.Use(SourceB))
            {
                if (byId) (await Vector<VectorConformanceShardedDoc>.GetEmbedding("s1")).Should().BeNull();
                (await Vector<VectorConformanceShardedDoc>.Search(new VectorQueryOptions(Query: PointA, TopK: 10)))
                    .Matches.Select(m => m.Id).Should().Equal("s2");
            }
        });
    }
}
