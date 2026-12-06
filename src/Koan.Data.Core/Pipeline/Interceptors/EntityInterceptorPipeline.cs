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
using Koan.Data.Core.Stores;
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
    IHasDataCapabilities,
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

    // The one way the pipeline reaches its store (D5b): every store call goes through this path, told its operation.
    private readonly IStorePath<TEntity, TKey> _path;
    internal bool UsesPrimitiveStore => _path.Capabilities.Primitive;
    private readonly StorageWritePlan _writePlan;
    private readonly StorageFieldTransformPlan _fieldTransforms;
    private readonly StorageFieldTransformPlan.Compiled _fieldTransform;
    private readonly bool _isEntityFamily;
    private readonly IReadFilterContributor[] _readContributors;
    private readonly IReadFilterContributor[] _isolationContributors;
    private readonly IReadFilterContributor[] _nonIsolationContributors;
    private readonly IReadOnlyList<ManagedFieldDescriptor> _managed;
    private readonly string _idField;
    private readonly Model.EntityDescriptor _descriptor;
    private readonly bool _scopeAdapterOk;
    private readonly string? _scopeAdapterError;
    private readonly FilterSupport _filterCaps;
    // The most identities one scoped read names in a single In: the store's declared set bound (DATA-0162), read once.
    private readonly Lazy<int> _identitySlice;
    private readonly bool _skipReadPushabilityCheck;
    private readonly OperationOverrideDescriptor? _deleteOverride;
    private readonly Filter? _notYetDeleted;
    private readonly EntityLifecyclePlan<TEntity>? _lifecycle;
    private readonly bool _scopedDeletes;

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
        IDataRepository<TEntity, TKey>? inner,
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
        IServiceProvider? services = null,
        IStorePath<TEntity, TKey>? path = null)
    {
        // The host hands the path it built and decorated; a pipeline built alone reaches its repository directly.
        _path = path ?? new LegacyPath<TEntity, TKey>(inner ?? throw new ArgumentNullException(nameof(inner)));
        var bound = _path.Capabilities.Bound;
        var excludeTtlReadFilter = !bound.Query && bound.NativeExpiry;
        var applicableContributors = (readContributors ?? Array.Empty<IReadFilterContributor>())
            .Where(c => c.AppliesTo(typeof(TEntity)) && !(excludeTtlReadFilter && c is TtlReadFilterContributor))
            .ToArray();
        _readContributors = applicableContributors;
        _isolationContributors = applicableContributors.Where(static c => c.IsIsolationScope).ToArray();
        _nonIsolationContributors = applicableContributors.Where(static c => !c.IsIsolationScope).ToArray();
        _writePlan = StorageWritePlan.For(typeof(TEntity), services);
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
        _identity = identity ?? _path.Capabilities.Identity;
        _catalog = catalog;
        StoragePolicy = storagePolicy ?? EffectiveStoragePolicy.Resolve(typeof(TEntity), _sourcePlan);
        _streamsChanges = Model.EntityDescriptor.For<TEntity>().StreamsChanges;
        _descriptor = Model.EntityDescriptor.For(typeof(TEntity));
        _idField = _descriptor.Identity.Name;
        _identitySlice = new Lazy<int>(() => Math.Max(1,
            bound.FilterSupport.MaximumSetMembers
            ?? int.MaxValue));
        // The adapter is inspected once iff this entity could ever be scoped: it has a managed descriptor (write-stamp
        // + equality read), any DataScopePlan dimension (Logical/Container/Physical), OR a NON-default isolation read-filter
        // contributor (a predicate axis). The built-in equality contributor alone is not a trigger — with no managed
        // descriptor it yields no filter, so a non-tenant app is a true no-op.
        var couldScope = _managed.Count > 0 || !_scope.IsEmpty || HasIsolationContributor;
        if (couldScope) (_scopeAdapterOk, _scopeAdapterError, _filterCaps, _scopedDeletes) = InspectScopeAdapter();
        else { _scopeAdapterOk = true; _filterCaps = bound.FilterSupport; }
        // Hot-path ([koan-design-principles] §2/§4): the equality (tenancy) read-filter shape is static per (type,adapter)
        // — Eq over a fixed managed field — so its pushability is a CONSTANT, proven ONCE here.
        _skipReadPushabilityCheck = couldScope && _scopeAdapterOk
            && !HasIsolationContributor && EqualityShapeIsPushable();
        // The delete operation-override (soft-delete) is a per-(type) constant — registered boot-time, AppliesTo is a
        // static predicate — so resolve it ONCE here (mirrors _managed), not per delete (no per-op registry lock).
        _deleteOverride = OperationOverrideRegistry.ForDelete(typeof(TEntity));
        _notYetDeleted = _deleteOverride is null ? null : NotYetOverridden(_deleteOverride);
        _lifecycle = lifecycle;
    }

    private bool HasIsolationContributor => _isolationContributors.Length > 0;

    // A bound Logical scope value only ever emits an Eq over its managed field.
    // Pushability of an Eq depends only on (field, operator) — never the value — so it is a per-(type,adapter) constant
    // we can settle once at construction and skip on every subsequent read (fix for the per-read Split regression).
    private bool EqualityShapeIsPushable()
    {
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
        => UniqueValueConflicts.TryTranslate(error, typeof(TEntity), _path.Capabilities.Name, _sourcePlan, out conflict);

    private bool HasLogicalManaged => _managed.Count > 0 || _scope.HasLogicalFields;

    // Inspect (do NOT throw at construction) whether the adapter can isolate a scoped entity.
    private (bool ok, string? error, FilterSupport caps, bool scopedDeletes)
        InspectScopeAdapter()
    {
        var bound = _path.Capabilities.Bound;
        var caps = bound.FilterSupport;
        // DATA-0156: an adapter that deletes by identity under a stored-row guard carries the read scope into the delete
        // itself. One that does not keeps the pipeline's check-then-delete, and the diagnostics say so.
        var scopedDeletes = bound.ConditionalDelete;
        foreach (var d in _managed)
        {
            if (!bound.SupportsIsolation(d.RequiredIsolation))
                return (false,
                    $"Entity '{typeof(TEntity).Name}' is in an active managed scope requiring isolation capability '{DataCapabilityIds.FormatIsolation(d.RequiredIsolation)}', " +
                    $"but the adapter '{_path.Capabilities.Name}' does not announce it. Route it to an isolating adapter, or exempt the entity.",
                    caps, false);
        }
        foreach (var c in _readContributors)
        {
            if (!bound.SupportsIsolation(c.RequiredIsolation))
                return (false,
                    $"Entity '{typeof(TEntity).Name}' is read-scoped by a contributor requiring isolation capability '{DataCapabilityIds.FormatIsolation(c.RequiredIsolation)}', " +
                    $"but the adapter '{_path.Capabilities.Name}' does not announce it. Route it to an isolating adapter, or exempt the entity.",
                    caps, false);
        }
        if (_scope.HasLogicalFields && !bound.RowScoped)
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires shared-row isolation, but the adapter " +
                $"'{_path.Capabilities.Name}' does not announce '{DataCapabilityIds.IsolationRowScoped}'. " +
                "Route it to an adapter that supports shared-row isolation, or mark a genuine control-plane entity [HostScoped].",
                caps, false);
        if (!_scope.ContainerDimensions.IsEmpty && !bound.ContainerScoped)
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires container-scoped isolation, but the adapter " +
                $"'{_path.Capabilities.Name}' does not announce '{DataCapabilityIds.IsolationContainerScoped}'. " +
                "Route it to an adapter that supports container-scoped isolation.",
                caps, false);
        if (!_scope.PhysicalDimensions.IsEmpty && !bound.DatabaseScoped)
            return (false,
                $"Entity '{typeof(TEntity).Name}' requires database-scoped isolation, but the adapter " +
                $"'{_path.Capabilities.Name}' does not announce '{DataCapabilityIds.IsolationDatabaseScoped}'. " +
                "Route it to an adapter that supports database-scoped isolation.",
                caps, false);
        if ((HasLogicalManaged || HasIsolationContributor) && !bound.Query)
            return (false,
                $"Entity '{typeof(TEntity).Name}' is in an active managed scope, but the adapter '{_path.Capabilities.Name}' does not " +
                "implement IQueryRepository. Managed isolation lowers key operations to scoped queries, so it requires pushdown query support.",
                caps, false);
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
                $"Entity '{typeof(TEntity).Name}' is read-scoped by a predicate the adapter '{_path.Capabilities.Name}' cannot fully " +
                "push down. An isolation filter must be enforced at the store, never evaluated in memory (a residual would fetch " +
                "cross-scope rows and skew Count). Route it to an adapter that pushes the predicate, or narrow the axis to a pushable shape.");
    }

    // --- managed-field helpers (no-op fast paths when nothing is registered / nothing is in scope) ---

    /// <summary>The Logical scope values the operation bound, to stamp on its write, or <c>null</c> when none is in scope
    /// (off / host). An operation-sourced field (soft delete's) is stamped by its operation, never here.</summary>
    private IReadOnlyDictionary<string, object?>? CurrentManagedValues(DataOperationContext scope)
    {
        if (!HasLogicalManaged || scope.Bound.Values is not { } values) return null;
        RequireScopeStatic();   // an active scope on a non-isolating adapter fails closed
        return values;
    }

    /// <summary>
    /// The AND-fold of every registered read-filter contributor's predicate isolating reads to the current ambient
    /// scope, or <c>null</c> when none constrains it (off / host / no axis) — DATA-0106 §2. Equality (tenancy) is the
    /// bound Logical values' filter; a predicate axis (moderation) contributes its own, from the operation's
    /// <see cref="ReadScopeInput"/>. The tri-state is byte-identical to the former bespoke <c>ManagedReadFilter</c>: zero survivors ⇒ null (the
    /// unfiltered fast path); one ⇒ that filter; many ⇒ <c>Filter.All(survivors)</c> — no 1-element AllOf, no null operand.
    /// </summary>
    private Filter? ReadScopeFilter(DataOperationContext scope)
    {
        var isolation = FoldIsolationScope(scope);
        if (isolation is not null) RequireScopeForRead(isolation); // active isolation scope on a non-isolating / non-pushing adapter fails closed
        return Filter.And(isolation, FoldNonIsolationScope(scope));
    }

    /// <summary>The AND-fold of every isolation read-filter contributor's predicate in the current ambient.</summary>
    private Filter? FoldIsolationScope(DataOperationContext scope)
    {
        var contributed = _isolationContributors.Length == 0
            ? null
            : ReadScopeFold.Fold(_isolationContributors, scope.ReadScope(_descriptor));
        var scoped = scope.Bound.ReadFilter;
        if (contributed is null) return scoped;
        if (scoped is null) return contributed;
        return Filter.All(contributed, scoped);
    }

    private Filter? FoldNonIsolationScope(DataOperationContext scope)
        => _nonIsolationContributors.Length == 0
            ? null
            : ReadScopeFold.Fold(_nonIsolationContributors, scope.ReadScope(_descriptor));

    /// <summary>The AND-fold of every contributor's predicate in the current ambient, or <c>null</c> when nothing
    /// scopes now — WITHOUT the fail-closed throw (shared by <see cref="ReadScopeFilter"/> and the §9 diagnostics).</summary>
    private Filter? FoldReadScope(DataOperationContext scope)
        => Filter.And(FoldIsolationScope(scope), FoldNonIsolationScope(scope));

    // --- IAxisScopeDiagnostics (ARCH-0101 §8/§9): the non-throwing read-scope inspection DataAxis.Explain + the boot
    // pre-flight read. The pipeline is the ONE authority — it already computed _scopeAdapterOk / _filterCaps at construction. ---
    string IAxisScopeDiagnostics.AdapterName => _path.Capabilities.Name;
    bool IAxisScopeDiagnostics.CouldScope => _managed.Count > 0 || !_scope.IsEmpty || HasIsolationContributor;
    bool IAxisScopeDiagnostics.ScopeAdapterOk => _scopeAdapterOk;
    string? IAxisScopeDiagnostics.ScopeAdapterError => _scopeAdapterOk ? null : _scopeAdapterError;
    Filter? IAxisScopeDiagnostics.CurrentReadScope()
        => FoldIsolationScope(Capture("entity scope diagnostics"));
    bool IAxisScopeDiagnostics.IsFullyPushable(Filter folded)
        => _skipReadPushabilityCheck || FilterSplitter.Split(folded, _filterCaps, typeof(TEntity)).Residual is null;
    bool IAxisScopeDiagnostics.ScopedDeletesAtStore => _scopedDeletes;

    bool IAxisScopeDiagnostics.IsProjectionIsolated()
    {
        if (!string.IsNullOrEmpty(EntityContext.Current?.Partition))
            return true;

        try
        {
            var binding = Capture("entity scope diagnostics");
            return !binding.Bound.IsEmpty || FoldIsolationScope(binding) is not null;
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
        if (scope.Bound.ReadFilter is not null) return true;
        if (_isolationContributors.Length == 0) return false;
        var input = scope.ReadScope(_descriptor);
        for (var i = 0; i < _isolationContributors.Length; i++)
            if (_isolationContributors[i].ReadFilter(input) is not null) return true;
        return false;
    }

    private QueryDefinition ApplyManaged(QueryDefinition query, Filter managed)
        => query.Where(query.Filter is null ? managed : Filter.All(query.Filter, managed));

    /// <summary>The adapter's conditional delete when it can carry <paramref name="scope"/> into the delete statement
    /// (DATA-0156), else <c>null</c>: the delete is then checked first and executed by identity, which is not atomic.</summary>
    private bool StoreScoped(Filter scope) => _scopedDeletes && !Filter.HasCounterpart(scope);

    private QueryDefinition ScopedById(TKey id, Filter managed)
        => QueryDefinition.All.Where(Filter.All(Filter.Eq(_idField, id), managed));

    private QueryDefinition ScopedByIds(IReadOnlyList<TKey> ids, Filter managed)
        => QueryDefinition.All.Where(Filter.All(Filter.In(_idField, ids.Cast<object?>().ToList()), managed));

    /// <summary>The rows among <paramref name="ids"/> that match <paramref name="scope"/>, read in slices no larger than
    /// the store binds in one statement, so a scoped key set of any size reads as the unscoped one does (DATA-0162).</summary>
    private async Task<IReadOnlyList<TEntity>> ScopedRows(
        IReadOnlyList<TKey> ids,
        Filter scope,
        DataOperationContext operation,
        CancellationToken ct)
    {
        var slice = _identitySlice.Value;
        if (ids.Count <= slice) return (await _path.Query(operation, ScopedByIds(ids, scope), ct)).Items;
        var rows = new List<TEntity>(ids.Count);
        foreach (var part in ids.Chunk(slice))
            rows.AddRange((await _path.Query(operation, ScopedByIds(part, scope), ct)).Items);
        return rows;
    }

    /// <summary>The requested identities the active read scope can see. Native deletes match on identity alone, so
    /// every keyed delete under a scope (DeleteMany, the batch) names only these rows — the single Delete's
    /// check-then-delete, lowered once for the set (DATA-0124).</summary>
    private async Task<IReadOnlyList<TKey>> VisibleIds(
        IReadOnlyList<TKey> ids,
        Filter managed,
        DataOperationContext operation,
        CancellationToken ct)
    {
        var rows = await ScopedRows(ids, managed, operation, ct);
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

    private void RequireQuery()
    {
        if (!_path.Capabilities.Query) throw LegacyPath<TEntity, TKey>.QueryUnsupported();
    }

    public DataCapabilities Capabilities => _path.Capabilities.Bound;

    public bool SupportsQuery => _path.Capabilities.Bound.Query;
    public FilterSupport FilterSupport => _path.Capabilities.Bound.FilterSupport;
    public FilterExecutionProfile FilterExecution => _path.Capabilities.Bound.FilterExecution;
    public bool SupportsBoundedPaging => _path.Capabilities.Bound.BoundedPaging;
    public bool SupportsFastCount => _path.Capabilities.Bound.FastCount;
    public bool SupportsOptimizedCount => _path.Capabilities.Bound.OptimizedCount;
    public bool SupportsProjection => _path.Capabilities.Bound.Projection;
    public bool SupportsConditionalReplace => _path.Capabilities.Bound.ConditionalReplace;
    public bool SupportsConditionalDelete => _path.Capabilities.Bound.ConditionalDelete;
    public bool SupportsInsertOnly => _path.Capabilities.Bound.InsertOnly;
    public bool SupportsLexical => _path.Capabilities.Bound.Lexical;

    public async Task EnsureReady(CancellationToken ct = default)
    {
        await using var operation = await Guard(
            DataOperationEffect.SchemaOrAdmin,
            EnsureReadyOperation,
            ct,
            ensureReadiness: false);
        await _path.EnsureReady(operation.Scope, ct);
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
        if (!scope.Bound.ContainerParticles.IsEmpty || scope.Bound.PhysicalSource is not null)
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
            if (!scope.Bound.ContainerParticles.IsEmpty || scope.Bound.PhysicalSource is not null)
                RequireScopeStatic();
            // On the primitive path the pipeline reads the binding/source node readiness status;
            // legacy stores keep EnsureReady inside the bridge on unrestricted sources only.
            if (ensureReadiness && (_path.Capabilities.Primitive || _sourcePlan.UsesLegacyProvisioningReadiness))
                await _path.EnsureReady(scope, ct);
            // DATA-0183 trap 5: a store-generated key (a rowid, an identity column) is exempt from the Id validation
            // rules exactly as an explicit map's generated key is. Asked once; a bind refusal propagates uncached.
            if (effect == DataOperationEffect.Write && !_isProviderGeneratedId && _identity is not null &&
                Volatile.Read(ref _storeGeneratedId) == StoreGeneratedIdUnknown)
            {
                using var _ = _path.Enter(scope);
                var generated = await _path.IdentityIsStoreGenerated(scope, ct);
                Volatile.Write(ref _storeGeneratedId, generated ? StoreGeneratedIdYes : StoreGeneratedIdNo);
            }
            return new GuardedOperation(_path, scope, lease);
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
        IStorePath<TEntity, TKey> path,
        DataOperationContext scope,
        DataOperationLease? lease) : IAsyncDisposable
    {
        private IDisposable? _current;

        public DataOperationContext Scope { get; } = scope;

        // Runs in the caller's frame (the awaiter's GetResult), so the context it makes current flows through the rest
        // of the operation and is restored by the operation's own dispose.
        internal GuardedOperation Activate()
        {
            lease?.Activate();
            _current = path.Enter(Scope);
            return this;
        }

        public ValueTask DisposeAsync()
        {
            var current = _current;
            _current = null;
            current?.Dispose();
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
