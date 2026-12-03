using Koan.Core.Capabilities;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Transactions;

namespace Koan.Data.Core;

/// <summary>
/// Adds cross-cutting behaviors on top of an underlying repository:
/// - Ensures identifiers for all upserts (single, many, batch)
/// - Auto-updates [Timestamp] fields on save operations
/// - Owns host-composed Entity Lifecycle around materialization, upsert, and removal
/// - Advertises query/write capabilities
/// - Bridges the structured query (<see cref="IQueryRepository{TEntity,TKey}"/>) and raw query
///   (<see cref="IRawQueryRepository{TEntity,TKey}"/>) surfaces of the inner adapter
/// - Forwards instruction execution when supported by the adapter
/// - Honours <b>managed fields</b> (DATA-0105 §3b) — the invisible framework-managed isolation discriminators a
///   cross-cutting module registers (e.g. Koan.Tenancy). The pipeline is the gateway for the repository path: it
///   stamps the managed value on writes (the inner adapter persists + verifies it), AND-folds a managed predicate
///   into reads, lowers key-ops to managed-scoped queries (IDOR), scopes RemoveAll/DeleteAll, and fails closed on
///   the paths the managed predicate cannot cover (raw / conditional-replace / a non-isolating adapter).
/// Provider/module decorators sit inside this pipeline. This is the one application-facing Data boundary,
/// so an inner cache hit or specialized provider path cannot bypass these semantics.
/// </summary>
internal sealed partial class EntityInterceptorPipeline<TEntity, TKey> :
    IDataRepository<TEntity, TKey>,
    IQueryRepository<TEntity, TKey>,
    IAggregateRepository<TEntity, TKey>,
    IBoundedQueryRepository<TEntity, TKey>,
    IRawQueryRepository<TEntity, TKey>,
    IDescribesCapabilities,
    IConditionalWriteRepository<TEntity, TKey>,
    IConditionalDeleteRepository<TEntity, TKey>,
    IInstructionExecutor<TEntity>,
    IAxisScopeDiagnostics,
    IDataOperationGate,
    IDataRouteBoundRepository,
    IRoutedRepository,
    IDataMutationOutcomes<TEntity, TKey>,
    IInsertOnlyRepository<TEntity, TKey>,
    IDataQueryBoundary<TEntity, TKey>,
    ITtlPurgeableRepository,
    Koan.Data.Abstractions.Analytics.IAnalyticsQueryComposer<TEntity>,
    Koan.Data.Abstractions.Analytics.IAnalyticsQueryExecutor<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string EnsureReadyOperation = "entity ensure ready";
    private const string SchemaInstructionOperation = "entity schema instruction";
    private const string SchemaInvestigateOperation = "entity schema investigation";

    private readonly IDataRepository<TEntity, TKey> _inner;
    private readonly StorageWritePlan _writePlan;
    private readonly StorageFieldTransformPlan _fieldTransforms;
    private readonly StorageFieldTransformPlan.Compiled _fieldTransform;
    private readonly bool _isEntityFamily;
    private readonly IStorageGuard[] _guards;
    private readonly IReadFilterContributor[] _readContributors;
    private readonly IReadFilterContributor[] _isolationContributors;
    private readonly IReadFilterContributor[] _nonIsolationContributors;
    private readonly IReadOnlyList<ManagedFieldDescriptor> _managed;
    private readonly string _idField;
    private readonly bool _scopeAdapterOk;
    private readonly string? _scopeAdapterError;
    private readonly FilterSupport _filterCaps;
    // The most identities one scoped read names in a single In: the store's declared set bound (DATA-0162), read once.
    private readonly Lazy<int> _identitySlice;
    private readonly bool _skipReadPushabilityCheck;
    private readonly OperationOverrideDescriptor? _deleteOverride;
    private readonly Filter? _notYetDeleted;
    private readonly EntityLifecyclePlan<TEntity>? _lifecycle;
    private readonly IConditionalDeleteRepository<TEntity, TKey>? _scopedDeletes;

    /// <summary>
    /// The Lifecycle this operation runs: none for an exact transfer's own reads and writes (DATA-0149), else the
    /// host-composed plan.
    /// </summary>
    private EntityLifecyclePlan<TEntity>? Lifecycle
        => _lifecycle is null || Transfers.TransferFidelityScope.IsExact ? null : _lifecycle;
    private readonly DataSubjectScope _scope;
    private readonly DataSourcePlan _sourcePlan;
    private readonly DataOperationHorizon? _operationHorizon;
    private readonly DataRouteBinding? _routeBinding;
    // Whether the route binding is still current: the authority's answer, asked without resolving the route again (D3b).
    private readonly Func<DataRouteBinding, bool>? _routeIsCurrent;
    // The source binding this facade belongs to: current while one of its operations runs (the D3b bridge).
    private readonly SourceBinding? _sourceBinding;
    // The host this pipeline serves: its clock is captured into each operation's context (a unit of work's own clock
    // wins inside one), and its services answer what an operation asks of the host. Null for a pipeline built alone.
    private readonly IServiceProvider? _services;
    private readonly TimeProvider? _clock;
    private readonly IEntityChangeSink[] _changeSinks;
    private readonly bool _isProviderGeneratedId;
    private readonly bool _streamsChanges;
    // DATA-0183 trap 5: whether the store assigns the identity on this route (a SQLite rowid, an identity column),
    // asked once of the raw repository: 0 unknown, 1 no, 2 yes. A bind refusal leaves it unknown.
    private readonly IStoreGeneratedIdentity? _identity;
    // The host's catalog holds child edges (a fact about two types); a pipeline built without a host has none. It is
    // asked on each use, since the catalog admits an Entity described after composition.
    private readonly Model.EntityCatalog? _catalog;
    private bool HasOnDeletePolicies => _catalog?.HasOnDeletePolicies(typeof(TEntity)) == true;
    private int _storeGeneratedId;
    private const int StoreGeneratedIdUnknown = 0;
    private const int StoreGeneratedIdNo = 1;
    private const int StoreGeneratedIdYes = 2;

    /// <summary>The Entity's storage policy on this pipeline's route (DATA-0183): the read-only chokepoint reads it.</summary>
    internal EffectiveStoragePolicy StoragePolicy { get; }

    public EntityInterceptorPipeline(
        IDataRepository<TEntity, TKey> inner,
        IStorageGuard[]? guards = null,
        IReadFilterContributor[]? readContributors = null,
        EntityLifecyclePlan<TEntity>? lifecycle = null,
        DataSubjectScope? scope = null,
        StorageFieldTransformPlan? fieldTransforms = null,
        DataSourcePlan? sourcePlan = null,
        DataOperationHorizon? operationHorizon = null,
        DataRouteBinding? routeBinding = null,
        Func<DataRouteBinding, bool>? routeIsCurrent = null,
        IEntityChangeSink[]? changeSinks = null,
        bool isProviderGeneratedId = false,
        EffectiveStoragePolicy? storagePolicy = null,
        IStoreGeneratedIdentity? identity = null,
        Model.EntityCatalog? catalog = null,
        SourceBinding? sourceBinding = null,
        IServiceProvider? services = null)
    {
        _inner = inner;
        _guards = guards ?? Array.Empty<IStorageGuard>();
        var innerCaps = DataCaps.Describe(inner, inner.GetType().Name);
        var excludeTtlReadFilter = inner is not IQueryRepository<TEntity, TKey> && innerCaps.Has(DataCaps.Retention.TtlIndex);
        var applicableContributors = (readContributors ?? Array.Empty<IReadFilterContributor>())
            .Where(c => c.AppliesTo(typeof(TEntity)) && !(excludeTtlReadFilter && c is TtlReadFilterContributor))
            .ToArray();
        _readContributors = applicableContributors;
        _isolationContributors = applicableContributors.Where(static c => c.IsIsolationScope).ToArray();
        _nonIsolationContributors = applicableContributors.Where(static c => !c.IsIsolationScope).ToArray();
        _writePlan = StorageWritePlan.For(typeof(TEntity));
        _fieldTransforms = fieldTransforms ?? new StorageFieldTransformPlan([]);
        _fieldTransform = _fieldTransforms.For(typeof(TEntity));
        _isEntityFamily = EntityTypeCatalog.HasVariants(typeof(TEntity));
        _managed = ManagedFieldRegistry.ForType(typeof(TEntity));
        _scope = scope ?? DataSubjectScope.Empty;
        _sourcePlan = sourcePlan ?? DataSourcePlan.Default;
        _operationHorizon = operationHorizon;
        _routeBinding = routeBinding;
        _routeIsCurrent = routeIsCurrent;
        _sourceBinding = sourceBinding;
        _services = services;
        _clock = services?.GetService(typeof(TimeProvider)) as TimeProvider;
        _changeSinks = changeSinks ?? Array.Empty<IEntityChangeSink>();
        _isProviderGeneratedId = isProviderGeneratedId;
        _identity = identity;
        _catalog = catalog;
        StoragePolicy = storagePolicy ?? EffectiveStoragePolicy.Resolve(typeof(TEntity), _sourcePlan);
        _streamsChanges = Model.EntityDescriptor.For<TEntity>().StreamsChanges;
        _idField = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Name;
        _identitySlice = new Lazy<int>(() => Math.Max(1,
            innerCaps.Detail<FilterSupport>(DataCaps.Query.Filter)?.MaximumSetMembers
            ?? int.MaxValue));
        // The adapter is inspected once iff this entity could ever be scoped: it has a managed descriptor (write-stamp
        // + equality read), any DataScopePlan dimension (Logical/Container/Physical), OR a NON-default isolation read-filter
        // contributor (a predicate axis). The built-in equality contributor alone is not a trigger — with no managed
        // descriptor it yields no filter, so a non-tenant app is a true no-op.
        var couldScope = _managed.Count > 0 || !_scope.IsEmpty || HasNonDefaultReadContributor();
        if (couldScope) (_scopeAdapterOk, _scopeAdapterError, _filterCaps, _scopedDeletes) = InspectScopeAdapter();
        else { _scopeAdapterOk = true; _filterCaps = innerCaps.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None; }
        // Hot-path ([koan-design-principles] §2/§4): the equality (tenancy) read-filter shape is static per (type,adapter)
        // — Eq over a fixed managed field — so its pushability is a CONSTANT, proven ONCE here.
        _skipReadPushabilityCheck = couldScope && _scopeAdapterOk
            && !HasNonDefaultReadContributor() && EqualityShapeIsPushable();
        // The delete operation-override (soft-delete) is a per-(type) constant — registered boot-time, AppliesTo is a
        // static predicate — so resolve it ONCE here (mirrors _managed), not per delete (no per-op registry lock).
        _deleteOverride = OperationOverrideRegistry.ForDelete(typeof(TEntity));
        _notYetDeleted = _deleteOverride is null ? null : NotYetOverridden(_deleteOverride);
        _lifecycle = lifecycle;
    }

    private bool HasNonDefaultReadContributor()
    {
        for (var i = 0; i < _isolationContributors.Length; i++)
            if (_isolationContributors[i] is not ManagedEqualityReadContributor) return true;
        return false;
    }

    // The built-in equality contributor only ever emits Filter.Eq(StorageName, value) for AutoReadFilter descriptors.
    // Pushability of an Eq depends only on (field, operator) — never the value — so it is a per-(type,adapter) constant
    // we can settle once at construction and skip on every subsequent read (fix for the per-read Split regression).
    private bool EqualityShapeIsPushable()
    {
        foreach (var d in _managed)
        {
            if (!d.AutoReadFilter) continue;
            var probe = Filter.Eq(d.StorageName, "_");   // the value is irrelevant to pushability
            if (FilterSplitter.Split(probe, _filterCaps, typeof(TEntity)).Residual is not null) return false;
        }
        foreach (var field in _scope.Fields)
        {
            var probe = Filter.On(
                FieldPath.Managed(field.StorageName, field.ClrType),
                FilterOperator.Eq,
                FilterValue.Of("_"));
            if (FilterSplitter.Split(probe, _filterCaps, typeof(TEntity)).Residual is not null) return false;
        }
        return true;
    }

    /// <summary>
    /// A store's unique-index violation, reported without saying which index refused the value (DATA-0150): under
    /// row-scoped tenancy the index that refused it would tell the caller whether another tenant holds it.
    /// </summary>
    private bool UniqueConflict(Exception error, out UniqueValueConflictException conflict)
        => UniqueValueConflicts.TryTranslate(error, typeof(TEntity), _inner.GetType().Name, _sourcePlan, out conflict);

    private bool HasLogicalManaged => _managed.Count > 0 || _scope.HasLogicalFields;

    // Inspect (do NOT throw at construction) whether the adapter can isolate a scoped entity.
    private (bool ok, string? error, FilterSupport caps, IConditionalDeleteRepository<TEntity, TKey>? scopedDeletes)
        InspectScopeAdapter()
    {
        var describe = DataCaps.Describe(_inner, _inner.GetType().Name);
        var caps = describe.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        // DATA-0156: an adapter that deletes by identity under a stored-row guard carries the read scope into the delete
        // itself. One that does not keeps the pipeline's check-then-delete, and the diagnostics say so.
        var scopedDeletes = describe.Has(DataCaps.Write.ConditionalDelete)
            ? _inner as IConditionalDeleteRepository<TEntity, TKey>
            : null;
        foreach (var d in _managed)
        {
            if (d.RequiredCapability is { } req && !describe.Has(req))
                return (false,
                    $"Entity '{typeof(TEntity).Name}' is in an active managed scope requiring isolation capability '{req.Id}', " +
                    $"but the adapter '{_inner.GetType().Name}' does not announce it. Route it to an isolating adapter, or exempt the entity.",
                    caps, null);
        }
        foreach (var c in _readContributors)
        {
            if (c.RequiredCapability is { } req && !describe.Has(req))
                return (false,
                    $"Entity '{typeof(TEntity).Name}' is read-scoped by a contributor requiring isolation capability '{req.Id}', " +
                    $"but the adapter '{_inner.GetType().Name}' does not announce it. Route it to an isolating adapter, or exempt the entity.",
                    caps, null);
        }
        if (_scope.HasLogicalFields && !describe.Has(DataCaps.Isolation.RowScoped))
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires shared-row isolation, but the adapter " +
                $"'{_inner.GetType().Name}' does not announce '{DataCaps.Isolation.RowScoped.Id}'. " +
                "Route it to an adapter that supports shared-row isolation, or mark a genuine control-plane entity [HostScoped].",
                caps, null);
        if (!_scope.ContainerDimensions.IsEmpty && !describe.Has(DataCaps.Isolation.ContainerScoped))
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires container-scoped isolation, but the adapter " +
                $"'{_inner.GetType().Name}' does not announce '{DataCaps.Isolation.ContainerScoped.Id}'. " +
                "Route it to an adapter that supports container-scoped isolation.",
                caps, null);
        if (!_scope.PhysicalDimensions.IsEmpty && !describe.Has(DataCaps.Isolation.DatabaseScoped))
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires database-scoped isolation, but the adapter " +
                $"'{_inner.GetType().Name}' does not announce '{DataCaps.Isolation.DatabaseScoped.Id}'. " +
                "Route it to an adapter that supports database-scoped isolation.",
                caps, null);
        if ((HasLogicalManaged || HasNonDefaultReadContributor()) && _inner is not IQueryRepository<TEntity, TKey>)
            return (false,
                $"Entity '{typeof(TEntity).Name}' is in an active managed scope, but the adapter '{_inner.GetType().Name}' does not " +
                "implement IQueryRepository. Managed isolation lowers key operations to scoped queries, so it requires pushdown query support.",
                caps, null);
        return (true, null, caps, scopedDeletes);
    }

    /// <summary>Fail-closed for a scoped WRITE: the adapter must satisfy the static isolation contract (capability + query).</summary>
    private void RequireScopeStatic()
    {
        if (!_scopeAdapterOk) throw new InvalidOperationException(_scopeAdapterError);
    }

    /// <summary>
    /// Fail-closed for a scoped READ: the static contract PLUS the folded predicate must be <b>fully pushable</b> by the
    /// adapter (DATA-0106 §4b). An isolation filter MUST be enforced at the store — a residual would fetch cross-scope
    /// rows into process memory and skew Count, which is itself a leak. Bias-to-strict: a contributor that yields a
    /// filter the adapter cannot push fails closed even if it declared no capability (a null capability is no free pass).
    /// </summary>
    private void RequireScopeForRead(Filter folded)
    {
        RequireScopeStatic();
        if (_skipReadPushabilityCheck) return;   // equality-only shape: pushability proven once at construction
        var split = FilterSplitter.Split(folded, _filterCaps, typeof(TEntity));
        if (split.Residual is not null)
            throw new InvalidOperationException(
                $"Entity '{typeof(TEntity).Name}' is read-scoped by a predicate the adapter '{_inner.GetType().Name}' cannot fully " +
                "push down. An isolation filter must be enforced at the store, never evaluated in memory (a residual would fetch " +
                "cross-scope rows and skew Count). Route it to an adapter that pushes the predicate, or narrow the axis to a pushable shape.");
    }

    // --- managed-field helpers (no-op fast paths when nothing is registered / nothing is in scope) ---

    /// <summary>The managed values to stamp on the current write, or <c>null</c> when none is in scope (off / host).</summary>
    private IReadOnlyDictionary<string, object?>? CurrentManagedValues(DataOperationContext scope)
    {
        if (!HasLogicalManaged) return null;
        Dictionary<string, object?>? values = null;
        foreach (var d in _managed)
        {
            var v = d.ValueProvider();
            if (v is null) continue;                 // off / host scope ⇒ this field is not stamped
            (values ??= new(StringComparer.Ordinal))[d.StorageName] = v;
        }
        if (scope.Values is { } logical)
        {
            values ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var value in logical) values[value.Key] = value.Value;
        }
        if (values is not null) RequireScopeStatic();   // an active scope on a non-isolating adapter fails closed
        return values;
    }

    /// <summary>
    /// The AND-fold of every registered read-filter contributor's predicate isolating reads to the current ambient
    /// scope, or <c>null</c> when none constrains it (off / host / no axis) — DATA-0106 §2. Equality (tenancy) flows
    /// through the built-in <see cref="ManagedEqualityReadContributor"/>; a predicate axis (moderation) contributes its
    /// own. The tri-state is byte-identical to the former bespoke <c>ManagedReadFilter</c>: zero survivors ⇒ null (the
    /// unfiltered fast path); one ⇒ that filter; many ⇒ <c>Filter.All(survivors)</c> — no 1-element AllOf, no null operand.
    /// </summary>
    private Filter? ReadScopeFilter(DataOperationContext scope)
    {
        var isolation = FoldIsolationScope(scope);
        if (isolation is not null) RequireScopeForRead(isolation); // active isolation scope on a non-isolating / non-pushing adapter fails closed
        return Filter.And(isolation, FoldNonIsolationScope());
    }

    /// <summary>The AND-fold of every isolation read-filter contributor's predicate in the current ambient.</summary>
    private Filter? FoldIsolationScope(DataOperationContext scope)
    {
        var contributed = ReadScopeFold.Fold(_isolationContributors, typeof(TEntity));
        var scoped = scope.ReadFilter;
        if (contributed is null) return scoped;
        if (scoped is null) return contributed;
        return Filter.All(contributed, scoped);
    }

    private Filter? FoldNonIsolationScope()
        => _nonIsolationContributors.Length == 0
            ? null
            : ReadScopeFold.Fold(_nonIsolationContributors, typeof(TEntity));

    /// <summary>The AND-fold of every contributor's predicate in the current ambient, or <c>null</c> when nothing
    /// scopes now — WITHOUT the fail-closed throw (shared by <see cref="ReadScopeFilter"/> and the §9 diagnostics).</summary>
    private Filter? FoldReadScope(DataOperationContext scope)
        => Filter.And(FoldIsolationScope(scope), FoldNonIsolationScope());

    // --- IAxisScopeDiagnostics (ARCH-0101 §8/§9): the non-throwing read-scope inspection DataAxis.Explain + the boot
    // pre-flight read. The pipeline is the ONE authority — it already computed _scopeAdapterOk / _filterCaps at construction. ---
    string IAxisScopeDiagnostics.AdapterName => _inner.GetType().Name;
    bool IAxisScopeDiagnostics.CouldScope => _managed.Count > 0 || !_scope.IsEmpty || HasNonDefaultReadContributor();
    bool IAxisScopeDiagnostics.ScopeAdapterOk => _scopeAdapterOk;
    string? IAxisScopeDiagnostics.ScopeAdapterError => _scopeAdapterOk ? null : _scopeAdapterError;
    Filter? IAxisScopeDiagnostics.CurrentReadScope()
        => FoldIsolationScope(Capture("entity scope diagnostics"));
    bool IAxisScopeDiagnostics.IsFullyPushable(Filter folded)
        => _skipReadPushabilityCheck || FilterSplitter.Split(folded, _filterCaps, typeof(TEntity)).Residual is null;
    bool IAxisScopeDiagnostics.ScopedDeletesAtStore => _scopedDeletes is not null;

    bool IAxisScopeDiagnostics.IsProjectionIsolated()
    {
        if (!string.IsNullOrEmpty(EntityContext.Current?.Partition))
            return true;

        try
        {
            var binding = Capture("entity scope diagnostics");
            return !binding.IsEmpty || FoldIsolationScope(binding) is not null;
        }
        catch (ScopeRequiredException)
        {
            return true;
        }
    }

    /// <summary>
    /// Whether any registered isolation read-filter contributor constrains the current read of this type (ambient-active) — DATA-0106 §4.
    /// The raw-query and conditional-replace paths cannot carry the isolation predicate, so they fail closed when this is
    /// true. This trips for a PURE predicate axis (no managed field) too, which <c>CurrentManagedValues()</c> alone misses.
    /// </summary>
    private bool IsReadScoped(DataOperationContext scope)
    {
        if (scope.ReadFilter is not null) return true;
        for (var i = 0; i < _isolationContributors.Length; i++)
            if (_isolationContributors[i].ReadFilter(typeof(TEntity)) is not null) return true;
        return false;
    }

    private QueryDefinition ApplyManaged(QueryDefinition query, Filter managed)
        => query.Where(query.Filter is null ? managed : Filter.All(query.Filter, managed));

    /// <summary>The adapter's conditional delete when it can carry <paramref name="scope"/> into the delete statement
    /// (DATA-0156), else <c>null</c>: the delete is then checked first and executed by identity, which is not atomic.</summary>
    private IConditionalDeleteRepository<TEntity, TKey>? StoreScoped(Filter scope)
        => _scopedDeletes is not null && !Filter.HasCounterpart(scope) ? _scopedDeletes : null;

    private QueryDefinition ScopedById(TKey id, Filter managed)
        => QueryDefinition.All.Where(Filter.All(Filter.Eq(_idField, id), managed));

    private QueryDefinition ScopedByIds(IReadOnlyList<TKey> ids, Filter managed)
        => QueryDefinition.All.Where(Filter.All(Filter.In(_idField, ids.Cast<object?>().ToList()), managed));

    /// <summary>The rows among <paramref name="ids"/> that match <paramref name="scope"/>, read in slices no larger than
    /// the store binds in one statement, so a scoped key set of any size reads as the unscoped one does (DATA-0162).</summary>
    private async Task<IReadOnlyList<TEntity>> ScopedRows(IReadOnlyList<TKey> ids, Filter scope, CancellationToken ct)
    {
        var slice = _identitySlice.Value;
        if (ids.Count <= slice) return (await RequireQuery().Query(ScopedByIds(ids, scope), ct)).Items;
        var rows = new List<TEntity>(ids.Count);
        foreach (var part in ids.Chunk(slice))
            rows.AddRange((await RequireQuery().Query(ScopedByIds(part, scope), ct)).Items);
        return rows;
    }

    /// <summary>The requested identities the active read scope can see. Native deletes match on identity alone, so
    /// every keyed delete under a scope (DeleteMany, the batch) names only these rows — the single Delete's
    /// check-then-delete, lowered once for the set (DATA-0124).</summary>
    private async Task<IReadOnlyList<TKey>> VisibleIds(IReadOnlyList<TKey> ids, Filter managed, CancellationToken ct)
    {
        var rows = await ScopedRows(ids, managed, ct);
        return rows.Select(e => e.Id).ToList();
    }

    // The opaque raw SQL cannot carry the isolation predicate — neither the managed equality NOR a predicate axis's
    // (moderation) read-filter. So a raw read fails closed when EITHER an active managed write-scope OR any active
    // read-filter contributor constrains the type (DATA-0106 §4 — the trigger rides the contributor union, not just
    // _managed.Count; a pure predicate axis has no managed field and would otherwise slip through). RLS is the backstop.
    private void GuardRawAgainstActiveScope(DataOperationContext scope)
    {
        if (IsReadScoped(scope) || (HasLogicalManaged && CurrentManagedValues(scope) is not null))
            throw new NotSupportedException(
                $"Raw queries on scoped entity '{typeof(TEntity).Name}' are not isolated by the read-filter " +
                "predicate (the SQL is opaque). They are gated behind a store-level isolation backstop (e.g. RLS); with " +
                "none available the call fails closed under an active scope rather than read across scopes.");
    }

    private IQueryRepository<TEntity, TKey> RequireQuery()
        => _inner as IQueryRepository<TEntity, TKey>
           ?? throw new NotSupportedException(
               $"The adapter backing {typeof(TEntity).Name} does not implement IQueryRepository.");

    // ARCH-0084: forward the inner provider's unified capabilities (native IDescribesCapabilities,
    // else the legacy-marker bridge) — so the pipeline is correct regardless of how inner declares.
    public void Describe(ICapabilities caps)
        => DataCaps.Describe(_inner, _inner.GetType().Name).CopyInto(caps);

    public async Task EnsureReady(CancellationToken ct = default)
    {
        await using var operation = await Guard(
            DataOperationEffect.SchemaOrAdmin,
            EnsureReadyOperation,
            ct,
            ensureReadiness: false);
        await _inner.EnsureReady(ct);
    }

    void IDataOperationGate.Demand(DataOperationEffect effect, string operation)
    {
        _sourcePlan.Demand(effect, operation);
        if (effect == DataOperationEffect.Write) DemandWritable(operation);
    }

    void IDataOperationGate.Preflight(DataOperationEffect effect, string operation)
    {
        _sourcePlan.Demand(effect, operation);
        if (effect == DataOperationEffect.Write) DemandWritable(operation);
        var scope = Capture(operation);
        for (var i = 0; i < _guards.Length; i++) _guards[i].Guard(typeof(TEntity));
        if (!scope.ContainerParticles.IsEmpty || scope.PhysicalSource is not null)
            RequireScopeStatic();
        if (effect == DataOperationEffect.Read) _ = ReadScopeFilter(scope);
        else _ = CurrentManagedValues(scope);
    }

    void IDataOperationGate.DemandOverlayWritable(string operation)
    {
        // The Access ceiling keeps its own refusal, DataSourcePolicyException, raised by the write's Guard.
        if (StoragePolicy.ReadOnlyReason == StoragePolicyCodes.ReadOnlyAccess) return;
        DemandWritable(operation);
    }

    string IDataRouteBoundRepository.RouteNamespace =>
        _routeBinding?.Namespace ?? $"data-route:{_sourcePlan.RouteIdentity}:0";

    public DataRouteBinding? RouteBinding => _routeBinding;

    /// <summary>
    /// The one way this pipeline binds its scope: an operation's inputs, captured at its entry. The guard captures them for
    /// every guarded operation; a check that runs at its own entry (preflight, diagnostics, a purge, a refusal raised
    /// before the guard) captures its own.
    /// </summary>
    private DataOperationContext Capture(string operation, CancellationToken ct = default)
        => DataOperationContext.Capture(_scope, operation, schemaOnly: false, _sourceBinding?.Variants, _clock, ct);

    private GuardedOperationAwaitable Guard(
        DataOperationEffect effect,
        string operation,
        CancellationToken ct,
        bool ensureReadiness = true)
        => new(GuardCore(effect, operation, ct, ensureReadiness));

    private async Task<GuardedOperation> GuardCore(
        DataOperationEffect effect,
        string operation,
        CancellationToken ct,
        bool ensureReadiness)
    {
        // Source policy is the first semantic action. It runs before cancellation observation,
        // segmentation callbacks, cross-cutting guards, readiness, lifecycle, or provider work.
        _sourcePlan.Demand(effect, operation);
        // The Entity's read-only overlay (DATA-0183) is the second: every write member reaches this Guard before it
        // assigns an identity, stamps a field or applies a transform, so a refused write changes nothing.
        if (effect == DataOperationEffect.Write) DemandWritable(operation);
        AdmitToTransactionScope(effect, operation);
        ct.ThrowIfCancellationRequested();
        DataOperationLease? lease = null;
        try
        {
            if (_operationHorizon is not null && _routeBinding is not null)
                lease = await _operationHorizon.Enter(_routeBinding, effect, operation, ct);
            // The operation's inputs, captured once (data 3): everything below reads them, never the ambient. A
            // shared-row dimension is a column of one table, so a table is made, or its schema investigated (DATA-0183:
            // catalog metadata, never a row), with no tenant in scope. Container and Physical dimensions select distinct
            // tables or sources and still require an active scope.
            var scope = DataOperationContext.Capture(
                _scope,
                operation,
                schemaOnly: operation is EnsureReadyOperation or SchemaInvestigateOperation,
                _sourceBinding?.Variants,
                _clock,
                ct);
            if (!scope.ContainerParticles.IsEmpty || scope.PhysicalSource is not null)
                RequireScopeStatic();
            // Generic fail-closed pre-op checks at the chokepoint, BEFORE touching the store (DATA-0105 §0).
            // Cross-cutting modules register guards (Koan.Tenancy registers the tenant gate, ARCH-0095 P1); the
            // data core never names them. No registered guard ⇒ empty loop ⇒ no-op.
            for (var i = 0; i < _guards.Length; i++) _guards[i].Guard(typeof(TEntity));
            // The legacy EnsureReady contract can provision. Only the unrestricted source cell may enter it;
            // constrained sources rely on adapter-earned non-creating reachability and shape validation.
            if (ensureReadiness && _sourcePlan.UsesLegacyProvisioningReadiness)
                await _inner.EnsureReady(ct);
            // DATA-0183 trap 5: a store-generated key (a rowid, an identity column) is exempt from the Id validation
            // rules exactly as an explicit map's generated key is. Asked once; a bind refusal propagates uncached.
            if (effect == DataOperationEffect.Write && !_isProviderGeneratedId && _identity is not null &&
                Volatile.Read(ref _storeGeneratedId) == StoreGeneratedIdUnknown)
            {
                var generated = await _identity.IdentityIsStoreGenerated(ct);
                Volatile.Write(ref _storeGeneratedId, generated ? StoreGeneratedIdYes : StoreGeneratedIdNo);
            }
            return new GuardedOperation(scope, lease);
        }
        catch
        {
            if (lease is not null) await lease.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The read-only chokepoint (DATA-0183 rule 3): refuses <paramref name="operation"/> when the Entity's storage policy
    /// is read-only on this route. Pure and idempotent. <c>Access=ReadOnly</c> refuses earlier, through the source
    /// ceiling's <see cref="DataSourcePolicyException"/>.
    /// </summary>
    private void DemandWritable(string operation)
    {
        var policy = StoragePolicy;
        if (!policy.ReadOnly) return;
        var entity = typeof(TEntity).Name;
        throw new StorageReadOnlyException(
            entity,
            policy.Source,
            operation,
            policy.ReadOnlyReason,
            policy.RefusalReason(entity),
            policy.RefusalCorrection(entity));
    }

    /// <summary>
    /// NK-043/NK-044: Data defers single and bulk Save/Remove inside <c>EntityContext.Transaction</c>, so a write that
    /// reaches the pipeline there is one that cannot be deferred (DeleteAll, RemoveAll, Patch, Batch, instructions,
    /// transfers, a lifecycle- or extension-issued write). It would be durable before Commit and survive Rollback, so it
    /// refuses before any write instead. Schema provisioning carries no rows and stays available. A held scope has no such
    /// write: its native transaction takes every write of its route, and it admits or refuses the rest (DATA-0166).
    /// </summary>
    private void AdmitToTransactionScope(DataOperationEffect effect, string operation)
    {
        if (EntityContext.Current?.TransactionCoordinator is not { } coordinator) return;
        var carriesNoRows = effect == DataOperationEffect.Read || operation is EnsureReadyOperation or SchemaInstructionOperation or SchemaInvestigateOperation;
        if (coordinator is TransactionCoordinator { IsHeld: true } held)
        {
            held.AdmitToHold(_routeBinding, writes: !carriesNoRows, operation, typeof(TEntity).Name);
            return;
        }
        if (carriesNoRows) return;
        throw new NotSupportedException(
            $"'{operation}' on '{typeof(TEntity).Name}' cannot be deferred by the ambient EntityContext.Transaction " +
            $"('{coordinator.Name}'): it would run now and survive Rollback. Use Save/Remove (single or collection), " +
            "which defer until Commit, or run this operation outside the transaction.");
    }

    private sealed class GuardedOperation(
        DataOperationContext scope,
        DataOperationLease? lease) : IAsyncDisposable
    {
        private CurrentDataOperation.Scope _current;

        public DataOperationContext Scope { get; } = scope;

        // Runs in the caller's frame (the awaiter's GetResult), so the context it makes current flows through the rest
        // of the operation and is restored by the operation's own dispose.
        internal GuardedOperation Activate()
        {
            lease?.Activate();
            _current = CurrentDataOperation.Enter(Scope);
            return this;
        }

        public ValueTask DisposeAsync()
        {
            var current = _current;
            _current = default;
            current.Dispose();
            return lease?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }

    private readonly struct GuardedOperationAwaitable(Task<GuardedOperation> operation)
    {
        public Awaiter GetAwaiter() => new(operation.GetAwaiter());

        internal readonly struct Awaiter(
            System.Runtime.CompilerServices.TaskAwaiter<GuardedOperation> inner) :
            System.Runtime.CompilerServices.ICriticalNotifyCompletion
        {
            public bool IsCompleted => inner.IsCompleted;

            public GuardedOperation GetResult()
            {
                var operation = inner.GetResult();
                try
                {
                    return operation.Activate();
                }
                catch
                {
                    operation.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    throw;
                }
            }

            public void OnCompleted(Action continuation) => inner.OnCompleted(continuation);

            public void UnsafeOnCompleted(Action continuation) => inner.UnsafeOnCompleted(continuation);
        }
    }
}
