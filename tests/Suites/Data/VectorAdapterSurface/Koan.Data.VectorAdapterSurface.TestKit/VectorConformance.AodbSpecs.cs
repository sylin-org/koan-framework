using System.Diagnostics;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Conformance;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.TestKit;

public abstract partial class VectorConformance<TFactory>
{
    private static readonly (Capability Token, UnclaimedDisposition Disposition)[] IsolationModules =
    [
        (VectorCaps.Isolation.RowScoped, UnclaimedDisposition.FailClosed),
        (VectorCaps.Isolation.ContainerScoped, UnclaimedDisposition.Required),
        (VectorCaps.Isolation.DatabaseScoped, UnclaimedDisposition.Required),
    ];

    protected virtual bool RejectsZeroVectorForCosine => true;
    protected virtual VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Approximate;
    protected virtual int? ExpectedCandidatesConsidered => null;
    protected virtual bool? ExpectedBulkCapabilities => null;
    protected virtual bool ExpectsAtomicBatch => false;
    protected virtual bool SupportsBackendRestart => false;
    protected virtual Task RestartBackend() => Task.CompletedTask;
    protected virtual int WarmPathIterations => 16;
    protected virtual TimeSpan WarmPathBudget => TimeSpan.FromSeconds(15);

    private IVectorSearchRepository<VectorConformanceTenantDoc, string> ResolveScopedRepo()
    {
        var vectors = Host!.Services.GetRequiredService<IVectorService>();
        return vectors.TryGetRepository<VectorConformanceTenantDoc, string>()
            ?? throw new InvalidOperationException("No vector adapter resolved for the conformance entity.");
    }

    private CapabilitySet ResolveCaps() => VectorCaps.Describe(ResolveScopedRepo(), "scoped-vector");

    private static async Task<bool> SupportsGetEmbedding<TEntity>(string probeId) where TEntity : class, IEntity<string>
    {
        try { await Vector<TEntity>.GetEmbedding(probeId); return true; }
        catch (NotSupportedException) { return false; }
    }

    // ==================== Folded AODB annex cells (V-01..V-24) ====================

    protected virtual Task ProveVectorAnnexCell(string acceptanceId, string proof)
    {
        RequireBackingStore();
        return acceptanceId switch
        {
            "V-01" => ProveV01SpacePlan(),
            "V-02" => ProveV02EmbeddingBoundaries(),
            "V-03" => ProveV03Upsert(),
            "V-04" => ProveV04Delete(),
            "V-05" => ProveV05GetMany(),
            "V-06" => ProveV06Metadata(),
            "V-07" => ProveV07SearchOrder(),
            "V-08" => ProveV08Similarity(),
            "V-09" => ProveV09SpaceIntegrity(),
            "V-10" => ProveV10ExecutionTruth(),
            "V-11" => ProveV11SessionVisibility(),
            "V-12" => ProveV12EventualDecline(),
            "V-13" => ProveV13Filter(),
            "V-14" => ProveV14HybridDecline(),
            "V-15" => ProveV15NamedSpaceDecline(),
            "V-16" => ProveV16ContinuationDecline(),
            "V-17" => ProveV17Bulk(),
            "V-18" => ProveV18Atomicity(),
            "V-19" => ProveV19ExportDecline(),
            "V-20" => ProveV20LifecyclePolicy(),
            "V-21" => ProveV21Isolation(),
            "V-22" => ProveV22Coordination(),
            "V-23" => ProveV23FailureLifecycle(),
            "V-24" => ProveV24WarmPath(),
            _ => throw new InvalidOperationException($"Unknown vector annex cell '{acceptanceId}': {proof}.")
        };
    }

