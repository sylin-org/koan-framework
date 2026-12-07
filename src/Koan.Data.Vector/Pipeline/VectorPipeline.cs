using System.Collections;
using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Vector.Pipeline;

/// <summary>
/// Rebuilt vector pipeline (vector §3–6, V4): executes <see cref="IVectorSearchRepository{TEntity, TKey}"/> over an
/// <see cref="IVectorStore{TKey}"/> using <see cref="SourceBinding"/>, <see cref="VectorSpace"/>, and shared vector
/// tools without setting or reading <see cref="CurrentDataOperation"/> (R60).
/// </summary>
internal sealed class VectorPipeline<TEntity, TKey> :
    IVectorSearchRepository<TEntity, TKey>,
    IVectorPipelineRepository,
    IDescribesCapabilities,
    IDecoratedVectorRepository,
    IDisposable,
    IAsyncDisposable
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly SourceBinding _binding;
    private readonly IVectorStore<TKey> _store;
    private readonly StoreProfile _storeProfile;
    private readonly VectorProfile _vectorProfile;
    private readonly VectorSpacePlan _plan;
    private readonly IVectorSpaceShape? _shape;
    private readonly IVisibilityBarrier? _visibilityBarrier;
    private readonly IFilteredNearestAdapter? _filtered;
    private readonly IReadFilterContributor[] _readContributors;
    private readonly EntityDescriptor _descriptor;
    private readonly DataScopePlan _scopePlan;
    private readonly DataSubjectScope _scope;
    private readonly TimeProvider? _clock;
    private readonly FrozenSet<string> _classifiedNames;
    private int _disposed;

    public VectorPipeline(
        SourceBinding binding,
        IVectorStore<TKey> store,
        StoreProfile storeProfile,
        VectorProfile vectorProfile,
        VectorSpacePlan plan,
        IServiceProvider services)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _storeProfile = storeProfile ?? throw new ArgumentNullException(nameof(storeProfile));
        _vectorProfile = vectorProfile ?? throw new ArgumentNullException(nameof(vectorProfile));
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        ArgumentNullException.ThrowIfNull(services);

        if (!_vectorProfile.Metrics.Contains(_plan.Metric))
            throw new NotSupportedException(
                $"Vector provider '{_binding.Route.Plan.Adapter}' does not support metric '{_plan.Metric}' for space '{_plan.Name}'. " +
                $"Supported metrics: {string.Join(", ", _vectorProfile.Metrics)}. Choose a supported metric or select another vector provider.");

        if (_vectorProfile.MaxDimensions is { } maxDims && _plan.Dimensions > maxDims)
            throw new InvalidOperationException(
                $"Vector space '{_plan.Name}' declares {_plan.Dimensions} dimensions; provider '{_binding.Route.Plan.Adapter}' is bounded to {maxDims} dimensions. " +
                "Reduce Dimensions or select another vector provider.");

        var capabilities = CapabilityBinding.Of(_store);
        _shape = capabilities.Get<IVectorSpaceShape>();
        _visibilityBarrier = capabilities.Get<IVisibilityBarrier>();
        _filtered = capabilities.Get<IFilteredNearest>()?.Dispatch(FilteredNearestAdapterFactory.Instance);

        _descriptor = EntityDescriptor.For(typeof(TEntity));
        _readContributors = ReadScopeFold.Ordered(services.GetServices<IReadFilterContributor>());
        _scopePlan = services.GetRequiredService<DataScopePlan>();
        _scope = _scopePlan.For(typeof(TEntity));
        _clock = services.GetService<TimeProvider>();

        var composeScope = ReadScopeFold.Compose(_readContributors, ReadScopeInput.Now(_descriptor)).CombineWriteStamped();
        if (composeScope is not null && !CanEnforceScopePredicate(composeScope))
            throw CreateScopeNotPushableException(composeScope);

        _binding.AttachLifecycle(new VectorVariantLifecycle(
            _shape,
            _visibilityBarrier,
            _plan,
            _binding.Route.Plan,
            (_store as IDataTargetLifecycle)?.ProvisionConsent ?? false,
            services));

        HashSet<string>? names = null;
        foreach (var member in _descriptor.Members)
        {
            if ((member.Flags & EntityMemberFlags.Privileged) == 0) continue;
            names ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(member.Name);
            names.Add(member.ColumnName);
        }

        _classifiedNames = names is { Count: > 0 }
            ? names.ToFrozenSet(StringComparer.OrdinalIgnoreCase)
            : FrozenSet<string>.Empty;
    }

    public object InnerRepository => _store;

    public Task Save(VectorPoint<TKey> point, VectorScope ignored, CancellationToken ct = default)
        => Save([point ?? throw new ArgumentNullException(nameof(point))], ignored, ct);

    public async Task<BatchResult<TKey>> Save(
        IReadOnlyList<VectorPoint<TKey>> points,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        var (context, variant, space, _, _) = Enter("vector batch save", ct);
        RefuseInHold(context);

        if (points.Count == 0)
            return new BatchResult<TKey>(Array.Empty<BatchItemResult<TKey>>(),
                _vectorProfile.BatchAtomic ? BatchAtomicity.Atomic : BatchAtomicity.NotGuaranteed);

        var prepared = new VectorWriteItem[points.Count];
        var writtenIds = _plan.Visibility == VectorVisibility.Session && _visibilityBarrier is not null
            ? new StorageId[points.Count]
            : null;
        for (var i = 0; i < points.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var point = points[i] ?? throw new ArgumentNullException($"points[{i}]");
            VectorEmbeddings.Validate(point.Embedding.Span, _plan, $"points[{i}].Embedding");
            var storageId = VectorStorageIds.Issue(space, point.Id, _vectorProfile.IdForm);
            var metadata = PrepareWriteMetadata(point.Metadata, storageId, context.Bound.Values);
            prepared[i] = new VectorWriteItem(storageId, point.Embedding, metadata);
            if (writtenIds is not null) writtenIds[i] = storageId;
        }

        await EnsureVariantReady(context, variant, DataOperationEffect.Write, ct).ConfigureAwait(false);

        var outcomes = await VectorBatching.WriteWithOutcomes(
            _store,
            prepared,
            space,
            _vectorProfile,
            _storeProfile,
            (writeTask, _) => Call(context, DataOperationEffect.Write, () => writeTask),
            (ids, token) => Call(context, DataOperationEffect.Read, () => _store.Read(ids, space, withEmbedding: false, token)),
            ct).ConfigureAwait(false);

        if (writtenIds is not null)
        {
            await Call(
                context,
                DataOperationEffect.Read,
                () => _visibilityBarrier!.MakeVisible(space, writtenIds, present: true, ct)).ConfigureAwait(false);
        }

        var items = new BatchItemResult<TKey>[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var outcome = outcomes[i] == WriteOutcome.Updated ? MutationOutcome.Updated : MutationOutcome.Inserted;
            items[i] = new BatchItemResult<TKey>(i, points[i].Id, outcome);
        }

        return new BatchResult<TKey>(
            items,
            _vectorProfile.BatchAtomic ? BatchAtomicity.Atomic : BatchAtomicity.NotGuaranteed);
    }

    public async Task<VectorPoint<TKey>?> Get(TKey id, VectorScope ignored, CancellationToken ct = default)
    {
        var results = await Get([id], ignored, ct).ConfigureAwait(false);
        return results[0];
    }

    public async Task<IReadOnlyList<VectorPoint<TKey>?>> Get(
        IReadOnlyList<TKey> ids,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var (context, variant, space, predicate, _) = Enter("vector get", ct);
        if (ids.Count == 0) return Array.Empty<VectorPoint<TKey>?>();

        if (await IsMissingExternalReadAsync(context, variant, space, ct).ConfigureAwait(false))
            return new VectorPoint<TKey>?[ids.Count];

        await EnsureVariantReady(context, variant, DataOperationEffect.Read, ct).ConfigureAwait(false);

        var storageIds = new StorageId[ids.Count];
        for (var i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            storageIds[i] = VectorStorageIds.Issue(space, ids[i], _vectorProfile.IdForm);
        }

        var compiledPredicate = predicate is null ? null : DictionaryFilterEvaluator.Compile(predicate);
        var result = new VectorPoint<TKey>?[ids.Count];
        var offset = 0;

        foreach (var chunk in VectorBatching.ChunkIds(storageIds, _vectorProfile.MaxBatchPoints))
        {
            var stored = await Call(context, DataOperationEffect.Read,
                () => _store.Read(chunk, space, withEmbedding: true, ct)).ConfigureAwait(false);
            if (stored.Count != chunk.Count)
                throw new InvalidOperationException(
                    $"Vector store returned {stored.Count} records for a read chunk of {chunk.Count}.");

            for (var i = 0; i < stored.Count; i++)
            {
                var item = stored[i];
                if (item is not null &&
                    (compiledPredicate is null || compiledPredicate(VectorCanonicalValues.ToMetadataBag(item.Metadata))))
                {
                    var cleaned = VectorCanonicalValues.StripReservedKeys(item.Metadata, _storeProfile.ReservedMetadataPrefix);
                    result[offset + i] = new VectorPoint<TKey>(ids[offset + i], item.Embedding, cleaned);
                }
            }

            offset += chunk.Count;
        }

        return result;
    }

    public async Task<bool> Delete(TKey id, VectorScope ignored, CancellationToken ct = default)
    {
        var batch = await Delete([id], ignored, ct).ConfigureAwait(false);
        return batch.Items[0].Outcome == MutationOutcome.Deleted;
    }

    public async Task<BatchResult<TKey>> Delete(
        IReadOnlyList<TKey> ids,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var (context, variant, space, predicate, _) = Enter("vector delete", ct);
        RefuseInHold(context);
        if (ids.Count == 0)
            return new BatchResult<TKey>(Array.Empty<BatchItemResult<TKey>>(), BatchAtomicity.NotGuaranteed);

        await EnsureVariantReady(context, variant, DataOperationEffect.Write, ct).ConfigureAwait(false);

        var compiledPredicate = predicate is null ? null : DictionaryFilterEvaluator.Compile(predicate);
        var storageIds = new StorageId[ids.Count];
        for (var i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            storageIds[i] = VectorStorageIds.Issue(space, ids[i], _vectorProfile.IdForm);
        }

        var items = new BatchItemResult<TKey>[ids.Count];
        var removedIds = _plan.Visibility == VectorVisibility.Session && _visibilityBarrier is not null
            ? new List<StorageId>(ids.Count)
            : null;
        var offset = 0;

        foreach (var chunk in VectorBatching.ChunkIds(storageIds, _vectorProfile.MaxBatchPoints))
        {
            if (compiledPredicate is not null)
            {
                var existing = await Call(context, DataOperationEffect.Read,
                    () => _store.Read(chunk, space, withEmbedding: false, ct)).ConfigureAwait(false);

                var permitted = new List<StorageId>(chunk.Count);
                var permittedIndex = new List<int>(chunk.Count);
                for (var i = 0; i < chunk.Count; i++)
                {
                    var item = existing[i];
                    if (item is not null && compiledPredicate(VectorCanonicalValues.ToMetadataBag(item.Metadata)))
                    {
                        permitted.Add(chunk[i]);
                        permittedIndex.Add(i);
                    }
                    else
                    {
                        items[offset + i] = new BatchItemResult<TKey>(offset + i, ids[offset + i], MutationOutcome.Missing);
                    }
                }

                if (permitted.Count > 0)
                {
                    var removed = await Call(context, DataOperationEffect.Write,
                        () => _store.Remove(permitted, space, ct)).ConfigureAwait(false);
                    for (var i = 0; i < permitted.Count; i++)
                    {
                        var slotIndex = offset + permittedIndex[i];
                        var outcome = removed[i] ? MutationOutcome.Deleted : MutationOutcome.Missing;
                        items[slotIndex] = new BatchItemResult<TKey>(slotIndex, ids[slotIndex], outcome);
                        if (removed[i] && removedIds is not null) removedIds.Add(permitted[i]);
                    }
                }
            }
            else
            {
                var removed = await Call(context, DataOperationEffect.Write,
                    () => _store.Remove(chunk, space, ct)).ConfigureAwait(false);
                for (var i = 0; i < chunk.Count; i++)
                {
                    var outcome = removed[i] ? MutationOutcome.Deleted : MutationOutcome.Missing;
                    items[offset + i] = new BatchItemResult<TKey>(offset + i, ids[offset + i], outcome);
                    if (removed[i] && removedIds is not null) removedIds.Add(chunk[i]);
                }
            }

            offset += chunk.Count;
        }

        if (removedIds is { Count: > 0 })
        {
            await Call(
                context,
                DataOperationEffect.Read,
                () => _visibilityBarrier!.MakeVisible(space, removedIds, present: false, ct)).ConfigureAwait(false);
        }

        return new BatchResult<TKey>(items, BatchAtomicity.NotGuaranteed);
    }

    public async Task<VectorSearchResult<TKey>> Search(
        VectorSearchRequest request,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (context, variant, space, predicate, contributed) = Enter("vector search", ct);
        if (contributed is not null && !CanEnforceScopePredicate(contributed))
            throw CreateScopeNotPushableException(contributed);

        if (await IsMissingExternalReadAsync(context, variant, space, ct).ConfigureAwait(false))
        {
            VectorSearchOrchestrator.ValidateRequest(space, request, _vectorProfile);
            return new VectorSearchResult<TKey>(
                Array.Empty<VectorMatch<TKey>>(),
                null,
                new VectorSearchExecution(space.Plan.Metric, _vectorProfile.Accuracy, 0));
        }

        await EnsureVariantReady(context, variant, DataOperationEffect.Read, ct).ConfigureAwait(false);

        var combined = predicate is null
            ? request.Filter
            : request.Filter is null
                ? predicate
                : Filter.All(request.Filter, predicate);

        if (_filtered is not null)
        {
            var walk = _filtered.Walk(combined, _vectorProfile.IndexedValueForm);
            if (walk.MatchesNone)
            {
                VectorSearchOrchestrator.ValidateRequest(space, request, _vectorProfile);
                return new VectorSearchResult<TKey>(
                    Array.Empty<VectorMatch<TKey>>(),
                    null,
                    new VectorSearchExecution(space.Plan.Metric, _vectorProfile.Accuracy, 0));
            }

            return await VectorSearchOrchestrator.Search(
                _store,
                space,
                request,
                walk.Residual,
                _vectorProfile,
                _storeProfile,
                (nearest, token) => Call(
                    context,
                    DataOperationEffect.Read,
                    () => walk.HasNativeFilter
                        ? _filtered.Nearest(nearest, walk.NativeFilter!, space, token)
                        : _store.Nearest(nearest, space, token)),
                ct).ConfigureAwait(false);
        }

        return await VectorSearchOrchestrator.Search(
            _store,
            space,
            request,
            combined,
            _vectorProfile,
            _storeProfile,
            (nearest, token) => Call(context, DataOperationEffect.Read, () => _store.Nearest(nearest, space, token)),
            ct).ConfigureAwait(false);
    }

    public async Task Clear(VectorScope ignored, CancellationToken ct = default)
    {
        var (context, variant, space, predicate, contributed) = Enter("vector clear", ct);
        RefuseInHold(context);
        if (contributed is not null && !CanEnforceScopePredicate(contributed))
            throw CreateScopeNotPushableException(contributed);

        await EnsureVariantReady(context, variant, DataOperationEffect.Write, ct).ConfigureAwait(false);

        if (predicate is not null && _filtered is not null)
        {
            var walk = _filtered.Walk(predicate, _vectorProfile.IndexedValueForm);
            if (walk.MatchesNone) return;
            if (walk.Residual is not null)
                throw CreateScopeNotPushableException(walk.Residual);
            if (walk.HasNativeFilter)
            {
                _ = await Call(context, DataOperationEffect.Write, () => _filtered.Clear(space, walk.NativeFilter!, ct))
                    .ConfigureAwait(false);
                return;
            }
        }

        _ = await Call(context, DataOperationEffect.Write, () => _store.Clear(space, ct)).ConfigureAwait(false);
    }

    public Task Sync(VectorScope ignored, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_visibilityBarrier is null) return Task.CompletedTask;
        var (context, _, space, _, _) = Enter("vector sync", ct);
        return Call(context, DataOperationEffect.Read, () => _visibilityBarrier.MakeVisible(space, Array.Empty<StorageId>(), present: true, ct));
    }

    public Task Upsert(TKey id, float[] embedding, object? metadata = null, CancellationToken ct = default) =>
        Save(new VectorPoint<TKey>(id, new ReadOnlyMemory<float>(embedding), metadata as DataObject ?? VectorMetadata.FromDictionary(metadata as IDictionary)), VectorScope.Unscoped, ct);

    public async Task<int> UpsertMany(IEnumerable<(TKey Id, float[] Embedding, object? Metadata)> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var points = items.Select(static item => new VectorPoint<TKey>(
            item.Id,
            new ReadOnlyMemory<float>(item.Embedding),
            item.Metadata as DataObject ?? VectorMetadata.FromDictionary(item.Metadata as IDictionary))).ToArray();
        var result = await Save(points, VectorScope.Unscoped, ct).ConfigureAwait(false);
        return result.Items.Count;
    }

    public async Task<VectorQueryResult<TKey>> Search(VectorQueryOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await Search(new VectorSearchRequest(
            new ReadOnlyMemory<float>(options.Query),
            options.TopK,
            options.Filter,
            options.VectorName ?? _plan.Name,
            MinimumSimilarity: null,
            options.SearchText,
            options.Alpha,
            options.ContinuationToken), VectorScope.Unscoped, ct).ConfigureAwait(false);
        return new VectorQueryResult<TKey>(result.Items, result.Continuation, VectorTotalKind.Unknown);
    }

    public Task<bool> Delete(TKey id, CancellationToken ct = default)
    {
        RejectUnscoped("vector delete");
        return Delete(id, VectorScope.Unscoped, ct);
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        RejectUnscoped("vector batch delete");
        ArgumentNullException.ThrowIfNull(ids);
        var result = await Delete(ids as IReadOnlyList<TKey> ?? ids.ToArray(), VectorScope.Unscoped, ct).ConfigureAwait(false);
        return result.Items.Count(static item => item.Outcome == MutationOutcome.Deleted);
    }

    public async Task<float[]?> GetEmbedding(TKey id, CancellationToken ct = default)
    {
        RejectUnscoped("vector embedding read");
        return (await Get(id, VectorScope.Unscoped, ct).ConfigureAwait(false))?.Embedding.ToArray();
    }

    public async Task<Dictionary<TKey, float[]>> GetEmbeddings(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        RejectUnscoped("vector batch embedding read");
        ArgumentNullException.ThrowIfNull(ids);
        var points = await Get(ids as IReadOnlyList<TKey> ?? ids.ToArray(), VectorScope.Unscoped, ct).ConfigureAwait(false);
        var map = new Dictionary<TKey, float[]>();
        foreach (var point in points)
            if (point is not null) map[point.Id] = point.Embedding.ToArray();
        return map;
    }

    public async Task VectorEnsureCreated(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (context, variant, _, _, _) = Enter("vector ensure created", ct, schemaOnly: true);
        await EnsureVariantReady(context, variant, DataOperationEffect.SchemaOrAdmin, ct).ConfigureAwait(false);
    }

    public Task Flush(CancellationToken ct = default) => Clear(VectorScope.Unscoped, ct);

    public IAsyncEnumerable<VectorExportBatch<TKey>> ExportAll(int? batchSize = null, CancellationToken ct = default)
        => throw new NotSupportedException($"Vector store '{_store.GetType().Name}' does not support ExportAll.");

    public void Describe(ICapabilities capabilities)
    {
        capabilities
            .Add(VectorCaps.Knn)
            .Add(VectorCaps.Filters, FilterSupport.Full)
            .Add(VectorCaps.BulkUpsert)
            .Add(VectorCaps.BulkDelete)
            .Add(VectorCaps.ScoreNormalization)
            .Add(VectorCaps.DynamicCollections)
            .Add(VectorCaps.ScopeIsolation)
            .Add(VectorCaps.Isolation.ContainerScoped)
            .Add(VectorCaps.Isolation.DatabaseScoped)
            .Add(VectorCaps.Isolation.RowScoped);

        if (_vectorProfile.BatchAtomic)
            capabilities.Add(VectorCaps.AtomicBatch);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_store is IDisposable disposable) disposable.Dispose();
        else if (_store is IAsyncDisposable asyncDisposable) asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_store is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (_store is IDisposable disposable) disposable.Dispose();
    }

    private (DataOperationContext Context, StorageVariant Variant, VectorSpace Space, Filter? Predicate, Filter? Contributed) Enter(
        string operation,
        CancellationToken ct,
        bool schemaOnly = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        var context = DataOperationContext.Capture(_scope, operation, schemaOnly, _binding.Variants, _clock, ct);
        var partition = _binding.Entity.Policy.IgnoreAmbientPartition ? null : context.Partition;
        var variant = _binding.Variants.Variant(partition, context.Bound.ContainerParticles);

        var identity = ComputeScopeIdentity(context.Bound.Values);
        var contributed = ReadScopeFold.Compose(_readContributors, context.ReadScope(_descriptor)).CombineWriteStamped();
        var predicate = contributed is null
            ? context.Bound.ReadFilter
            : context.Bound.ReadFilter is null
                ? contributed
                : Filter.All(contributed, context.Bound.ReadFilter);

        return (context, variant, new VectorSpace(variant.Container, _plan, identity), predicate, contributed);
    }

    private bool CanEnforceScopePredicate(Filter scopePredicate)
    {
        if (_filtered is not null)
            return _filtered.Walk(scopePredicate, _vectorProfile.IndexedValueForm).Residual is null;

        return _storeProfile.MemoryResident && _vectorProfile.Accuracy == VectorSearchAccuracy.Exact;
    }

    private NotSupportedException CreateScopeNotPushableException(Filter scopePredicate) =>
        new($"Vector search on scoped entity '{typeof(TEntity).Name}' requires enforcing read-scope predicate '{scopePredicate}', " +
            $"which vector adapter '{_binding.Route.Plan.Adapter}' cannot push natively (vector §3.3). " +
            "Select an adapter implementing IFilteredNearest<TNode> with support for the scope operators or remove the unpushable scope axis.");

    private async ValueTask<bool> IsMissingExternalReadAsync(
        DataOperationContext context,
        StorageVariant variant,
        VectorSpace space,
        CancellationToken ct)
    {
        if (_binding.Route.Plan.StorageLifecycle != StorageLifecycle.External ||
            _shape is null ||
            variant.Node is not null)
            return false;

        return await Call(context, DataOperationEffect.Read, () => _shape.Describe(space, ct)).ConfigureAwait(false) is null;
    }

    private ValueTask EnsureVariantReady(
        DataOperationContext context,
        StorageVariant variant,
        DataOperationEffect effect,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new ValueTask(Call(context, effect, async () =>
        {
            if (variant.Node is { } existing)
            {
                await existing.Ready(ct).ConfigureAwait(false);
                return;
            }

            await _binding.Node.Ready(ct).ConfigureAwait(false);
            await _binding.BindingNode.Ready(ct).ConfigureAwait(false);
            await _binding.VariantNode(variant).Ready(ct).ConfigureAwait(false);
        }));
    }

    private DataObject? PrepareWriteMetadata(
        DataObject? metadata,
        StorageId storageId,
        IReadOnlyDictionary<string, object?>? scopeValues)
    {
        RejectClassifiedMetadata(metadata);
        VectorCanonicalValues.RejectReservedKeys(metadata, _storeProfile.ReservedMetadataPrefix);

        var hasScope = scopeValues is { Count: > 0 };
        var needsLogicalId = _vectorProfile.IdForm.Kind != StorageIdKind.Any;
        DataObject? prepared;

        if (!hasScope && !needsLogicalId)
        {
            prepared = VectorMetadata.Clone(metadata);
        }
        else
        {
            var properties = new List<DataProperty>((metadata?.Properties.Count ?? 0) + (scopeValues?.Count ?? 0) + (needsLogicalId ? 1 : 0));
            if (metadata is not null)
            {
                foreach (var property in metadata.Properties)
                {
                    if (hasScope && scopeValues!.ContainsKey(property.Name)) continue;
                    if (needsLogicalId && string.Equals(property.Name, VectorCanonicalValues.LogicalIdMetadataKey, StringComparison.Ordinal))
                        continue;
                    properties.Add(new DataProperty(property.Name, property.Value));
                }
            }

            if (hasScope)
            {
                foreach (var kv in scopeValues!)
                    properties.Add(new DataProperty(kv.Key, kv.Value));
            }

            if (needsLogicalId)
                properties.Add(new DataProperty(VectorCanonicalValues.LogicalIdMetadataKey, storageId.LogicalKey));

            prepared = VectorMetadata.Clone(new DataObject(properties));
        }

        if (_storeProfile.MaxMetadataBytes is { } maxBytes)
        {
            var bytes = VectorCanonicalValues.EstimateMetadataBytes(prepared);
            if (bytes > maxBytes)
                throw new InvalidOperationException(
                    $"Vector metadata uses approximately {bytes} bytes, exceeding the store limit of {maxBytes} bytes per point.");
        }

        return prepared;
    }

    private Task Call(DataOperationContext operation, DataOperationEffect effect, Func<Task> call) =>
        Call(operation, effect, async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        });

    private async Task<TResult> Call<TResult>(DataOperationContext operation, DataOperationEffect effect, Func<Task<TResult>> call)
    {
        if (_storeProfile.Failures is not { } map)
            return await call().ConfigureAwait(false);

        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AdapterFailureException)
        {
            var context = new DataFailureContext(
                _binding.Route.Plan.Adapter,
                _binding.Source,
                operation.Operation,
                effect,
                Dispatched: true,
                CommitBoundaryCrossed: effect == DataOperationEffect.Write);
            if (!DataFailurePolicy.TryClassify(ex, context, map, out var failure, out var meaning, out var nativeCode))
                throw;

            var retrySafe = failure.Retry == DataRetryDisposition.BeforeDispatchOnly ||
                (effect == DataOperationEffect.Read && failure.Retry == DataRetryDisposition.RequiresIdempotency);
            throw new AdapterFailureException(
                meaning,
                nativeCode,
                retrySafe,
                failure.Message,
                innerException: ex,
                nodeId: _binding.Node.Id);
        }
    }

    private static string ComputeScopeIdentity(IReadOnlyDictionary<string, object?>? values)
    {
        if (values is null || values.Count == 0) return string.Empty;
        var text = new StringBuilder();
        foreach (var value in values.OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            text.Append(value.Key).Append('\u001f');
            text.Append(value.Value?.GetType().FullName).Append('\u001f');
            text.Append(Convert.ToString(value.Value, CultureInfo.InvariantCulture)).Append('\u001e');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void RefuseInHold(DataOperationContext operation)
    {
        if (operation.UnitOfWork is not { IsHeld: true, IsCompleted: false } hold) return;
        throw new NotSupportedException(
            $"'{operation.Operation}' cannot join the held transaction '{hold.Name}': a vector store is not part of its native " +
            "transaction, so the write would run now and survive its rollback. Write the vector after EntityContext.Commit, " +
            "outside the scope.");
    }

    private void RejectUnscoped(string operation)
    {
        if (!_scope.HasLogicalFields) return;
        throw new NotSupportedException(
            $"{operation} cannot preserve the compiled scope guarantee for vector entity " +
            $"'{typeof(TEntity).Name}' because this adapter operation has no metadata predicate. Use a scoped " +
            "vector search or a provider capability that explicitly guarantees scoped by-id/admin operations.");
    }

    private void RejectClassifiedMetadata(DataObject? metadata)
    {
        if (_classifiedNames.Count == 0 || metadata is null) return;
        foreach (var property in metadata.Properties)
        {
            if (_classifiedNames.Contains(property.Name))
                throw new NotSupportedException(
                    $"Vector metadata for '{typeof(TEntity).Name}' cannot include privileged/classified field '{property.Name}'. Remove [Privileged] and [Classified] fields from vector metadata payloads.");
        }
    }
}
