using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Configuration;
using Koan.Data.Core.Direct;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Options;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Infrastructure;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Shared relational repository base covering CRUD, bounded/raw/LINQ queries, conditional writes/deletes,
/// atomic/savepoint batches, schema readiness, instruction execution, and analytics query composition.
/// </summary>
public abstract partial class RelationalRepositoryBase<TEntity, TKey> :
    IDataRepository<TEntity, TKey>,
    IQueryRepository<TEntity, TKey>,
    IRawQueryRepository<TEntity, TKey>,
    IBoundedQueryRepository<TEntity, TKey>,
    IConditionalWriteRepository<TEntity, TKey>,
    IConditionalDeleteRepository<TEntity, TKey>,
    IInsertOnlyRepository<TEntity, TKey>,
    IInstructionExecutor<TEntity>,
    IDataRepositoryTraits,
    IAnalyticsQueryComposer<TEntity>,
    ILexicalSearchRepository<TEntity, TKey>,
    IAggregateRepository<TEntity, TKey>,
    IStoreGeneratedIdentity
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    // The schema a table without a namespace is read under when the policy names none (the orchestrator's default).
    private const string DefaultCatalogSchema = "dbo";

    private readonly RelationalPlanCache<RelationalEntityPlan<TEntity, TKey>> _plans;
    private readonly RelationalLayoutDecision _layout;
    private readonly bool _ignoreAmbientPartition;
    private readonly SemaphoreSlim _bindGate = new(1, 1);
    private volatile RelationalEntityPlan<TEntity, TKey>? _columnsPlan;   // set once; never replaced

    protected RelationalRepositoryBase(
        IServiceProvider services,
        DataSourcePlan sourcePlan,
        RelationalSchemaPolicy schemaPolicy,
        int? planCacheCapacity = null)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        SourcePlan = sourcePlan ?? throw new ArgumentNullException(nameof(sourcePlan));
        ArgumentNullException.ThrowIfNull(schemaPolicy);

        Readiness = services.GetRequiredService<DataSourceNodes>();
        Schema = services.GetRequiredService<IRelationalSchemaOrchestrator>();
        Scope = services.GetRequiredService<DataScopePlan>();
        DeclaredMapping = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(sourcePlan.Source);
        _layout = RelationalLayoutDecision.Decide(typeof(TEntity), sourcePlan, DeclaredMapping);
        _ignoreAmbientPartition = global::Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Policy.IgnoreAmbientPartition;
        EffectiveLayout = _layout.Layout;
        // Ownership reaches the orchestrator through the base policy every adapter already passes (DATA-0183).
        SchemaPolicy = schemaPolicy with
        {
            TableOwnership = DeclaredMapping is not null ? RelationalTableOwnership.Unspecified
                : _layout.Layout == StorageLayout.Columns ? RelationalTableOwnership.Foreign
                : RelationalTableOwnership.Framework
        };
        OptimizationInfo = global::Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).StorageOptimization;

        var capacity = planCacheCapacity
            ?? services.GetService<IOptions<MappingOptions>>()?.Value.PlanEntries
            ?? 256;
        _plans = new RelationalPlanCache<RelationalEntityPlan<TEntity, TKey>>(capacity);
    }

    protected IServiceProvider Services { get; }
    protected DataSourcePlan SourcePlan { get; }
    protected DataScopePlan Scope { get; }
    protected DataSourceNodes Readiness { get; }
    protected IRelationalSchemaOrchestrator Schema { get; }
    protected RelationalSchemaPolicy SchemaPolicy { get; }
    protected MappingPlan? DeclaredMapping { get; }

    /// <summary>
    /// The layout this repository serves its Entity in (DATA-0183): the storage policy's decision, except that an
    /// explicit DATA-0110 map is always <see cref="StorageLayout.Document"/>.
    /// </summary>
    protected StorageLayout EffectiveLayout { get; }

    /// <summary>
    /// Whether a Columns-layout JSON-value property on a text column is queried as JSON (the store's JSON functions
    /// read text) rather than held as opaque <c>json-text</c>. The default is <see langword="false"/>.
    /// </summary>
    protected virtual bool JsonTextColumnsQueryable => false;

    public StorageOptimizationInfo OptimizationInfo { get; }

    protected abstract IRelationalDialect Dialect { get; }
    protected string ProviderName => Dialect.ProviderName;
    protected virtual bool SupportsConditionalWrite => true;
    public virtual bool SupportsConditionalReplace => SupportsConditionalWrite;
    protected virtual bool SupportsHeldTransaction => Dialect is IRelationalHoldLock;
    public bool SupportsLexical => Dialect is IRelationalFullText;
    public FilterSupport FilterSupport
    {
        get
        {
            var support = RelationalDialectExtensions.FilterSupportOf(Dialect);
            return EffectiveLayout == StorageLayout.Columns && support.NestedPaths
                ? support with { NestedPaths = false }
                : support;
        }
    }
    public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.Native);
    public bool SupportsBoundedPaging => true;
    bool IQueryRepository<TEntity, TKey>.SupportsFastCount => Dialect is IRelationalFastCount;
    public bool SupportsProjection => true;

    public DataRepositoryTraits Traits => new(
        Persistent: true,
        BulkWrite: true,
        BulkRemove: true,
        AtomicBatch: true,
        AtomicCommit: true,
        HeldTransaction: SupportsHeldTransaction,
        FastClear: Dialect is IRelationalFastClear,
        RowScoped: true,
        ContainerScoped: true,
        DatabaseScoped: true,
        SchemaInvestigation: true,
        ColumnsLayout: true);

    protected virtual string ConditionalWriteUnsupportedMessage =>
        $"{ProviderName} conditional replacement is not supported for this source configuration.";
    protected virtual bool GuardDeletesWithManagedScope => false;

    public async Task EnsureReady(CancellationToken ct = default) =>
        await Ready(await BoundPlan(ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<TEntity?> Get(TKey id, CancellationToken ct = default)
    {
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await GetCore(session, plan, id, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var requested = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (requested.Count == 0) return [];
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        var found = new Dictionary<TKey, TEntity>();
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        foreach (var slice in IdentitySlices(plan, requested, reservedParameters: 0))
        {
            var parameters = new SqlParameters();
            var identities = FormatIdentitySet(plan, slice, "k", parameters);
            var sql = $"SELECT {plan.Select} FROM {FromTable(plan)} WHERE {identities}";
            foreach (var entity in await QueryEntities(session, plan, sql, parameters, ct).ConfigureAwait(false))
                found[entity.Id] = entity;
        }
        return requested.Select(id => found.TryGetValue(id, out var entity) ? entity : null).ToArray();
    }

    public async Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "upsert");
        var inPlace = SaveUpdatesInPlace(plan, model);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await (inPlace ? UpdateInPlace(session, plan, model, ct) : UpsertCore(session, plan, model, ct)).ConfigureAwait(false);
        return model;
    }

    public virtual Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default) =>
        throw new NotSupportedException($"Insert-only is not supported by {ProviderName}.");

    public async Task<bool> Delete(TKey id, CancellationToken ct = default) =>
        await DeleteMany([id], ct).ConfigureAwait(false) > 0;

    public async Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        var values = models as IReadOnlyList<TEntity> ?? models.ToArray();
        if (values.Count == 0) return 0;
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "bulk upsert");
        // Trap 8: every model is routed before the transaction opens, so W1, W3 and W6 refuse the whole call before
        // any row is written.
        var routed = plan.Columns is { } columns && (columns.KeyGenerated || columns.InsertsRefused);
        if (plan.Columns is not null)
            foreach (var model in values)
                _ = RouteOf(plan, model);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        if (routed)
        {
            foreach (var model in values)
                await SaveOne(work, plan, model, ct).ConfigureAwait(false);
        }
        else
        {
            await UpsertManyCore(work, plan, values, ct).ConfigureAwait(false);
        }
        await tx.Commit(ct).ConfigureAwait(false);
        return values.Count;
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var values = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (values.Count == 0) return 0;
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "bulk delete");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var slices = IdentitySlices(plan, values, reservedParameters: 0).ToList();
        if (slices.Count == 1 || session.Transaction is not null)
        {
            var deleted = 0;
            foreach (var slice in slices)
                deleted += await DeleteCore(session, plan, slice, guard: null, ct).ConfigureAwait(false);
            return deleted;
        }

        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        var total = 0;
        foreach (var slice in slices)
            total += await DeleteCore(work, plan, slice, guard: null, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return total;
    }

    public async Task<int> DeleteAll(CancellationToken ct = default)
    {
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "delete all");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ExecuteNonQuery(session, $"DELETE FROM {plan.QualifiedTable}", parameters: null, ct)
            .ConfigureAwait(false);
    }

    public async Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
    {
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        if (strategy == RemoveStrategy.Fast)
        {
            if (plan.Columns is { } columns)
                throw new NotSupportedException(columns.FastRemoveRefused());
            SourcePlan.Demand(DataOperationEffect.SchemaOrAdmin, "fast remove");
            await using var session = await OpenSession(ct).ConfigureAwait(false);
            await ExecuteNonQuery(
                session,
                Dialect.FastClearSql(plan.QualifiedTable),
                parameters: null,
                ct).ConfigureAwait(false);
            return -1;
        }

        var count = await Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Exact), ct).ConfigureAwait(false);
        await DeleteAll(ct).ConfigureAwait(false);
        return count.Value;
    }

    public async Task<bool> ConditionalReplace(TEntity model, Filter guard, CancellationToken ct = default)
    {
        if (!SupportsConditionalWrite)
            throw new NotSupportedException(ConditionalWriteUnsupportedMessage);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(guard);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional replace");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ReplaceCore(session, plan, model, guard, ct).ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// One <c>UPDATE</c> of <paramref name="model"/>'s row, with <c>AND (guard)</c> when <paramref name="guard"/> is
    /// given. Answers the rows affected. Reached by <c>ReplaceIf</c> and the <c>[Version]</c> CAS without the save
    /// routing, which is why the empty-SET guard (trap 8, W6) lives here.
    /// </summary>
    private async Task<int> ReplaceCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        Filter? guard,
        CancellationToken ct)
    {
        var write = plan.Commands.Update(model);
        if (write.Values.Count == 0)
            throw new NotSupportedException(plan.Columns?.NoWritableColumn()
                ?? RelationalColumnsBinding.NoWritableColumnText(typeof(TEntity).Name, plan.Table));
        var parameters = new SqlParameters();
        var set = BuildUpdateSet(plan, model, write.Values, parameters, "set_");
        var identity = BuildIdentityPredicate(plan, write.Identity, "key_", parameters);
        string? condition = null;
        if (guard is not null)
        {
            (condition, var conditionValues) = Where(plan, guard, reservedParameters: parameters.Count);
            AddPositionalParameters(parameters, conditionValues, "p");
            if (condition is not null && !Dialect.ConditionalUpdateUsesRowAlias)
                condition = Dialect.QualifyConditionForWrite(condition, plan.QualifiedTable);
        }
        var target = guard is not null && Dialect.ConditionalUpdateUsesRowAlias && Dialect.RowAlias is { } alias
            ? $"{plan.QualifiedTable} AS {alias}"
            : plan.QualifiedTable;
        var sql = $"UPDATE {target} SET {set} WHERE {identity}" +
                  (condition is null ? string.Empty : $" AND ({condition})");
        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
    }

    public async Task<bool> ConditionalDelete(TKey id, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional delete");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await DeleteCore(session, plan, [id], guard, ct).ConfigureAwait(false) == 1;
    }

    public async Task<int> ConditionalDeleteMany(IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(guard);
        if (ids.Count == 0) return 0;
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional bulk delete");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var reserved = Where(plan, guard).Values.Count;
        var slices = IdentitySlices(plan, ids, reserved).ToList();
        if (slices.Count == 1 || session.Transaction is not null)
        {
            var deleted = 0;
            foreach (var slice in slices)
                deleted += await DeleteCore(session, plan, slice, guard, ct).ConfigureAwait(false);
            return deleted;
        }

        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        var total = 0;
        foreach (var slice in slices)
            total += await DeleteCore(work, plan, slice, guard, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return total;
    }

    public async Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        switch (instruction.Name)
        {
            case DataInstructions.SchemaInvestigate:
                SourcePlan.Demand(DataOperationEffect.Read, "schema investigation");
                return (TResult)(object)await InvestigateCore(ct).ConfigureAwait(false);
            case DataInstructions.EnsureCreated:
            case RelationalInstructions.SchemaEnsureCreated:
                await EnsureReady(ct).ConfigureAwait(false);
                return (TResult)(object)true;
            case DataInstructions.Clear:
            case RelationalInstructions.SchemaClear:
                return (TResult)(object)await DeleteAll(ct).ConfigureAwait(false);
            case RelationalInstructions.SchemaValidate:
            {
                var plan = await BoundPlan(ct).ConfigureAwait(false);
                await Ready(plan, ct).ConfigureAwait(false);
                var validation = await ValidateSchema(plan, ct).ConfigureAwait(false);
                return (TResult)(object)validation.Report(ProviderName);
            }
            case RelationalInstructions.SqlScalar:
            case RelationalInstructions.SqlNonQuery:
            case RelationalInstructions.SqlQuery:
                return await ExecuteSql<TResult>(instruction, ct).ConfigureAwait(false);
            default:
                throw new NotSupportedException(
                    $"Instruction '{instruction.Name}' is not supported by {ProviderName} for {typeof(TEntity).Name}.");
        }
    }

    protected RelationalEntityPlan<TEntity, TKey> Plan()
    {
        if (_layout.Layout == StorageLayout.Columns)
        {
            if (HasActivePartitionRefusal) throw PartitionRefusal();   // F4
            return _columnsPlan ?? throw new InvalidOperationException(
                $"Koan defect: the Columns binding for '{typeof(TEntity).FullName}' on source '{SourcePlan.Source}' " +
                "was read before it was bound. Every operation must obtain its plan through BoundPlan.");
        }

        if (DeclaredMapping is not null && HasActivePartitionRefusal)
            throw new NotSupportedException(
                $"Explicit {ProviderName} map '{DeclaredMapping.Id}' pins one physical container and cannot accept an ambient partition.");
        var table = DeclaredMapping?.Container.Name ?? ResolveTableName();
        var key = DeclaredMapping?.Id ?? PlanCacheKey(table);
        return _plans.GetOrAdd(key, _ =>
        {
            if (DeclaredMapping is not null)
                ValidateDeclaredMapping(DeclaredMapping);
            var mapping = DeclaredMapping ?? RelationalManagedMapping.Compile<TEntity>(
                SourcePlan.Source,
                DefaultStorageAddress(table));
            return CreateEntityPlan(mapping);
        });
    }

    /// <summary>
    /// The plan an operation runs on (DATA-0183). A Document or explicit-map repository answers <see cref="Plan"/>
    /// synchronously; a Columns repository binds its catalog once, on first use, and answers the bound plan from then
    /// on. A failed bind is never cached, so a corrected table heals without a restart.
    /// </summary>
    protected ValueTask<RelationalEntityPlan<TEntity, TKey>> BoundPlan(CancellationToken ct)
    {
        if (_layout.Layout != StorageLayout.Columns) return ValueTask.FromResult(Plan());
        if (HasActivePartitionRefusal) throw PartitionRefusal();
        var bound = _columnsPlan;
        return bound is not null
            ? ValueTask.FromResult(bound)
            : new ValueTask<RelationalEntityPlan<TEntity, TKey>>(BindColumns(ct));
    }

    private async Task<RelationalEntityPlan<TEntity, TKey>> BindColumns(CancellationToken ct)
    {
        await _bindGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_columnsPlan is { } existing) return existing;
            using var _ = SuppressIgnoredAmbientPartition();
            var address = DefaultStorageAddress(ResolveTableName());
            var probe = CreateEntityPlan(RelationalColumnsMapping.Probe(typeof(TEntity), SourcePlan.Source, address));
            var catalog = await DescribeCatalog(probe, ct).ConfigureAwait(false);
            var resolution = RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
                typeof(TEntity), typeof(TKey), SourcePlan.Source, address, catalog,
                probe.Dialect.ForeignValues, JsonTextColumnsQueryable, Scope.For(typeof(TEntity)),
                SchemaPolicy.Matching, ReportMode: false)
            {
                Provider = ProviderName,
                Table = CatalogTable(probe),
                Container = ContainerLabel(probe),
                AcceptsConverter = static converter => converter is EntityRowConverter<TEntity>,
                ReadOnly = _layout.Policy.ReadOnly
            });
            var plan = CreateEntityPlan(resolution.Mapping!);
            plan.AttachColumns(resolution.Binding!);
            // R18 (03b section M): the converter is cast to this Entity's EntityRowConverter here, where TEntity is known.
            if (resolution.Binding!.Converter is { } converter)
                plan.AttachRowTransform(RelationalRowTransform<TEntity>.From(converter, plan.Mapping.Id));
            RelationalFacts.RecordColumnsBound(Services, typeof(TEntity), SourcePlan.Source, _layout, resolution);
            _columnsPlan = plan;
            return plan;
        }
        catch (SchemaMismatchException error)
        {
            RelationalFacts.RecordColumnsRefused(Services, typeof(TEntity), SourcePlan.Source, _layout, error);
            throw;
        }
        finally { _bindGate.Release(); }
    }

    /// <summary>
    /// The table as the store holds it, as fully as the catalog can say, for binding a table Koan did not create
    /// (DATA-0183). Read on the executor's own connection and transaction rules; never creates anything. The default
    /// refuses, naming the provider, so an adapter that has not provided it refuses the Columns layout correctively
    /// while its Document routes are unchanged.
    /// </summary>
    protected virtual Task<RelationalTableShape?> DescribeCatalog(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct) =>
        throw new NotSupportedException(
            $"{ProviderName} cannot describe the catalog of {ContainerLabel(plan)}, so {typeof(TEntity).Name} cannot bind " +
            $"the Columns layout on source '{SourcePlan.Source}' (DATA-0183). Route {typeof(TEntity).Name} to a Document " +
            "source, or use a relational adapter that supports the Columns layout.");

    /// <summary>The table a catalog read and a bind refusal name; mirrors the orchestrator's table resolution.</summary>
    protected RelationalTableDefinition CatalogTable(RelationalEntityPlan<TEntity, TKey> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new RelationalTableDefinition(
            plan.Mapping.Container.Namespace.Count == 0
                ? (string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema) ? DefaultCatalogSchema : SchemaPolicy.DefaultSchema)
                : string.Join('.', plan.Mapping.Container.Namespace),
            plan.Mapping.Container.Name, [], []);
    }

    /// <summary>The table as messages and reports spell it: <c>schema.table</c> only when the schema is not the store default.</summary>
    private string ContainerLabel(RelationalEntityPlan<TEntity, TKey> plan)
    {
        var container = plan.Mapping.Container;
        if (container.Namespace.Count == 0) return container.Name;
        var schema = string.Join('.', container.Namespace);
        return string.Equals(schema, SchemaPolicy.DefaultSchema, StringComparison.Ordinal)
            ? container.Name
            : $"{schema}.{container.Name}";
    }

    /// <summary>
    /// Whether the store, not the application, assigns this Entity's identity on this route (DATA-0183 rule 5). Reads
    /// the catalog to bind a Columns plan; never writes and never provisions.
    /// </summary>
    public async ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct)
    {
        if (DeclaredMapping is not null) return DeclaredMapping.Identity.IsGenerated;
        if (_layout.Layout != StorageLayout.Columns) return false;
        return (await BoundPlan(ct).ConfigureAwait(false)).Columns!.KeyGenerated;
    }

    /// <summary>
    /// Refuses an insert a Columns table cannot take, before any SQL (DATA-0183 W6, W4, W3, W1 in that order). A
    /// no-op for a Document or explicit-map plan. Adapter <c>Insert</c> overrides call it right after obtaining the plan.
    /// </summary>
    protected void GuardForeignInsert(RelationalEntityPlan<TEntity, TKey> plan, TEntity model)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(model);
        if (plan.Columns is not { } columns) return;
        var isDefault = IsDefaultKey(model);
        if (!columns.HasWritableColumn) throw new NotSupportedException(columns.NoWritableColumn());
        if (columns.KeyGenerated && !isDefault) throw new NotSupportedException(columns.GeneratedKeyExplicit());
        if (columns.InsertsRefused) throw new NotSupportedException(columns.UnmappedRequired(model.Id));
        if (!columns.KeyGenerated && isDefault && columns.KeyIntegral)
            throw new NotSupportedException(columns.DefaultKey(model.Id));
    }

    /// <summary>
    /// Whether a save of <paramref name="model"/> must update its row in place rather than upsert (DATA-0183): a
    /// store-generated key that is already assigned, or a table that refuses inserts. Throws the save's refusal.
    /// </summary>
    protected bool SaveUpdatesInPlace(RelationalEntityPlan<TEntity, TKey> plan, TEntity model) =>
        RouteOf(plan, model) == SaveRoute.UpdateInPlace;

    /// <summary>
    /// Updates <paramref name="model"/>'s existing row and never inserts (DATA-0183). No row affected is W2 under a
    /// store-generated key and W3 otherwise.
    /// </summary>
    protected async Task UpdateInPlace(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(model);
        var columns = plan.Columns
            ?? throw new InvalidOperationException("An update in place applies to the Columns layout only (DATA-0183).");
        if (await ReplaceCore(session, plan, model, guard: null, ct).ConfigureAwait(false) != 0) return;
        throw new NotSupportedException(columns.KeyGenerated
            ? columns.GeneratedKeyAbsent(model.Id)
            : columns.UnmappedRequired(model.Id));
    }

    private enum SaveRoute
    {
        Upsert,
        UpdateInPlace
    }

    // 03b D3: W6 first, for every route (a generated-key insert included: an empty column list is the empty-statement
    // class trap 8 guards); then the key rules.
    private SaveRoute RouteOf(RelationalEntityPlan<TEntity, TKey> plan, TEntity model)
    {
        if (plan.Columns is not { } columns) return SaveRoute.Upsert;
        if (!columns.HasWritableColumn) throw new NotSupportedException(columns.NoWritableColumn());
        var isDefault = IsDefaultKey(model);
        if (columns.KeyGenerated)
        {
            if (!isDefault) return SaveRoute.UpdateInPlace;
            if (columns.InsertsRefused) throw new NotSupportedException(columns.UnmappedRequired(model.Id));
            return SaveRoute.Upsert;
        }
        if (isDefault && columns.KeyIntegral) throw new NotSupportedException(columns.DefaultKey(model.Id));
        return columns.InsertsRefused ? SaveRoute.UpdateInPlace : SaveRoute.Upsert;
    }

    /// <summary>One queued or bulk save, by its route; a Document plan always upserts.</summary>
    private Task SaveOne(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct) =>
        RouteOf(plan, model) == SaveRoute.UpdateInPlace
            ? UpdateInPlace(session, plan, model, ct)
            : UpsertCore(session, plan, model, ct);

    private static bool IsDefaultKey(TEntity model) =>
        EqualityComparer<TKey>.Default.Equals(model.Id, default!) || (model.Id is string text && text.Length == 0);

    private bool HasActivePartitionRefusal =>
        !_ignoreAmbientPartition && !string.IsNullOrWhiteSpace(EntityContext.Current?.Partition);

    private IDisposable? SuppressIgnoredAmbientPartition() =>
        _ignoreAmbientPartition && !string.IsNullOrWhiteSpace(EntityContext.Current?.Partition)
            ? EntityContext.Partition(string.Empty)
            : null;

    private NotSupportedException PartitionRefusal() => new(
        $"{SchemaInvestigationCodes.PartitionUnsupported}: {typeof(TEntity).Name} binds one existing table " +
        $"({_columnsPlan?.Columns?.Container ?? ResolveTableName()}) with the Columns layout and cannot accept an ambient partition.");

    // The table is the storage variant's name on the Entity's source binding, asked of the store this route elected.
    protected virtual string ResolveTableName()
        => (_naming ??= Services.GetRequiredService<global::Koan.Data.Core.Routing.DataProviderCatalog>().Find(SourcePlan.Adapter)
                ?? throw new InvalidOperationException($"No data adapter '{SourcePlan.Adapter}' is composed for source '{SourcePlan.Source}'."))
            .ResolveStorage(typeof(TEntity), EntityContext.Current?.Partition, Services);

    private INamingProvider? _naming;

    protected virtual string PlanCacheKey(string table) =>
        string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema) ? table : $"{SchemaPolicy.DefaultSchema}/{table}";

    protected virtual StorageAddress DefaultStorageAddress(string table) =>
        string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema)
            ? StorageAddress.From(table)
            : StorageAddress.From(SchemaPolicy.DefaultSchema, table);

    protected virtual void ValidateDeclaredMapping(MappingPlan mapping) { }

    protected abstract RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping);

    protected async Task Ready(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        var target = plan.Target;
        CurrentTransactionUnit()?.OnRollback(target, () => Readiness.Forget(SourcePlan, target));
        await Readiness.Ready(
            SourcePlan,
            target,
            token => Validate(plan, token),
            SourcePlan.UsesLegacyProvisioningReadiness ? token => Provision(plan, token) : null,
            ct).ConfigureAwait(false);
    }

    protected abstract Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct);

    protected abstract Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct);

    protected virtual async Task Validate(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        var validation = await ValidateSchema(plan, ct).ConfigureAwait(false);
        if (validation.IsServiceable) return;
        throw CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective);
    }

    protected virtual SchemaMismatchException CreateSchemaMismatchException(
        RelationalTableDefinition table,
        IReadOnlyList<RelationalSchemaFinding> findings) => new(
        typeof(TEntity).FullName ?? typeof(TEntity).Name,
        table,
        SchemaPolicy.Matching,
        findings,
        SourcePlan.UsesLegacyProvisioningReadiness);

    protected virtual RelationalUnit? CurrentTransactionUnit() => null;

    protected async ValueTask<RelationalTransactionHub.Turn> EnterTransactionTurn(CancellationToken ct) =>
        CurrentTransactionUnit() is { } unit
            ? await unit.Enter(ct).ConfigureAwait(false)
            : default;

    protected abstract Task<DbConnection> OpenConnection(CancellationToken ct);

    protected async Task<RelationalSession> OpenSession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            return new RelationalSession(
                unit.Connection,
                unit.Transaction,
                ownedConnection: false,
                inCallerTransaction: true,
                turn: turn);
        }

        var connection = await OpenConnection(ct).ConfigureAwait(false);
        return new RelationalSession(connection, transaction: null, ownedConnection: true, inCallerTransaction: false);
    }

    protected virtual Task<RelationalSession> OpenReadOnlySession(CancellationToken ct) => OpenSession(ct);

    protected virtual ValueTask<DbTransaction> BeginLocalTransaction(
        DbConnection connection,
        bool immediate,
        CancellationToken ct) => connection.BeginTransactionAsync(ct);

    protected async ValueTask<RelationalOperationTransaction> BeginOperationTransaction(
        RelationalSession session,
        bool immediate,
        CancellationToken ct)
    {
        if (session.Transaction is not null)
        {
            if (Dialect is not IRelationalSavepoints savepoints)
                return new RelationalOperationTransaction(
                    session.Connection,
                    session.Transaction,
                    Dialect,
                    ownedTransaction: false,
                    savepoint: null);

            const string savepoint = "koan_operation";
            await AdoCommands.Execute(
                session.Connection,
                savepoints.Save(savepoint),
                parameters: null,
                session.Transaction,
                ct,
                Dialect.ParameterPrefix(),
                Dialect.StripParameterSigil,
                NormalizeParam).ConfigureAwait(false);
            return new RelationalOperationTransaction(
                session.Connection,
                session.Transaction,
                Dialect,
                ownedTransaction: false,
                savepoint);
        }

        var tx = await BeginLocalTransaction(session.Connection, immediate, ct).ConfigureAwait(false);
        return new RelationalOperationTransaction(
            session.Connection,
            tx,
            Dialect,
            ownedTransaction: true,
            savepoint: null);
    }

    protected virtual async Task<TEntity?> GetCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TKey id,
        CancellationToken ct)
    {
        var parameters = new SqlParameters();
        var predicate = BuildIdentityPredicate(plan, plan.Commands.Get(id).Identity, "key_", parameters);
        var sql = Dialect.LimitOne($"SELECT {plan.Select} FROM {FromTable(plan)} WHERE {predicate}");
        var rows = await QueryEntities(session, plan, sql, parameters, ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    protected abstract Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct);

    protected virtual async Task UpsertManyCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TEntity> models,
        CancellationToken ct)
    {
        foreach (var model in models)
            await UpsertCore(session, plan, model, ct).ConfigureAwait(false);
    }

    protected abstract string BuildUpdateSet(
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        IReadOnlyList<RelationalValue> values,
        SqlParameters parameters,
        string prefix);

    protected virtual async Task<int> DeleteCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        Filter? guard,
        CancellationToken ct)
    {
        var parameters = new SqlParameters();
        var identities = FormatIdentitySet(plan, ids, "d", parameters);
        string sql;
        if (guard is null)
        {
            if (GuardDeletesWithManagedScope &&
                BuildManagedGuard(plan, parameters) is { Length: > 0 } managed)
            {
                sql = $"DELETE FROM {plan.QualifiedTable} WHERE ({identities}) AND ({managed})";
            }
            else
            {
                sql = $"DELETE FROM {plan.QualifiedTable} WHERE {identities}";
            }
        }
        else
        {
            var (condition, conditionValues) = Where(plan, guard, reservedParameters: parameters.Count);
            AddPositionalParameters(parameters, conditionValues, "p");
            var target = Dialect.ConditionalDeleteUsesRowAlias && Dialect.RowAlias is { } alias
                ? $"{plan.QualifiedTable} AS {alias}"
                : plan.QualifiedTable;
            if (condition is not null && !Dialect.ConditionalDeleteUsesRowAlias)
                condition = Dialect.QualifyConditionForWrite(condition, plan.QualifiedTable);
            sql = condition is null
                ? $"DELETE FROM {target} WHERE {identities}"
                : $"DELETE FROM {target} WHERE ({identities}) AND ({condition})";
        }

        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
    }

    protected string FromTable(RelationalEntityPlan<TEntity, TKey> plan) =>
        Dialect.RowAlias is { } alias
            ? $"{plan.QualifiedTable} AS {alias}"
            : plan.QualifiedTable;

    protected IEnumerable<IReadOnlyList<TKey>> IdentitySlices(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        int reservedParameters)
    {
        if (ids.Count > 1 &&
            plan.IdentityRoots.Count == 1 &&
            Dialect is IRelationalSetParameter setParam &&
            setParam.CanBind(plan.Mapping.Identity.Parts[0].PhysicalType))
        {
            return [ids];
        }

        var width = Math.Max(1, plan.IdentityRoots.Count);
        var storeMax = Dialect.Store.MaxParameters is { } limit
            ? Math.Max(1, (limit - reservedParameters) / width)
            : int.MaxValue;
        var cap = plan.IdentityRoots.Count > 1 ? 500 : 1000;
        var size = Math.Max(1, Math.Min(cap, storeMax));
        return ids.Chunk(size);
    }

    protected string FormatIdentitySet(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        string prefix,
        SqlParameters parameters)
    {
        if (ids.Count > 1 &&
            plan.IdentityRoots.Count == 1 &&
            Dialect is IRelationalSetParameter setParam &&
            setParam.CanBind(plan.Mapping.Identity.Parts[0].PhysicalType))
        {
            var keys = new object?[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                keys[index] = plan.Parameter(plan.Commands.Get(ids[index]).Identity.Single());
            var paramIndex = 0;
            var column = new SqlOperand(Dialect.QuoteIdent(plan.IdentityRoots[0]));
            if (setParam.MemberOf(column, keys, negate: false, value =>
                {
                    var name = $"{prefix}set_{paramIndex++}";
                    parameters.Add(name, value);
                    return $"{Dialect.ParameterPrefix()}{name}";
                }) is { } native)
            {
                return native;
            }
        }

        var predicates = new string[ids.Count];
        for (var index = 0; index < ids.Count; index++)
            predicates[index] = BuildIdentityPredicate(
                plan,
                plan.Commands.Get(ids[index]).Identity,
                $"{prefix}{index}_",
                parameters);
        return "(" + string.Join(" OR ", predicates) + ")";
    }

    protected string BuildIdentityPredicate(
        RelationalEntityPlan<TEntity, TKey> plan,
        IEnumerable<RelationalValue> identity,
        string prefix,
        SqlParameters parameters)
    {
        var clauses = new List<string>();
        var index = 0;
        foreach (var value in identity)
        {
            var name = $"{prefix}{index++}";
            parameters.Add(name, plan.Parameter(value));
            clauses.Add($"{plan.Dialect.QuoteIdent(value.Binding.PhysicalPath.Name)} = {Dialect.ParameterPrefix()}{name}");
        }
        if (clauses.Count == 0)
            throw new InvalidOperationException($"A {ProviderName} identity predicate cannot be empty.");
        return "(" + string.Join(" AND ", clauses) + ")";
    }

    protected string BuildManagedGuard(
        RelationalEntityPlan<TEntity, TKey> plan,
        SqlParameters parameters,
        Func<string, Type, string>? resolvePath = null,
        string prefix = "managed_")
    {
        if (ManagedFieldWriteScope.Current is not { Count: > 0 } managed) return string.Empty;
        var guards = new List<string>(managed.Count);
        var index = 0;
        foreach (var pair in managed)
        {
            var name = $"{prefix}{index++}";
            parameters.Add(name, ComparableScalarEncoding.EncodeComparand(pair.Value));
            var type = pair.Value?.GetType() ?? typeof(string);
            var path = resolvePath is null
                ? plan.ManagedPath(pair.Key, type)
                : resolvePath(pair.Key, type);
            guards.Add($"{path} = {Dialect.ParameterPrefix()}{name}");
        }
        return string.Join(" AND ", guards);
    }

    protected static SqlParameters PositionalParameters(IReadOnlyList<object?> values, string prefix = "p")
    {
        var parameters = new SqlParameters();
        AddPositionalParameters(parameters, values, prefix);
        return parameters;
    }

    protected static void AddPositionalParameters(SqlParameters parameters, IReadOnlyList<object?> values, string prefix = "p")
    {
        for (var index = 0; index < values.Count; index++)
            parameters.Add($"{prefix}{index}", values[index]);
    }

    protected object? NormalizeParam(object? value) =>
        value is null or DBNull or ISqlParameterValue ? value : Dialect.Bind(value, value.GetType());

    protected virtual void ValidateRawRead(string sql, bool isPredicateFragment)
    {
        RawSql.RequireSingleStatement(sql);
        if (isPredicateFragment)
            RawSql.RequireBalancedParentheses(sql);
    }

    protected Task<int> ExecuteNonQuery(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.Execute(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam);

    protected Task<object?> ExecuteScalar(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.ExecuteScalar(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam);

    protected Task<long> ExecuteScalarInt64(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.ExecuteScalarInt64(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam);

    protected Task<List<TEntity>> QueryEntities(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        QueryEntities(session, plan.Hydrate, sql, parameters, ct);

    protected Task<List<TEntity>> QueryEntities(
        RelationalSession session,
        Func<DbDataReader, TEntity> hydrate,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.QueryEntities(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            hydrate,
            ct,
            maxRows: null,
            cancelAtBound: false,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam);

    private async Task<TResult> ExecuteSql<TResult>(Instruction instruction, CancellationToken ct)
    {
        var sql = InstructionSql(instruction);
        var effect = instruction.EffectiveEffect();
        var isRead = effect == DataOperationEffect.Read;
        if (isRead)
            ValidateRawRead(sql, isPredicateFragment: false);

        var parameters = instruction.Parameters is null
            ? null
            : SqlParameters.FromDictionary(instruction.Parameters);

        await using var session = isRead
            ? await OpenReadOnlySession(ct).ConfigureAwait(false)
            : await OpenSession(ct).ConfigureAwait(false);

        if (instruction.Name == RelationalInstructions.SqlScalar)
        {
            var value = await ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false);
            if (value is null or DBNull) return default!;
            return (TResult)Convert.ChangeType(value, typeof(TResult), CultureInfo.InvariantCulture);
        }

        if (instruction.Name == RelationalInstructions.SqlNonQuery)
            return (TResult)(object)await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);

        var rows = await AdoCommands.QueryRows(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            Koan.Data.Abstractions.Instructions.InstructionSql.MaxRows(instruction),
            BoundedReads.MayCancel(effect, session.InCallerTransaction),
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam).ConfigureAwait(false);

        return (TResult)(object)rows.Select(static row =>
            new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase)).ToArray();
    }

    private static string InstructionSql(Instruction instruction)
    {
        if (instruction.Payload is string text && !string.IsNullOrWhiteSpace(text)) return text;
        var property = instruction.Payload?.GetType().GetProperty("Sql") ?? instruction.Payload?.GetType().GetProperty("sql");
        if (property?.GetValue(instruction.Payload) is string sql && !string.IsNullOrWhiteSpace(sql)) return sql;
        if (instruction.Parameters?.TryGetValue("sql", out var value) == true && value is string parameterSql)
            return parameterSql;
        throw new ArgumentException("Instruction payload is missing Sql.", nameof(instruction));
    }
}