    protected virtual async Task ProveV01SpacePlan()
    {
        Assert.True(Vector<VectorConformancePartitionDoc>.IsAvailable);
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("bad-plan", [1f, 0f]));
        Assert.Contains("requires 8", error.Message, StringComparison.Ordinal);
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("bad-plan"));
    }

    protected virtual async Task ProveV02EmbeddingBoundaries()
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

    protected virtual async Task ProveV03Upsert()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(2), new { Version = 1 });
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(0, 3), new { Version = 2 });
        await Settle<VectorConformancePartitionDoc>("same", Point(0, 3));
        var point = Assert.IsType<VectorPoint<string>>(await Vector<VectorConformancePartitionDoc>.Get("same"));
        Assert.Equal(Point(0, 3), point.Embedding.ToArray(), new FloatToleranceComparer(0.00001f));
        Assert.Equal(2L, Convert.ToInt64(Value(Assert.IsType<DataObject>(point.Metadata), "Version")));
        Assert.Single((await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), query => query.Top(10))).Items);
    }

    protected virtual async Task ProveV04Delete()
    {
        await Vector<VectorConformancePartitionDoc>.Save("delete", Point(1));
        await Settle<VectorConformancePartitionDoc>("delete", Point(1));
        Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("delete"));
        Assert.False(await Vector<VectorConformancePartitionDoc>.Delete("delete"));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vector<VectorConformancePartitionDoc>.Delete("delete", canceled.Token));
    }

    protected virtual async Task ProveV05GetMany()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        await Settle<VectorConformancePartitionDoc>("one", Point(1));
        var points = await Vector<VectorConformancePartitionDoc>.Get(["one", "missing", "one"]);
        Assert.Equal(3, points.Count);
        Assert.Equal("one", points[0]!.Id);
        Assert.Null(points[1]);
        Assert.Equal("one", points[2]!.Id);
    }

    protected virtual async Task ProveV06Metadata()
    {
        var bytes = new byte[] { 1, 2, 3 };
        await Vector<VectorConformancePartitionDoc>.Save("meta", Point(1), new
        {
            Title = "neutral",
            Detail = new { Count = 2 },
            Tags = new[] { "a", "b" },
            Blob = bytes
        });
        await Settle<VectorConformancePartitionDoc>("meta", Point(1));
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

    protected virtual async Task ProveV07SearchOrder()
    {
        foreach (var id in new[] { "c", "a", "b" })
        {
            await Vector<VectorConformancePartitionDoc>.Save(id, Point(1));
            await Settle<VectorConformancePartitionDoc>(id, Point(1));
        }
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(2));
        Assert.Equal(["a", "b"], result.Items.Select(item => item.Id));
        Assert.Equal(2, result.Items.Select(item => item.Id).Distinct().Count());
        Assert.All(result.Items, item => Assert.InRange(item.Similarity, 0d, 1d));
        Assert.True(result.Items[0].Similarity >= result.Items[1].Similarity);
    }

    protected virtual async Task ProveV08Similarity()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("orthogonal", Point(0, 1));
        await Vector<VectorConformancePartitionDoc>.Save("opposite", Point(-1));
        await Settle<VectorConformancePartitionDoc>("same", Point(1));
        await Settle<VectorConformancePartitionDoc>("orthogonal", Point(0, 1));
        await Settle<VectorConformancePartitionDoc>("opposite", Point(-1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(3));
        Assert.All(result.Items, item => Assert.InRange(item.Similarity, 0d, 1d));
        Assert.Equal(["same", "orthogonal", "opposite"], result.Items.Select(item => item.Id));
        Assert.True(result.Items[0].Similarity > result.Items[1].Similarity);
        Assert.True(result.Items[1].Similarity > result.Items[2].Similarity);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
    }

    protected virtual async Task ProveV09SpaceIntegrity()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Space("other")));
        Assert.Contains("Available space: partition", error.Message, StringComparison.Ordinal);
    }

    protected virtual async Task ProveV10ExecutionTruth()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("two", Point(0, 1));
        await Settle<VectorConformancePartitionDoc>("one", Point(1));
        await Settle<VectorConformancePartitionDoc>("two", Point(0, 1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        Assert.Equal(ExpectedSearchAccuracy, result.Execution.Accuracy);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
        Assert.Equal(ExpectedCandidatesConsidered, result.Execution.CandidatesConsidered);
        Assert.Null(result.Continuation);
    }

    protected virtual async Task ProveV11SessionVisibility()
    {
        await Vector<VectorConformancePartitionDoc>.Save("visible", Point(1));
        await Settle<VectorConformancePartitionDoc>("visible", Point(1));
        Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.Contains((await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10))).Items,
            item => item.Id == "visible");
        Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("visible"));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.DoesNotContain((await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10))).Items,
            item => item.Id == "visible");
    }

    protected virtual Task ProveV12EventualDecline()
    {
        var factory = Host!.Services.GetRequiredService<IVectorAdapterFactory>();
        var plan = new VectorSpacePlan("eventual", "events", 8, VectorMetric.Cosine, VectorVisibility.Eventual);
        if (factory is IVectorStoreFactory storeFactory)
        {
            var store = storeFactory.CreateStore<VectorConformancePartitionDoc, string>(Host.Services, null!, plan);
            store.Should().NotBeNull();
            return Vector<VectorConformancePartitionDoc>.Sync();
        }

        Assert.Throws<NotSupportedException>(() =>
            factory.Create<VectorConformancePartitionDoc, string>(Host.Services, plan));
        return Task.CompletedTask;
    }

    protected virtual async Task ProveV13Filter()
    {
        if (!Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters))
        {
            await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
                Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Where(Filter.Eq("Group", "wanted"))));
            return;
        }

        await Vector<VectorConformancePartitionDoc>.Save("near-excluded", Point(1), new { Group = "other" });
        await Vector<VectorConformancePartitionDoc>.Save("far-included", Point(0, 1), new { Group = "wanted" });
        await Settle<VectorConformancePartitionDoc>("near-excluded", Point(1));
        await Settle<VectorConformancePartitionDoc>("far-included", Point(0, 1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query
            .Top(1)
            .Where(Filter.Eq("Group", "wanted")));
        Assert.Equal("far-included", Assert.Single(result.Items).Id);
    }

    protected virtual async Task ProveV14HybridDecline()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Hybrid));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Text("words").SemanticWeight(.5)));
    }

    protected virtual async Task ProveV15NamedSpaceDecline()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.MultiVectorPerEntity));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Space("undeclared")));
    }

    protected virtual async Task ProveV16ContinuationDecline()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.NativeContinuation));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.After("not-a-snapshot")));
    }

    protected virtual async Task ProveV17Bulk()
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

    protected virtual async Task ProveV18Atomicity()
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

    protected virtual Task ProveV19ExportDecline()
    {
        Assert.False(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.StreamingResults));
        Assert.Throws<NotSupportedException>(() => Repository().ExportAll());
        return Task.CompletedTask;
    }

    protected virtual async Task ProveV20LifecyclePolicy()
    {
        await Vector<VectorConformancePartitionDoc>.EnsureCreated();
        await Vector<VectorConformancePartitionDoc>.Sync();
        await Vector<VectorConformancePartitionDoc>.Save("clear", Point(1));
        await Settle<VectorConformancePartitionDoc>("clear", Point(1));
        await Vector<VectorConformancePartitionDoc>.Clear();
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("clear"));
        await ProveV20SourcePolicies();
    }

    protected virtual Task ProveV20SourcePolicies() => Task.CompletedTask;

    protected virtual async Task ProveV21Isolation()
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

    protected virtual async Task ProveV22Coordination()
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

    protected virtual async Task ProveV23FailureLifecycle()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("canceled", Point(1), ct: canceled.Token));

        if (SupportsBackendRestart)
        {
            await Vector<VectorConformancePartitionDoc>.Save("durable", Point(1));
            await Settle<VectorConformancePartitionDoc>("durable", Point(1));
            await RestartBackend();
            Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("durable"));
        }

        await AssertDisposedRepositoryThrows();
    }

    protected virtual async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<IVectorAdapterFactory>();
        var repository = factory.Create<VectorConformancePartitionDoc, string>(Host.Services,
            new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session));
        if (repository is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            repository.Save(new VectorPoint<string>("x", Point(1), null), VectorScope.Unscoped));
    }

    protected virtual async Task ProveV24WarmPath()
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

    [Fact(DisplayName = "V-01/space-plan/Framework: immutable vector space plan is bound before provider I/O")]
    public Task Vector_space_plan_proof_seam() => ProveVectorAnnexCell("V-01", "compiled source and space plan");

    [Fact(DisplayName = "V-02/embedding-boundaries/Framework: embedding shape and values validate before mutation")]
    public Task Embedding_boundary_proof_seam() => ProveVectorAnnexCell("V-02", "dimension and finite-value oracle");

    [Fact(DisplayName = "V-03/upsert/Adapter: repeated identity atomically replaces one vector point")]
    public Task Vector_upsert_proof_seam() => ProveVectorAnnexCell("V-03", "provider upsert oracle");

    [Fact(DisplayName = "V-04/delete-outcome/Adapter: vector delete reports existing missing and failure honestly")]
    public Task Vector_delete_proof_seam() => ProveVectorAnnexCell("V-04", "delete outcome and injected failure");

    [Fact(DisplayName = "V-05/get-many/Framework: vector get-many preserves positional missing slots")]
    public Task Vector_get_many_proof_seam() => ProveVectorAnnexCell("V-05", "positional retrieval oracle");

    [Fact(DisplayName = "V-06/metadata/Framework: vector metadata uses the neutral value algebra")]
    public Task Vector_metadata_proof_seam() => ProveVectorAnnexCell("V-06", "neutral metadata materializer");

    [Fact(DisplayName = "V-07/search-order/Framework: vector search is bounded unique and deterministically ordered")]
    public Task Vector_search_order_proof_seam() => ProveVectorAnnexCell("V-07", "bounded rank oracle");

    [Fact(DisplayName = "V-08/similarity/Family: similarity normalization is finite monotonic and higher-is-closer")]
    public Task Vector_similarity_proof_seam() => ProveVectorAnnexCell("V-08", "metric normalization oracle and native plan");

    [Fact(DisplayName = "V-09/space-integrity/Framework: vector queries cannot mix source space metric or model")]
    public Task Vector_space_integrity_proof_seam() => ProveVectorAnnexCell("V-09", "cross-space negative matrix");

    [Fact(DisplayName = "V-10/execution-truth/Adapter: exact approximate and candidate facts report actual work")]
    public Task Vector_execution_truth_proof_seam() => ProveVectorAnnexCell("V-10", "native execution receipt");

    [Fact(DisplayName = "V-11/session-visibility/Adapter: awaited mutations are visible in Session mode")]
    public Task Vector_session_visibility_proof_seam() => ProveVectorAnnexCell("V-11", "read-your-writes oracle without sleeps");

    [Fact(DisplayName = "V-12/eventual-sync/Adapter: Sync is a bounded visibility barrier for Eventual mode")]
    public Task Vector_eventual_sync_proof_seam() => ProveVectorAnnexCell("V-12", "settling and cancellation fixture");

    [Fact(DisplayName = "V-13/native-prefilter/Family: metadata Where filters candidates before ranking or fails closed")]
    public Task Vector_filter_proof_seam() => ProveVectorAnnexCell("V-13", "filter oracle and captured native plan");

    [Fact(DisplayName = "V-14/hybrid/Adapter: hybrid weighting has portable endpoints and normalized rank")]
    public Task Vector_hybrid_proof_seam() => ProveVectorAnnexCell("V-14", "lexical and semantic endpoint oracle");

    [Fact(DisplayName = "V-15/named-spaces/Adapter: named vector spaces preserve independent immutable shape")]
    public Task Vector_named_spaces_proof_seam() => ProveVectorAnnexCell("V-15", "named-space shape and ambiguity matrix");

    [Fact(DisplayName = "V-16/continuation/Adapter: vector continuation is opaque source-bound and gap-free")]
    public Task Vector_continuation_proof_seam() => ProveVectorAnnexCell("V-16", "snapshot continuation oracle");

    [Fact(DisplayName = "V-17/native-bulk/Adapter: vector bulk preserves per-item outcomes guards and isolation")]
    public Task Vector_bulk_proof_seam() => ProveVectorAnnexCell("V-17", "bulk dispatch and partial-failure fixture");

    [Fact(DisplayName = "V-18/atomic-batch/Adapter: claimed vector atomic batch is all-or-nothing under fault")]
    public Task Vector_atomic_batch_proof_seam() => ProveVectorAnnexCell("V-18", "mid-batch fault oracle");

    [Fact(DisplayName = "V-19/export/Adapter: vector export is provider-bounded complete and cancellable")]
    public Task Vector_export_proof_seam() => ProveVectorAnnexCell("V-19", "bounded export fixture");

    [Fact(DisplayName = "V-20/lifecycle-policy/Framework: vector ensure validate clear and sync obey source policy")]
    public Task Vector_lifecycle_proof_seam() => ProveVectorAnnexCell("V-20", "lifecycle and access-policy matrix");

    [Fact(DisplayName = "V-21/isolation/Adapter: vector isolation protects every read and mutation surface")]
    public Task Vector_isolation_proof_seam() => ProveVectorAnnexCell("V-21", "cross-scope vector surface matrix");

    [Fact(DisplayName = "V-22/coordination/Framework: entity vector coordination reports partial commit truth")]
    public Task Vector_coordination_proof_seam() => ProveVectorAnnexCell("V-22", "stage-fault coordination matrix");

    [Fact(DisplayName = "V-23/failure-lifecycle/Adapter: vector failures and disposal use shared safe semantics")]
    public Task Vector_failure_lifecycle_proof_seam() => ProveVectorAnnexCell("V-23", "failure taxonomy and disposal fixture");

    [Fact(DisplayName = "V-24/warm-path/Adapter: vector warm paths reuse one compiled plan within pinned budgets")]
    public Task Vector_warm_path_proof_seam() => ProveVectorAnnexCell("V-24", "provider-relative benchmark and allocation evidence");

    // ==================== Isolation co-definition (G-09) ====================

    [Fact(DisplayName = "G-09/declarations/Adapter: vector isolation claims are mandatory and executable")]
    [Trait("Category", "Integration")]
    public void Declares_realized_isolation_modes()
    {
        RequireBackingStore();
        Host!.Services.GetServices<IVectorAdapterFactory>().Should().HaveCount(1,
            "the conformance host must register exactly one vector adapter (the one under test)");
        CapabilityConformanceGate.AssertRequiredDeclared(ResolveCaps(), IsolationModules);
    }

    [Fact(DisplayName = "G-09/row/Adapter: vector row scope isolates or fails closed")]
    [Trait("Category", "Integration")]
    public async Task Shared_tenant_overlay_isolates()
    {
        RequireBackingStore();
        var caps = ResolveCaps();

        using (Tenant.Use("acme")) { await Vector<VectorConformanceTenantDoc>.Save("a1", PointA); await Settle<VectorConformanceTenantDoc>("a1", PointA); }
        using (Tenant.Use("globex")) { await Vector<VectorConformanceTenantDoc>.Save("g1", PointB); await Settle<VectorConformanceTenantDoc>("g1", PointB); }

        await CapabilityConformanceGate.RunCell(caps, IsolationModules, VectorCaps.Isolation.RowScoped,
            realize: async () =>
            {
                using (Tenant.Use("acme"))
                    (await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10)))
                        .Matches.Select(m => m.Id).Should().Equal("a1");
                using (Tenant.Use("globex"))
                    (await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointA, TopK: 10)))
                        .Matches.Select(m => m.Id).Should().Equal("g1");
            },
            failClosed: async () =>
            {
                Func<Task> scopedRead = async () =>
                {
                    using (Tenant.Use("acme"))
                        await Vector<VectorConformanceTenantDoc>.Search(new VectorQueryOptions(Query: PointB, TopK: 10));
                };
                await scopedRead.Should().ThrowAsync<NotSupportedException>();
            });
    }

    [Fact(DisplayName = "G-09/container/Adapter: each vector partition resolves to an isolated container")]
    [Trait("Category", "Integration")]
    public async Task Container_partition_isolates()
    {
        RequireBackingStore();
        await CapabilityConformanceGate.RunCell(ResolveCaps(), IsolationModules,
            VectorCaps.Isolation.ContainerScoped,
            realize: async () =>
            {
                var pA = "vcc-" + Guid.CreateVersion7().ToString("n");
                var pB = "vcc-" + Guid.CreateVersion7().ToString("n");
                using (EntityContext.Partition(pA)) { await Vector<VectorConformancePartitionDoc>.Save("p1", PointA); await Settle<VectorConformancePartitionDoc>("p1", PointA); }
                using (EntityContext.Partition(pB)) { await Vector<VectorConformancePartitionDoc>.Save("p2", PointB); await Settle<VectorConformancePartitionDoc>("p2", PointB); }

                bool byId;
                using (EntityContext.Partition(pA))
                {
                    byId = await SupportsGetEmbedding<VectorConformancePartitionDoc>("p1");
                    if (byId)
                    {
                        (await Vector<VectorConformancePartitionDoc>.GetEmbedding("p1")).Should().NotBeNull();
                        (await Vector<VectorConformancePartitionDoc>.GetEmbedding("p2")).Should().BeNull();
                    }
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

    [Fact(DisplayName = "G-09/database/Adapter: each vector shard resolves to an isolated source")]
    [Trait("Category", "Integration")]
    public async Task Database_shard_isolates()
    {
        RequireBackingStore();
        await CapabilityConformanceGate.RunCell(ResolveCaps(), IsolationModules,
            VectorCaps.Isolation.DatabaseScoped,
            realize: async () =>
            {
                using (VectorConformanceShardAmbient.Use(SourceA)) { await Vector<VectorConformanceShardedDoc>.Save("s1", PointA); await Settle<VectorConformanceShardedDoc>("s1", PointA); }
                using (VectorConformanceShardAmbient.Use(SourceB)) { await Vector<VectorConformanceShardedDoc>.Save("s2", PointB); await Settle<VectorConformanceShardedDoc>("s2", PointB); }

                bool byId;
                using (VectorConformanceShardAmbient.Use(SourceA))
                {
                    byId = await SupportsGetEmbedding<VectorConformanceShardedDoc>("s1");
                    if (byId)
                    {
                        (await Vector<VectorConformanceShardedDoc>.GetEmbedding("s1")).Should().NotBeNull();
                        (await Vector<VectorConformanceShardedDoc>.GetEmbedding("s2")).Should().BeNull();
                    }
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

    // ==================== Folded surface, semantic & partition specs (TodoVector) ====================

    [Fact]
    public async Task Surface_upsert_overwrite_and_search()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        using var partition = Vector<TodoVector>.WithPartition(NewPartition("surface-upsert"));

        var embed = Embed("alpha", 1);
        await Vector<TodoVector>.Save("v1", embed);

        var single = await Vector<TodoVector>.SearchLegacy(embed, topK: 1);
        single.Matches.Should().HaveCount(1);
        single.Matches[0].Id.Should().Be("v1");

        await Vector<TodoVector>.Save("v1", Embed("beta", 1));
        var hitsBeta = await Vector<TodoVector>.SearchLegacy(Embed("beta", 99), topK: 5);
        hitsBeta.Matches.Should().Contain(m => m.Id.Equals("v1"));

        await Vector<TodoVector>.Save("alpha-1", Embed("alpha", 1));
        await Vector<TodoVector>.Save("alpha-2", Embed("alpha", 2));
        await Vector<TodoVector>.Save("alpha-3", Embed("alpha", 3));
        var ordered = await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 4);
        ordered.Matches.Should().HaveCount(4);
        ordered.Matches.Take(3).Select(m => m.Id).Should().AllSatisfy(id => id.Should().StartWith("alpha-"));

        var limited = await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 2);
        limited.Matches.Should().HaveCount(2);
    }

    [Fact]
    public async Task Surface_bulk_upsert_and_delete()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        using var partition = Vector<TodoVector>.WithPartition(NewPartition("surface-bulk"));

        var items = Enumerable.Range(1, 5)
            .Select(i => ($"v{i}", Embed("alpha", i), (object?)null))
            .ToList();
        var inserted = await Vector<TodoVector>.Save(items);
        inserted.Should().BeGreaterThanOrEqualTo(5);

        (await Vector<TodoVector>.Save(Array.Empty<(string, float[], object?)>())).Should().Be(0);

        var found = await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 10);
        found.Matches.Select(m => m.Id).Should().Contain(["v1", "v2", "v3", "v4", "v5"]);

        (await Vector<TodoVector>.Delete("does-not-exist")).Should().BeFalse();
        (await Vector<TodoVector>.Delete("v1")).Should().BeTrue();
        var afterSingle = await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 10);
        afterSingle.Matches.Select(m => m.Id).Should().NotContain("v1");

        var removed = await Vector<TodoVector>.Delete(["v2", "v3", "v4"]);
        removed.Should().BeGreaterThanOrEqualTo(3);
        var afterBulk = await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 10);
        afterBulk.Matches.Select(m => m.Id).Should().NotContain(["v2", "v3", "v4"]);
    }

    [Fact]
    public async Task Surface_get_embedding_single_and_batch()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        using var partition = Vector<TodoVector>.WithPartition(NewPartition("surface-get"));

        var embed1 = Embed("alpha", 1);
        var embed2 = Embed("alpha", 2);
        await Vector<TodoVector>.Save("v1", embed1);
        await Vector<TodoVector>.Save("v2", embed2);

        var fetched = await Vector<TodoVector>.GetEmbedding("v1");
        fetched.Should().NotBeNull();
        fetched!.Length.Should().Be(Factory.EmbeddingDimension);
        (await Vector<TodoVector>.GetEmbedding("nope")).Should().BeNull();

        var batch = await Vector<TodoVector>.GetEmbeddings(["v1", "v2", "missing"]);
        batch.Keys.Should().Contain(["v1", "v2"]);
        batch.Should().NotContainKey("missing");
    }

    [Fact]
    public async Task Surface_flush_and_ensure_created()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        using var partition = Vector<TodoVector>.WithPartition(NewPartition("surface-flush"));

        (await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 5)).Matches.Should().BeEmpty();

        await Vector<TodoVector>.EnsureCreated();
        await Vector<TodoVector>.EnsureCreated();

        await Vector<TodoVector>.Save("v1", Embed("alpha", 1));
        await Vector<TodoVector>.Save("v2", Embed("alpha", 2));
        await Vector<TodoVector>.Flush();

        (await Vector<TodoVector>.SearchLegacy(Embed("alpha", 0), topK: 5)).Matches.Should().BeEmpty();
    }

    [Fact]
    public async Task Semantic_ranking_recommendation_and_duplicate_detection()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        using var partition = Vector<TodoVector>.WithPartition(NewPartition("semantic"));

        await Vector<TodoVector>.Save("tech-1", Embed("tech", 1));
        await Vector<TodoVector>.Save("tech-2", Embed("tech", 2));
        await Vector<TodoVector>.Save("tech-3", Embed("tech", 3));
        await Vector<TodoVector>.Save("cooking-1", Embed("cooking", 1));
        await Vector<TodoVector>.Save("cooking-2", Embed("cooking", 2));
        await Vector<TodoVector>.Save("cooking-3", Embed("cooking", 3));

        var techHits = await Vector<TodoVector>.SearchLegacy(Embed("tech", 0), topK: 6);
        techHits.Matches.Take(3).Select(m => m.Id).Should().AllSatisfy(id => id.Should().StartWith("tech-"));

        var queryVec = Embed("electronics", 7);
        await Vector<TodoVector>.Save("query-anchor", queryVec);
        await Vector<TodoVector>.Save("electronics-2", Embed("electronics", 8));
        await Vector<TodoVector>.Save("electronics-3", Embed("electronics", 9));
        await Vector<TodoVector>.Save("books-1", Embed("books", 1));

        var recHits = await Vector<TodoVector>.SearchLegacy(queryVec, topK: 3);
        var recIds = recHits.Matches.Select(m => m.Id).ToList();
        recIds.Should().Contain("query-anchor");
        recIds.Should().Contain(id => id.StartsWith("electronics-"));

        await Vector<TodoVector>.Save("dup-a", Embed("topic", 5));
        await Vector<TodoVector>.Save("dup-b", Embed("topic", 5));
        await Vector<TodoVector>.Save("different", Embed("other-topic", 5));

        var dupHits = await Vector<TodoVector>.SearchLegacy(Embed("topic", 5), topK: 3);
        var topTwo = dupHits.Matches.Take(2).Select(m => m.Id).ToList();
        topTwo.Should().Contain("dup-a");
        topTwo.Should().Contain("dup-b");
    }

    [Fact]
    public async Task Partition_isolation_flush_and_concurrent_writes()
    {
        RequireBackingStore();
        using var tenant = Tenant.Use("conformance");
        var pAlpha = NewPartition("p-alpha");
        var pBeta = NewPartition("p-beta");
        var pGamma = NewPartition("p-gamma");

        using (Vector<TodoVector>.WithPartition(pAlpha))
        {
            await Vector<TodoVector>.Save("only-in-alpha", Embed("anchor", 1));
            await Vector<TodoVector>.Save("shared-id", Embed("anchor", 1));
        }
        using (Vector<TodoVector>.WithPartition(pBeta))
        {
            await Vector<TodoVector>.Save("shared-id", Embed("anchor", 2));
            (await Vector<TodoVector>.SearchLegacy(Embed("anchor", 1), topK: 10)).Matches
                .Select(m => m.Id).Should().NotContain("only-in-alpha");
        }
        using (Vector<TodoVector>.WithPartition(pAlpha))
            await Vector<TodoVector>.Delete("shared-id");
        using (Vector<TodoVector>.WithPartition(pBeta))
            (await Vector<TodoVector>.SearchLegacy(Embed("anchor", 0), topK: 5)).Matches
                .Select(m => m.Id).Should().Contain("shared-id");

        using (Vector<TodoVector>.WithPartition(pAlpha))
            await Vector<TodoVector>.Flush();
        using (Vector<TodoVector>.WithPartition(pBeta))
            (await Vector<TodoVector>.SearchLegacy(Embed("anchor", 0), topK: 5)).Matches
                .Select(m => m.Id).Should().Contain("shared-id");
        using (Vector<TodoVector>.WithPartition(pAlpha))
            (await Vector<TodoVector>.SearchLegacy(Embed("anchor", 0), topK: 5)).Matches.Should().BeEmpty();

        string[] concurrentPartitions = [NewPartition("cw-alpha"), NewPartition("cw-beta"), NewPartition("cw-gamma")];
        var tasks = new List<Task>();
        for (var pi = 0; pi < concurrentPartitions.Length; pi++)
        {
            var p = concurrentPartitions[pi];
            var pIndex = pi;
            for (var i = 1; i <= 4; i++)
            {
                var iCopy = i;
                tasks.Add(Task.Run(async () =>
                {
                    using (Vector<TodoVector>.WithPartition(p))
                        await Vector<TodoVector>.Save($"cw-{pIndex}-{iCopy}", Embed(p, pIndex * 100 + iCopy));
                }));
            }
        }
        await Task.WhenAll(tasks);

        for (var pi = 0; pi < concurrentPartitions.Length; pi++)
        {
            var p = concurrentPartitions[pi];
            using (Vector<TodoVector>.WithPartition(p))
            {
                var ids = (await Vector<TodoVector>.SearchLegacy(Embed(p, 0), topK: 50)).Matches
                    .Select(m => m.Id).ToList();
                ids.Should().HaveCountGreaterThanOrEqualTo(4);
                ids.Should().OnlyContain(id => id.StartsWith($"cw-{pi}-"));
            }
        }
    }
}
