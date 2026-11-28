using System.Data.Common;
using System.Globalization;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Configuration;
using Koan.Data.Core.Direct;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Options;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Ado;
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
    IDescribesCapabilities,
    IBulkUpsert<TKey>,
    IBulkDelete<TKey>,
    IAnalyticsQueryComposer<TEntity>,
    ILexicalSearchRepository<TEntity, TKey>,
    IAggregateRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly RelationalPlanCache<RelationalEntityPlan<TEntity, TKey>> _plans;

    protected RelationalRepositoryBase(
        IServiceProvider services,
        DataSourcePlan sourcePlan,
        RelationalSchemaPolicy schemaPolicy,
        int? planCacheCapacity = null)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        SourcePlan = sourcePlan ?? throw new ArgumentNullException(nameof(sourcePlan));
        SchemaPolicy = schemaPolicy ?? throw new ArgumentNullException(nameof(schemaPolicy));

        Readiness = services.GetRequiredService<DataSourceReadinessCoordinator>();
        Schema = services.GetRequiredService<IRelationalSchemaOrchestrator>();
        Scope = services.GetRequiredService<DataScopePlan>();
        DeclaredMapping = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(sourcePlan.Source);
        OptimizationInfo = services.GetStorageOptimization<TEntity, TKey>();

        var capacity = planCacheCapacity
            ?? services.GetService<IOptions<MappingOptions>>()?.Value.PlanEntries
            ?? 256;
        _plans = new RelationalPlanCache<RelationalEntityPlan<TEntity, TKey>>(capacity);
    }

    protected IServiceProvider Services { get; }
    protected DataSourcePlan SourcePlan { get; }
    protected DataScopePlan Scope { get; }
    protected DataSourceReadinessCoordinator Readiness { get; }
    protected IRelationalSchemaOrchestrator Schema { get; }
    protected RelationalSchemaPolicy SchemaPolicy { get; }
    protected MappingPlan? DeclaredMapping { get; }

    public StorageOptimizationInfo OptimizationInfo { get; }

    protected abstract string ProviderName { get; }
    protected virtual IRelationalRepositoryDialect RepositoryDialect => DefaultRelationalRepositoryDialect.Instance;
    protected virtual bool SupportsConditionalWrite => true;
    protected virtual string ConditionalWriteUnsupportedMessage =>
        $"{ProviderName} conditional replacement is not supported for this source configuration.";
    protected virtual bool GuardDeletesWithManagedScope => false;

    public abstract void Describe(ICapabilities capabilities);

    public Task EnsureReady(CancellationToken ct = default) => Ready(Plan(), ct);

    public async Task<TEntity?> Get(TKey id, CancellationToken ct = default)
    {
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await GetCore(session, plan, id, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var requested = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (requested.Count == 0) return [];
        var plan = Plan();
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
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "upsert");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await UpsertCore(session, plan, model, ct).ConfigureAwait(false);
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
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "bulk upsert");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        await UpsertManyCore(work, plan, values, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return values.Count;
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var values = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (values.Count == 0) return 0;
        var plan = Plan();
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
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "delete all");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ExecuteNonQuery(session, $"DELETE FROM {plan.QualifiedTable}", parameters: null, ct)
            .ConfigureAwait(false);
    }

    public async Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
    {
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        if (strategy == RemoveStrategy.Fast)
        {
            SourcePlan.Demand(DataOperationEffect.SchemaOrAdmin, "fast remove");
            await using var session = await OpenSession(ct).ConfigureAwait(false);
            await ExecuteNonQuery(
                session,
                $"{RepositoryDialect.FastClearVerb} {plan.QualifiedTable}",
                parameters: null,
                ct).ConfigureAwait(false);
            return -1;
        }

        var count = await Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Exact), ct).ConfigureAwait(false);
        await DeleteAll(ct).ConfigureAwait(false);
        return count.Value;
    }

    public async Task<bool> ConditionalReplaceAsync(TEntity model, Filter guard, CancellationToken ct = default)
    {
        if (!SupportsConditionalWrite)
            throw new NotSupportedException(ConditionalWriteUnsupportedMessage);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(guard);
        var plan = Plan();
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional replace");
        var write = plan.Commands.Update(model);
        var parameters = new SqlParameters();
        var set = BuildUpdateSet(plan, model, write.Values, parameters, "set_");
        var identity = BuildIdentityPredicate(plan, write.Identity, "key_", parameters);
        var (condition, conditionValues) = Where(plan, guard, reservedParameters: parameters.Count);
        AddPositionalParameters(parameters, conditionValues, "p");
        if (condition is not null && !RepositoryDialect.ConditionalUpdateUsesRowAlias)
            condition = RepositoryDialect.QualifyConditionForWrite(condition, plan.QualifiedTable);
        var target = RepositoryDialect.ConditionalUpdateUsesRowAlias && RepositoryDialect.RowAlias is { } alias
            ? $"{plan.QualifiedTable} AS {alias}"
            : plan.QualifiedTable;
        var sql = $"UPDATE {target} SET {set} WHERE {identity}" +
                  (condition is null ? string.Empty : $" AND ({condition})");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false) == 1;
    }

    public async Task<bool> ConditionalDeleteAsync(TKey id, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var plan = Plan();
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
        var plan = Plan();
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

    public async Task<TResult> ExecuteAsync<TResult>(Instruction instruction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        var plan = Plan();
        switch (instruction.Name)
        {
            case DataInstructions.EnsureCreated:
            case RelationalInstructions.SchemaEnsureCreated:
                await EnsureReady(ct).ConfigureAwait(false);
                return (TResult)(object)true;
            case DataInstructions.Clear:
            case RelationalInstructions.SchemaClear:
                return (TResult)(object)await DeleteAll(ct).ConfigureAwait(false);
            case RelationalInstructions.SchemaValidate:
            {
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
        if (DeclaredMapping is not null && !string.IsNullOrWhiteSpace(EntityContext.Current?.Partition))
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

    protected virtual string ResolveTableName() => AdapterNaming.GetOrCompute<TEntity, TKey>(Services);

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
        CurrentTransactionUnit()?.OnRollback(target, () => Readiness.InvalidateShape(SourcePlan, target));
        if (SourcePlan.UsesLegacyProvisioningReadiness)
        {
            await Readiness.Provision(
                SourcePlan,
                target,
                token => Provision(plan, token),
                token => Validate(plan, token),
                ct).ConfigureAwait(false);
            return;
        }

        await Readiness.ValidateShape(SourcePlan, target, token => Validate(plan, token), ct).ConfigureAwait(false);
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

    protected virtual ValueTask<DbTransaction> BeginLocalTransactionAsync(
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
            if (!RepositoryDialect.SupportsSavepoints)
                return new RelationalOperationTransaction(
                    session.Connection,
                    session.Transaction,
                    RepositoryDialect,
                    ownedTransaction: false,
                    savepoint: null);

            const string savepoint = "koan_operation";
            await AdoCommands.ExecuteAsync(
                session.Connection,
                RepositoryDialect.SavepointSql(savepoint),
                parameters: null,
                session.Transaction,
                ct,
                RepositoryDialect.ParameterPrefix,
                RepositoryDialect.StripParameterSigil,
                RepositoryDialect.NormalizeParameter).ConfigureAwait(false);
            return new RelationalOperationTransaction(
                session.Connection,
                session.Transaction,
                RepositoryDialect,
                ownedTransaction: false,
                savepoint);
        }

        var tx = await BeginLocalTransactionAsync(session.Connection, immediate, ct).ConfigureAwait(false);
        return new RelationalOperationTransaction(
            session.Connection,
            tx,
            RepositoryDialect,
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
        var sql = RepositoryDialect.LimitOne($"SELECT {plan.Select} FROM {FromTable(plan)} WHERE {predicate}");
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
            var target = RepositoryDialect.ConditionalDeleteUsesRowAlias && RepositoryDialect.RowAlias is { } alias
                ? $"{plan.QualifiedTable} AS {alias}"
                : plan.QualifiedTable;
            if (condition is not null && !RepositoryDialect.ConditionalDeleteUsesRowAlias)
                condition = RepositoryDialect.QualifyConditionForWrite(condition, plan.QualifiedTable);
            sql = condition is null
                ? $"DELETE FROM {target} WHERE {identities}"
                : $"DELETE FROM {target} WHERE ({identities}) AND ({condition})";
        }

        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
    }

    protected string FromTable(RelationalEntityPlan<TEntity, TKey> plan) =>
        RepositoryDialect.RowAlias is { } alias
            ? $"{plan.QualifiedTable} AS {alias}"
            : plan.QualifiedTable;

    protected IEnumerable<IReadOnlyList<TKey>> IdentitySlices(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        int reservedParameters)
    {
        if (RepositoryDialect.CanBindUnboundedIdentitySet(plan, ids))
            return [ids];

        var width = Math.Max(1, plan.IdentityRoots.Count);
        var maxParams = plan.Dialect.MaximumParameters == int.MaxValue
            ? int.MaxValue
            : Math.Max(1, (plan.Dialect.MaximumParameters - reservedParameters) / width);
        var size = Math.Max(1, Math.Min(RepositoryDialect.MaximumIdentityTerms, maxParams));
        return ids.Chunk(size);
    }

    protected string FormatIdentitySet(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        string prefix,
        SqlParameters parameters)
    {
        if (RepositoryDialect.FormatIdentitySet(plan, ids, prefix, parameters) is { } native)
            return native;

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
            clauses.Add($"{plan.Dialect.QuoteIdent(value.Binding.PhysicalPath.Name)} = {RepositoryDialect.ParameterPrefix}{name}");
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
            guards.Add($"{path} = {RepositoryDialect.ParameterPrefix}{name}");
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

    protected Task<int> ExecuteNonQuery(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.ExecuteAsync(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            RepositoryDialect.ParameterPrefix,
            RepositoryDialect.StripParameterSigil,
            RepositoryDialect.NormalizeParameter);

    protected Task<object?> ExecuteScalar(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.ExecuteScalarAsync(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            RepositoryDialect.ParameterPrefix,
            RepositoryDialect.StripParameterSigil,
            RepositoryDialect.NormalizeParameter);

    protected Task<long> ExecuteScalarInt64(
        RelationalSession session,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.ExecuteScalarInt64Async(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            RepositoryDialect.ParameterPrefix,
            RepositoryDialect.StripParameterSigil,
            RepositoryDialect.NormalizeParameter);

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
        AdoCommands.QueryEntitiesAsync(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            hydrate,
            ct,
            maxRows: null,
            cancelAtBound: false,
            RepositoryDialect.ParameterPrefix,
            RepositoryDialect.StripParameterSigil,
            RepositoryDialect.NormalizeParameter);

    private async Task<TResult> ExecuteSql<TResult>(Instruction instruction, CancellationToken ct)
    {
        var sql = InstructionSql(instruction);
        var effect = instruction.EffectiveEffect();
        var isRead = effect == DataOperationEffect.Read;
        if (isRead)
            RepositoryDialect.ValidateRawRead(sql, isPredicateFragment: false);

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

        var rows = await AdoCommands.QueryRowsAsync(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            ct,
            Koan.Data.Abstractions.Instructions.InstructionSql.MaxRows(instruction),
            BoundedReads.MayCancel(effect, session.InCallerTransaction),
            RepositoryDialect.ParameterPrefix,
            RepositoryDialect.StripParameterSigil,
            RepositoryDialect.NormalizeParameter).ConfigureAwait(false);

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
