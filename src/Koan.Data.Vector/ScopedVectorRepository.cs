using System;
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Aodb;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Scope;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Vector;

/// <summary>
/// GAP C 0.3 — the data-axis isolation chokepoint for the <b>vector</b> path. Decorates an
/// <see cref="IVectorSearchRepository{TEntity,TKey}"/> and is <b>completely contributor-agnostic</b>: it reuses the
/// EXACT same registered seams the data path uses, never re-deriving any axis logic of its own.
/// <list type="bullet">
/// <item><b>Write</b> (Upsert/UpsertMany): stamps every applicable <c>ManagedFieldDescriptor</c>'s value into the
/// vector metadata (the registered write-stamp contributor — equality AND non-equality fields, so a read predicate's
/// fields are present to filter on).</item>
/// <item><b>Search</b>: ANDs the write-stamped slice of the composed <see cref="ReadScopeFold.Compose"/> Aodb (the ONE
/// provenance-tagging composer the facade + diagnostic share) into the query — so tenancy's equality AND a moderation
/// axis's non-equality predicate both scope a KNN, with no hand-rolled predicate here. An OPERATION-SOURCED axis
/// (e.g. [SoftDelete]'s <c>__deleted</c>, set on the DATA row's delete, never stamped into the independent vector store)
/// is excluded by its <see cref="FieldProvenance"/> via <see cref="Aodb.CombineWriteStamped"/> — store-aware push as
/// data, not a per-plane fork.</item>
/// <item><b>Guard</b>: runs every registered <see cref="IStorageGuard"/> (the same fail-closed gate data + storage
/// use) — so an op with no scope in an active axis fails closed rather than reading/writing unscoped.</item>
/// </list>
/// Applied at <see cref="VectorService.TryGetRepository{TEntity,TKey}"/>, the one place every facade
/// (<c>Vector&lt;T&gt;</c>, <c>VectorData&lt;T&gt;</c>, and the direct-<c>Repo</c> writes) resolves the repository.
/// Off (no contributors / no managed field / no guard registered) ⇒ pass-through (byte-identical). Fail-closed when
/// the fold yields a predicate but the adapter does not announce metadata filtering (<see cref="VectorCaps.Filters"/>).
///
/// <para>v1 follow-ons (noted, not yet closed): <c>Delete</c>/<c>GetEmbedding</c> by-id (no filter slot — IDOR);
/// <c>ExportAll</c>/<c>Flush</c> admin ops; non-dictionary metadata cannot be stamped and is excluded on read (safe).</para>
/// </summary>
internal sealed class ScopedVectorRepository<TEntity, TKey> :
    IVectorSearchRepository<TEntity, TKey>, IDescribesCapabilities, IInstructionExecutor<TEntity>,
    IDecoratedVectorRepository, IDisposable, IAsyncDisposable
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public object InnerRepository => _inner;

    private readonly IVectorSearchRepository<TEntity, TKey> _inner;
    private readonly IReadFilterContributor[] _readContributors;
    private readonly IStorageGuard[] _guards;
    private readonly DataSubjectScope _scope;
    private readonly bool _canFilter;
    private readonly bool _canScope;
    private readonly OverlayNamingRule? _overlayNaming;
    private readonly FrozenSet<string> _classifiedNames;
    private readonly StorageVariants _variants;
    private readonly TimeProvider? _clock;
    private int _disposed;

    public ScopedVectorRepository(IVectorSearchRepository<TEntity, TKey> inner, StorageVariants variants, IServiceProvider sp)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        // The repository's storage variants (data 3): each operation's context carries them, made current while the
        // inner store runs, so its VectorAdapterNaming call reads the variant's issued name (the D3b bridge, R60).
        _variants = variants ?? throw new ArgumentNullException(nameof(variants));
        _clock = sp.GetService<TimeProvider>();
        // Resolve the SAME registered contributor seams the data path consumes (boot-stable singletons).
        _readContributors = sp.GetServices<IReadFilterContributor>().ToArray();
        _guards = sp.GetServices<IStorageGuard>().ToArray();
        _scope = sp.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        var capabilities = VectorCaps.Describe(inner, inner.GetType().Name);
        _canFilter = capabilities.Has(VectorCaps.Filters);
        _canScope = capabilities.Has(VectorCaps.ScopeIsolation);
        // ARCH-0102 §5: the adapter DECLARES how to spell overlay (__-marked) fields in its store; the framework
        // applies it at write-stamp AND read-filter from this one declaration. null ⇒ the __ default (no rename).
        _overlayNaming = (inner as IOverlayNamingAware)?.OverlayNaming;
        HashSet<string>? names = null;
        foreach (var member in EntityDescriptor.For(typeof(TEntity)).Members)
        {
            if ((member.Flags & EntityMemberFlags.Privileged) == 0)
                continue;

            names ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(member.Name);
            names.Add(member.ColumnName);
        }

        _classifiedNames = names is { Count: > 0 }
            ? names.ToFrozenSet(StringComparer.OrdinalIgnoreCase)
            : FrozenSet<string>.Empty;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_inner is IDisposable disposable)
            disposable.Dispose();
        else if (_inner is IAsyncDisposable asyncDisposable)
            asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_inner is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (_inner is IDisposable disposable)
            disposable.Dispose();
    }

    public Task Upsert(TKey id, float[] embedding, object? metadata = null, CancellationToken ct = default)
    {
        using var operation = Enter("vector write", ct);
        RefuseInHold(operation.Context);
        RejectClassifiedMetadata(metadata);
        var scoped = operation.Context.Values;
        RunGuards();
        return _inner.Upsert(id, embedding, StampScope(metadata, scoped), ct);
    }

    public Task<int> UpsertMany(IEnumerable<(TKey Id, float[] Embedding, object? Metadata)> items, CancellationToken ct = default)
    {
        using var operation = Enter("vector batch write", ct);
        ArgumentNullException.ThrowIfNull(items);
        RefuseInHold(operation.Context);
        var scoped = operation.Context.Values;
        RunGuards();
        if (_classifiedNames.Count == 0)
            return _inner.UpsertMany(items.Select(x => (x.Id, x.Embedding, StampScope(x.Metadata, scoped))), ct);

        var prepared = items.Select(x =>
        {
            RejectClassifiedMetadata(x.Metadata);
            return (x.Id, x.Embedding, StampScope(x.Metadata, scoped));
        }).ToArray();
        return _inner.UpsertMany(prepared, ct);
    }

    public Task Save(VectorPoint<TKey> point, VectorScope ignored, CancellationToken ct = default)
    {
        using var operation = Enter("vector save", ct);
        ArgumentNullException.ThrowIfNull(point);
        RefuseInHold(operation.Context);
        RejectClassifiedMetadata(point.Metadata);
        var scope = CompileScope(operation.Context);
        return _inner.Save(point with { Metadata = StampScope(point.Metadata, scope.Values) }, scope, ct);
    }

    public Task<BatchResult<TKey>> Save(
        IReadOnlyList<VectorPoint<TKey>> points,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        using var operation = Enter("vector batch save", ct);
        ArgumentNullException.ThrowIfNull(points);
        RefuseInHold(operation.Context);
        if (_classifiedNames.Count > 0)
        {
            for (var i = 0; i < points.Count; i++)
                RejectClassifiedMetadata(points[i].Metadata);
        }
        var scope = CompileScope(operation.Context);
        var stamped = points.Select(point => point with
        {
            Metadata = StampScope(point.Metadata, scope.Values)
        }).ToArray();
        return _inner.Save(stamped, scope, ct);
    }

    public Task<VectorPoint<TKey>?> Get(TKey id, VectorScope ignored, CancellationToken ct = default)
    {
        using var operation = Enter("vector get", ct);
        var scope = CompileScope(operation.Context);
        return _inner.Get(id, scope, ct);
    }

    public Task<IReadOnlyList<VectorPoint<TKey>?>> Get(
        IReadOnlyList<TKey> ids,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        using var operation = Enter("vector get many", ct);
        ArgumentNullException.ThrowIfNull(ids);
        var scope = CompileScope(operation.Context);
        return _inner.Get(ids, scope, ct);
    }

    public Task<bool> Delete(TKey id, VectorScope ignored, CancellationToken ct = default)
    {
        using var operation = Enter("vector delete", ct);
        RefuseInHold(operation.Context);
        var scope = CompileScope(operation.Context);
        return _inner.Delete(id, scope, ct);
    }

    public Task<BatchResult<TKey>> Delete(
        IReadOnlyList<TKey> ids,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        using var operation = Enter("vector batch delete", ct);
        ArgumentNullException.ThrowIfNull(ids);
        RefuseInHold(operation.Context);
        var scope = CompileScope(operation.Context);
        return _inner.Delete(ids, scope, ct);
    }

    public Task<VectorSearchResult<TKey>> Search(
        VectorSearchRequest request,
        VectorScope ignored,
        CancellationToken ct = default)
    {
        using var operation = Enter("vector search", ct);
        ArgumentNullException.ThrowIfNull(request);
        var scope = CompileScope(operation.Context);
        if (request.Filter is not null && !_canFilter)
            throw new NotSupportedException(
                $"Vector search for '{typeof(TEntity).Name}' uses Where(...), but adapter " +
                $"'{_inner.GetType().Name}' does not announce {nameof(VectorCaps.Filters)}. " +
                "Remove the filter or select an adapter that can enforce it.");
        if (scope.Predicate is not null && !_canFilter &&
            (!_canScope || scope.ResidualPredicate is not null))
            throw new NotSupportedException(
                $"Vector search for '{typeof(TEntity).Name}' requires a row predicate that adapter " +
                $"'{_inner.GetType().Name}' cannot enforce. Select an adapter with metadata filtering or native scope isolation.");
        var combined = _canFilter
            ? scope.Predicate is null
                ? request.Filter
                : request.Filter is null
                    ? scope.Predicate
                    : Filter.All(request.Filter, scope.Predicate)
            : request.Filter;
        return _inner.Search(request with { Filter = combined }, scope, ct);
    }

    public Task Clear(VectorScope ignored, CancellationToken ct = default)
    {
        using var operation = Enter("vector clear", ct);
        RefuseInHold(operation.Context);
        var scope = CompileScope(operation.Context);
        return _inner.Clear(scope, ct);
    }

    public Task Sync(VectorScope ignored, CancellationToken ct = default)
    {
        using var operation = Enter("vector sync", ct);
        var scope = CompileScope(operation.Context);
        return _inner.Sync(scope, ct);
    }

    public Task<VectorQueryResult<TKey>> Search(VectorQueryOptions options, CancellationToken ct = default)
    {
        using var operation = Enter("vector search", ct);
        ArgumentNullException.ThrowIfNull(options);
        var scoped = operation.Context.ReadFilter;
        RunGuards();
        // ARCH-0102 §3: the vector index write-stamps ambient fields but never runs an operation (e.g. soft-delete),
        // so it pushes only the write-stamped, non-operation-sourced slice of the composed Aodb — the one composer
        // tags provenance, the decorator just realizes its store's slice (the former bespoke FilterMentions fork is gone).
        var contributed = ReadScopeFold.Compose(_readContributors, typeof(TEntity)).CombineWriteStamped();
        var scope = contributed is null
            ? scoped
            : scoped is null
                ? contributed
                : Filter.All(contributed, scoped);
        if (scope is null) return _inner.Search(options, ct);                 // no enforceable axis scopes this type ⇒ unchanged
        if (!_canFilter)
            throw new NotSupportedException(
                $"Vector search on a scoped entity '{typeof(TEntity).Name}' fails closed: adapter " +
                $"'{_inner.GetType().Name}' does not announce metadata filtering ({nameof(VectorCaps.Filters)}), so the " +
                $"read-scope predicate cannot be enforced (GAP C 0.3 / DATA-0106 §4).");
        scope = RenameOverlayFields(scope);                                   // §5: spell __ fields per the adapter's rule
        var combined = options.Filter is null ? scope : Filter.All(options.Filter, scope);
        return _inner.Search(options with { Filter = combined }, ct);
    }

    // These adapter contracts carry no metadata predicate. Reject rather than turn a tenant-qualified identity into
    // an unqualified by-id/admin operation. A future capability may earn a faithful native realization.
    public Task<bool> Delete(TKey id, CancellationToken ct = default)
    {
        using var operation = Enter("vector delete", ct);
        RefuseInHold(operation.Context);
        RejectUnscoped("vector delete");
        return _inner.Delete(id, ct);
    }

    public Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        using var operation = Enter("vector batch delete", ct);
        RefuseInHold(operation.Context);
        RejectUnscoped("vector batch delete");
        return _inner.DeleteMany(ids, ct);
    }

    public Task<float[]?> GetEmbedding(TKey id, CancellationToken ct = default)
    {
        using var operation = Enter("vector embedding read", ct);
        RejectUnscoped("vector embedding read");
        return _inner.GetEmbedding(id, ct);
    }

    public Task<Dictionary<TKey, float[]>> GetEmbeddings(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        using var operation = Enter("vector batch embedding read", ct);
        RejectUnscoped("vector batch embedding read");
        return _inner.GetEmbeddings(ids, ct);
    }

    public Task VectorEnsureCreated(CancellationToken ct = default)
    {
        using var operation = Enter("vector ensure created", ct, schemaOnly: true);
        return _inner.VectorEnsureCreated(ct);
    }

    public Task Flush(CancellationToken ct = default)
    {
        using var operation = Enter("vector flush", ct);
        RefuseInHold(operation.Context);
        RejectUnscoped("vector flush");
        return _inner.Flush(ct);
    }

    public IAsyncEnumerable<VectorExportBatch<TKey>> ExportAll(int? batchSize = null, CancellationToken ct = default)
    {
        using (Enter("vector export", ct)) RejectUnscoped("vector export");
        return _inner.ExportAll(batchSize, ct);
    }

    public void Describe(ICapabilities caps)
    {
        VectorCaps.Describe(_inner, _inner.GetType().Name).CopyInto(caps);
        // ARCH-0103 §6 — the vector plane realizes all three AODB isolation modes through THIS decorator (the one
        // chokepoint wrapping every vector adapter), so the isolation tokens are declared here, not on the inner:
        //   • Container + Database — the shared name-mangling floor (VectorAdapterNaming over StorageNameGenerator)
        //     folds the ambient partition and the Database-mode routed source into a DISTINCT physical
        //     collection/index/class for EVERY vector adapter uniformly, so both modes are realized fleet-wide.
        //     (Database here is the LAZY name-fold posture — any ambient source resolves to a distinct collection, so
        //     there is no external-only fail-close-on-unconfigured; that posture clause of DataCaps.Isolation.DatabaseScoped
        //     is record-plane-specific, see the token doc.)
        //   • RowScoped — the overlay write-stamp + read-filter (above) realizes Shared, but only when the inner
        //     adapter announces metadata filtering (VectorCaps.Filters); the Shared path already fail-closes on its
        //     absence, so the token is gated on the same bit. Each token is co-defined with its proof
        //     (ARCH-0094) by VectorAodbConformanceSpecsBase — declare-but-not-realize goes red.
        caps.Add(DataCaps.Isolation.ContainerScoped).Add(DataCaps.Isolation.DatabaseScoped);
        // Row isolation may be realized either through general provider-side filtering or through a provider-native
        // opaque scope identity. The latter intentionally does not imply arbitrary user Where(...) support.
        if (_canFilter || _canScope) caps.Add(DataCaps.Isolation.RowScoped);
    }

    public Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default)
    {
        using var operation = Enter("vector instruction", ct);
        RejectUnscoped("vector instruction");
        return _inner is IInstructionExecutor<TEntity> exec
            ? exec.Execute<TResult>(instruction, ct)
            : throw new NotSupportedException($"Vector adapter '{_inner.GetType().Name}' does not support instructions.");
    }

    // Retain the legacy Data-specific guards for non-segmentation contributors. Hard segmentation has already bound
    // once at each operation entry and is not rediscovered through this enumerable.
    private void RunGuards()
    {
        for (var i = 0; i < _guards.Length; i++) _guards[i].Guard(typeof(TEntity));
    }

    // Stamp EVERY applicable managed field's value into the metadata (the registered ManagedFieldDescriptor seam —
    // equality and non-equality alike, so a read-filter predicate has its fields to match). Off / non-dict metadata ⇒
    // unchanged (a non-dict cannot be stamped and is excluded by the read-filter on read — safe, not a leak).
    private object? StampScope(
        object? metadata,
        IReadOnlyDictionary<string, object?>? segmented)
    {
        var managed = ManagedFieldRegistry.ForType(typeof(TEntity));
        if (managed.Count == 0 && segmented is null) return metadata;
        if (!TryGetMutableDict(metadata, out var dict)) return metadata;
        var stamped = false;
        if (segmented is not null)
        {
            foreach (var value in segmented)
            {
                dict[Rename(value.Key)] = value.Value;
                stamped = true;
            }
        }
        for (var i = 0; i < managed.Count; i++)
        {
            var v = managed[i].ValueProvider();
            if (v is null) continue;                                  // off / host / not-applicable
            dict[Rename(managed[i].StorageName)] = v;                 // §5: same overlay rename as the read filter
            stamped = true;
        }
        return stamped ? dict : metadata;
    }

    private DataObject? StampScope(DataObject? metadata, DataObject scopeValues)
    {
        if (scopeValues.Properties.Count == 0) return metadata;
        var properties = new List<DataProperty>((metadata?.Properties.Count ?? 0) + scopeValues.Properties.Count);
        if (metadata is not null) properties.AddRange(metadata.Properties);
        properties.AddRange(scopeValues.Properties);
        return new DataObject(properties);
    }

    /// <summary>
    /// Captures one vector operation's inputs at its entry (data 3), with the record plane's builder: every scope grade
    /// bound once, the unit of work, the clock and the storage variants, made current while the inner store runs. A
    /// schema operation binds no shared-row dimension, as the record plane's ensure-ready does.
    /// </summary>
    private Operation Enter(string operation, CancellationToken ct, bool schemaOnly = false)
    {
        var context = DataOperationContext.Capture(_scope, operation, schemaOnly, _variants, _clock, ct);
        return new Operation(context, CurrentDataOperation.Enter(context));
    }

    private readonly struct Operation(DataOperationContext context, CurrentDataOperation.Scope current) : IDisposable
    {
        public DataOperationContext Context { get; } = context;
        public void Dispose() => current.Dispose();
    }

    private VectorScope CompileScope(DataOperationContext bound)
    {
        RunGuards();

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (bound.Values is not null)
            foreach (var value in bound.Values) values[Rename(value.Key)] = value.Value;
        var identity = ScopeIdentity(
            values.OrderBy(static item => item.Key, StringComparer.Ordinal).ToArray());
        var managed = ManagedFieldRegistry.ForType(typeof(TEntity));
        for (var index = 0; index < managed.Count; index++)
        {
            var value = managed[index].ValueProvider();
            if (value is not null) values[Rename(managed[index].StorageName)] = value;
        }

        var contributed = ReadScopeFold.Compose(_readContributors, typeof(TEntity)).CombineWriteStamped();
        var predicate = contributed is null
            ? bound.ReadFilter
            : bound.ReadFilter is null
                ? contributed
                : Filter.All(contributed, bound.ReadFilter);
        if (predicate is not null) predicate = RenameOverlayFields(predicate);

        if (values.Count == 0 && predicate is null) return VectorScope.Unscoped;
        var ordered = values.OrderBy(static item => item.Key, StringComparer.Ordinal).ToArray();
        var data = new DataObject(ordered.Select(static item => new DataProperty(item.Key, item.Value)));
        return new VectorScope(identity, data, predicate, contributed);
    }

    private static string ScopeIdentity(IReadOnlyList<KeyValuePair<string, object?>> values)
    {
        if (values.Count == 0) return string.Empty;
        var text = new StringBuilder();
        foreach (var value in values)
        {
            text.Append(value.Key).Append('\u001f');
            text.Append(value.Value?.GetType().FullName).Append('\u001f');
            text.Append(Convert.ToString(value.Value, CultureInfo.InvariantCulture)).Append('\u001e');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    // §5 — spell an overlay field name per the adapter's declared rule (null ⇒ unchanged). The SAME rule renames
    // the write-stamp key and the read-filter field, so write-name == read-name by construction (FC-6).
    private string Rename(string name) => _overlayNaming is null ? name : _overlayNaming.Apply(name);

    // Rewrite a read-scope predicate's overlay field names per the rule. Closed Filter hierarchy ⇒ exhaustive;
    // only the framework scope is rewritten (user metadata is never in the __ namespace). null ⇒ identity.
    private Filter RenameOverlayFields(Filter f)
    {
        if (_overlayNaming is null) return f;
        return f switch
        {
            FieldFilter ff => ff with
            {
                Field = new FieldPath(
                    ff.Field.Segments.Select(_overlayNaming.Apply).ToArray(),
                    ff.Field.ManagedClrType)
            },
            AllOf a => new AllOf(a.Operands.Select(RenameOverlayFields).ToArray()),
            AnyOf a => new AnyOf(a.Operands.Select(RenameOverlayFields).ToArray()),
            Not n => new Not(RenameOverlayFields(n.Operand)),
            _ => f,                                                   // ClrFilter: opaque, never pushed to a vector store
        };
    }

    /// <summary>
    /// A vector store cannot join a held transaction (DATA-0166): the write would run now and survive the hold's rollback,
    /// so this chokepoint, which every path to a vector adapter passes, refuses it. A read goes on.
    /// </summary>
    private static void RefuseInHold(DataOperationContext operation)
    {
        if (operation.UnitOfWork is not { IsHeld: true, IsCompleted: false } hold) return;
        throw new NotSupportedException(
            $"'{operation.Operation}' cannot join the held transaction '{hold.Name}': a vector store is not part of its native " +
            "transaction, so the write would run now and survive its rollback. Write the vector after EntityContext.Commit, " +
            "outside the scope.");
    }

    // Runs after the operation's entry, which bound every dimension (and refused a missing value) already.
    private void RejectUnscoped(string operation)
    {
        if (!_scope.HasLogicalFields) return;
        throw new NotSupportedException(
            $"{operation} cannot preserve the compiled scope guarantee for vector entity " +
            $"'{typeof(TEntity).Name}' because this adapter operation has no metadata predicate. Use a scoped " +
            "vector search or a provider capability that explicitly guarantees scoped by-id/admin operations.");
    }

    private void RejectClassifiedMetadata(object? metadata)
    {
        if (_classifiedNames.Count == 0 || metadata is null) return;
        switch (metadata)
        {
            case DataObject data:
                foreach (var property in data.Properties)
                {
                    if (_classifiedNames.Contains(property.Name))
                        throw ClassifiedMetadataException(property.Name);
                }
                break;
            case IDictionary dict:
                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key is string key && _classifiedNames.Contains(key))
                        throw ClassifiedMetadataException(key);
                }
                break;
            case IReadOnlyDictionary<string, object?> roDict:
                foreach (var key in roDict.Keys)
                {
                    if (_classifiedNames.Contains(key))
                        throw ClassifiedMetadataException(key);
                }
                break;
            case IDictionary<string, object> objDict:
                foreach (var key in objDict.Keys)
                {
                    if (_classifiedNames.Contains(key))
                        throw ClassifiedMetadataException(key);
                }
                break;
        }
    }

    private static NotSupportedException ClassifiedMetadataException(string key) =>
        new($"Vector metadata for '{typeof(TEntity).Name}' cannot include privileged/classified field '{key}'. Remove [Privileged] and [Classified] fields from vector metadata payloads.");

    private static bool TryGetMutableDict(object? metadata, out Dictionary<string, object?> dict)
    {
        // Ordinal (not OrdinalIgnoreCase): the managed StorageName is canonical, and an ignore-case copy would THROW
        // on a user metadata pair that differs only in case (e.g. "Category"/"category"). Note: at runtime object? ==
        // object, so the <string,object?> cases also match a Dictionary<string,object>.
        switch (metadata)
        {
            case null: dict = new Dictionary<string, object?>(StringComparer.Ordinal); return true;
            case IDictionary<string, object?> d: dict = new Dictionary<string, object?>(d, StringComparer.Ordinal); return true;
            case IReadOnlyDictionary<string, object?> d: dict = new Dictionary<string, object?>(d, StringComparer.Ordinal); return true;
            default: dict = null!; return false;
        }
    }
}
