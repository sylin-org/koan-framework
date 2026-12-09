using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Direct;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Options;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Runtime context supplied by a relational provider to construct <see cref="RelationalStore{TEntity, TKey}"/>
/// over a single <see cref="IRelationalDialect"/>, <see cref="IRelationalConnector"/>, and resolved
/// <see cref="RelationalRoute"/> (Rel §2, §8).
/// </summary>
public sealed class RelationalStoreContext
{
    public required IRelationalDialect Dialect { get; init; }
    public required IRelationalConnector Connector { get; init; }
    public required RelationalRoute Route { get; init; }
    public required RelationalSchemaPolicy SchemaPolicy { get; init; }
    internal Func<IRelationalDdlSession>? CreateDdlSession { get; init; }
    public Func<RelationalTableDefinition, CancellationToken, Task<RelationalTableShape?>>? DescribeTable { get; init; }
    public bool JsonTextColumnsQueryable { get; init; }
}

/// <summary>
/// Single relational record store implementing <see cref="IDataStore{TEntity, TKey}"/> and the Data §5
/// capabilities whose backing relational interface (<c>Rel §4</c>) the provider declares (Rel §6, §8).
/// </summary>
public sealed partial class RelationalStore<TEntity, TKey> :
    IDataStore<TEntity, TKey>,
    IBulkRead<TEntity, TKey>,
    IBulkWrite<TEntity, TKey>,
    IBulkRemove<TKey>,
    IInsertOnly<TEntity, TKey>,
    IConditionalReplace<TEntity, TKey>,
    IConditionalRemove<TKey>,
    IAtomicBatch<TEntity, TKey>,
    IStoreQuery<TEntity, TKey>,
    IBoundedStoreQuery<TEntity, TKey>,
    IRawStoreQuery<TEntity, TKey>,
    IStoreAggregate<TEntity, TKey>,
    IStoreAnalyticsComposer<TEntity>,
    IStoreInstructionExecutor<TEntity>,
    IStoreGeneratedIdentity,
    IDataTargetLifecycle,
    ICapabilitySource
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly IServiceProvider _services;
    private readonly IDataStoreBinding _binding;
    private readonly RelationalStoreContext _context;
    private readonly IRelationalConnector _connector;
    private readonly RelationalRoute _route;
    private readonly RelationalTransactionManager _transactions;
    private readonly IRelationalSchemaOrchestrator _schema;
    private readonly RelationalBindingPlan<TEntity, TKey> _bindingPlan;

    public RelationalStore(
        IServiceProvider services,
        IDataStoreBinding binding,
        RelationalStoreContext context)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _connector = context.Connector ?? throw new ArgumentNullException(nameof(context), "RelationalStoreContext.Connector is required.");
        _route = context.Route ?? throw new ArgumentNullException(nameof(context), "RelationalStoreContext.Route is required.");
        _transactions = services.GetRequiredService<RelationalTransactionManager>();
        _schema = services.GetRequiredService<IRelationalSchemaOrchestrator>();

        var scopePlan = services.GetRequiredService<DataScopePlan>();
        var declaredMapping = services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(binding.Source);

        _bindingPlan = binding.Slot(() => new RelationalBindingPlan<TEntity, TKey>(
            binding,
            context.Dialect,
            context.SchemaPolicy,
            scopePlan,
            declaredMapping,
            context.JsonTextColumnsQueryable,
            services.GetService<IOptions<RelationalOptions>>()?.Value.MaxParameters));

        OptimizationInfo = _bindingPlan.Descriptor.StorageOptimization;
        Capabilities = CapabilityBinding.Build(this, builder =>
        {
            if (_bindingPlan.FastCount is not null)
                builder.Add<IFastCount<TEntity, TKey>>(new FastCountFacet(this));
            if (_bindingPlan.FastClear is not null)
                builder.Add<IFastClear>(new FastClearFacet(this));
            if (_bindingPlan.JsonPaths is { MaxDepth: > 1 })
                builder.Add<IPartialWrite<TEntity, TKey>>(new PartialWriteFacet(this));
            if (_bindingPlan.FullText is not null)
                builder.Add<ILexicalStore<TEntity, TKey>>(new LexicalFacet(this));
        });
    }

    public CapabilityBinding Capabilities { get; }

    internal IRelationalDialect Dialect => _bindingPlan.Dialect;
    internal string ProviderName => Dialect.ProviderName;
    internal DataSourcePlan SourcePlan => _binding.Plan;
    internal RelationalBindingPlan<TEntity, TKey> BindingPlan => _bindingPlan;

    public StorageOptimizationInfo OptimizationInfo { get; }

    public FilterSupport FilterSupport
    {
        get
        {
            var support = RelationalDialectExtensions.FilterSupportOf(Dialect, _bindingPlan.MaxParameters);
            return _bindingPlan.EffectiveLayout == StorageLayout.Columns
                ? support with
                {
                    NestedPaths = false,
                    CollectionOperators = RelationalDialectExtensions.CollectionOps
                }
                : support;
        }
    }

    public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.Native);
    /// <summary>
    /// The orders this store judges whole (<see cref="JudgesOrder"/>). Every dialect orders nulls low: one that does not by
    /// default has its order terms spell <c>NULLS FIRST</c> ascending and <c>NULLS LAST</c> descending
    /// (<see cref="RelationalDialectExtensions.FormatOrderTerm"/>), so nulls are declared low for all seven stores (owner
    /// decision O4).
    /// </summary>
    public WindowSupport Window => _window ??= new WindowSupport(JudgesOrder, NullPlacement.Low);
    private WindowSupport? _window;
    public bool SupportsProjection => true;

    bool IDataTargetLifecycle.ProvisionConsent => _bindingPlan.BaseSchemaPolicy.AllowProductionDdl;

    public DataLifecycleSteps? VariantLifecycle(ContainerName container) => new(
        Validate: (_, ct) => ValidateTarget(container, ct),
        Provision: (_, ct) => ProvisionTarget(container, ct),
        Verify: (_, ct) => VerifyTarget(container, ct));

    public ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct) =>
        IdentityIsStoreGenerated(_binding.BaseContainer, ct);

    public ValueTask<bool> IdentityIsStoreGenerated(ContainerName container, CancellationToken ct) =>
        _bindingPlan.IdentityIsStoreGenerated(container, DescribeTable, _services, ct);

    private sealed class FastCountFacet(RelationalStore<TEntity, TKey> store) : IFastCount<TEntity, TKey>
    {
        public bool IsApproximate => true;
        public Task<CountResult> CountFast(Filter? filter, ContainerName container, CancellationToken ct = default)
            => store.CountFastCore(filter, container, ct);
    }

    private sealed class FastClearFacet(RelationalStore<TEntity, TKey> store) : IFastClear
    {
        public Task<long?> ClearFast(ContainerName container, CancellationToken ct = default)
            => store.ClearFastCore(container, ct);
    }

    private sealed class PartialWriteFacet(RelationalStore<TEntity, TKey> store) : IPartialWrite<TEntity, TKey>
    {
        public Task<bool> Patch(
            RecordKey<TKey> key,
            IReadOnlyDictionary<string, object?> members,
            Filter? guard,
            ContainerName container,
            CancellationToken ct = default)
            => store.PatchCore(key, members, guard, container, ct);
    }

    private sealed class LexicalFacet(RelationalStore<TEntity, TKey> store) : ILexicalStore<TEntity, TKey>
    {
        public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
            LexicalQuery query, Filter? scope, ContainerName container, CancellationToken ct = default)
            => store.SearchCore(query, scope, container, ct);

        public Task<long> Rebuild(ContainerName container, CancellationToken ct = default)
            => store.RebuildCore(container, ct);

        public Task<LexicalIndexStatus> Status(ContainerName container, CancellationToken ct = default)
            => store.StatusCore(container, ct);
    }

    // --------------------------------------------------------- IDataStore<TEntity, TKey>

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ReadById(session, route, key.Identity, ct).ConfigureAwait(false);
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "write");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await RelationalGuardedWrite.SaveOne(this, session, route, record, ct).ConfigureAwait(false);
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "remove");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var parameters = BindIdentityParameters(route, key.Identity);
        return await ExecuteNonQuery(session, route.DeleteByIdSql, parameters, ct).ConfigureAwait(false) > 0;
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var sql = $"SELECT {route.SelectList} FROM {route.QualifiedTable.Quoted} {route.StableOrder}";

        await using var session = await OpenSession(ct).ConfigureAwait(false);
        using var command = CreateCommand(session, sql, parameters: null);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            yield return route.Bound.HydrateRecord(reader);
        }
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.SchemaOrAdmin, "fast remove");
        if (route.Bound.Columns is { } columns)
            throw new NotSupportedException(columns.FastRemoveRefused());
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ExecuteNonQuery(session, route.DeleteAllSql, parameters: null, ct).ConfigureAwait(false);
    }

    // --------------------------------------------------------- IBulkRead / IBulkWrite / IBulkRemove

    int? IBulkRead<TEntity, TKey>.MaxKeys => null;

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) return [];
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var requested = keys.Select(static k => k.Identity).ToArray();
        var found = new Dictionary<TKey, StoredRecord<TEntity>>();
        await using var session = await OpenSession(ct).ConfigureAwait(false);

        foreach (var slice in IdentitySlices(route, requested, reservedParameters: 0))
        {
            var parameters = new SqlParameters();
            var identities = FormatIdentitySet(route, slice, "k", parameters);
            var sql = $"SELECT {route.SelectList} FROM {route.QualifiedTable.Quoted} WHERE {identities}";
            foreach (var record in await QueryRecords(session, route, sql, parameters, ct).ConfigureAwait(false))
                found[record.Entity.Id] = record;
        }

        return requested.Select(id => found.TryGetValue(id, out var record) ? record : null).ToArray();
    }

    int? IBulkWrite<TEntity, TKey>.MaxItems => null;

    public Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        ContainerName container,
        CancellationToken ct) =>
        WriteManyCore(records, guard: null, container, ct);

    Task? IBulkWrite<TEntity, TKey>.WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return Dialect.Upsert is UpsertShape.OnConflict or UpsertShape.UpdateOrInsertMatching
            ? WriteManyCore(records, guard, container, ct)
            : null;
    }

    private async Task WriteManyCore(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        Filter? guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0) return;
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, guard is null ? "bulk upsert" : "guarded bulk upsert");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await RelationalBulkWriter.WriteMany(this, session, route, records, ct, guard).ConfigureAwait(false);
    }

    int? IBulkRemove<TKey>.MaxItems => null;

    public Task<int> RemoveMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct) =>
        RemoveManyCore(keys, guard: null, container, ct);

    Task<int>? IBulkRemove<TKey>.RemoveMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return RemoveManyCore(keys, guard, container, ct);
    }

    private async Task<int> RemoveManyCore(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter? guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) return 0;
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, guard is null ? "bulk remove" : "guarded bulk remove");
        var ids = keys.Select(static k => k.Identity).ToArray();
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var slices = IdentitySlices(route, ids, reservedParameters: guard is null ? 0 : 16).ToList();
        if (slices.Count == 1 || session.Transaction is not null)
        {
            var removed = 0;
            foreach (var slice in slices)
                removed += await DeleteCore(session, route, slice, guard, ct).ConfigureAwait(false);
            return removed;
        }

        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        var total = 0;
        foreach (var slice in slices)
            total += await DeleteCore(work, route, slice, guard, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return total;
    }

    // --------------------------------------------------------- IInsertOnly / IConditionalReplace / IConditionalRemove

    public async Task<bool> Insert(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await RelationalGuardedWrite.InsertOnly(this, session, route, record, ct).ConfigureAwait(false);
    }

    public async Task<bool> Replace(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(guard);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional replace");
        var write = route.Bound.Commands.Update(record.Entity);
        if (write.Values.Count == 0)
            throw new NotSupportedException(route.Bound.Columns?.NoWritableColumn()
                ?? RelationalColumnsBinding.NoWritableColumnText(typeof(TEntity).Name, route.TableName));

        var reserved = write.Values.Count + write.Identity.Count;
        var (guardSql, guardParams) = route.TranslateGuard(guard, reservedParameters: reserved, rowQualifier: route.QualifiedTable.Quoted);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await RelationalGuardedWrite.UpdateById(this, session, route, record, guardSql, guardParams, ct)
            .ConfigureAwait(false) == 1;
    }

    public async Task<bool> Remove(
        RecordKey<TKey> key,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "conditional remove");
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await DeleteCore(session, route, [key.Identity], guard, ct).ConfigureAwait(false) == 1;
    }

    // --------------------------------------------------------- IAtomicBatch

    bool IAtomicBatch<TEntity, TKey>.ReportsItemOutcomes => true;

    public async Task<BatchResult> WriteAtomic(
        IReadOnlyList<AtomicBatchMutation<TEntity, TKey>> mutations,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutations);
        if (mutations.Count == 0)
            return new BatchResult(0, 0, 0)
            {
                Atomicity = BatchAtomicity.Atomic,
                Items = Array.Empty<BatchItemResult>(),
                HasCompleteItemOutcomes = true
            };

        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "batch");

        if (route.Bound.Columns is not null)
        {
            foreach (var mutation in mutations)
            {
                if (mutation.Record?.Entity is { } entity)
                    _ = route.Bound.RouteOf(entity);
            }
        }

        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);

        var outcomes = new List<BatchItemResult>(mutations.Count);
        var added = 0;
        var updated = 0;
        var deleted = 0;

        for (var i = 0; i < mutations.Count; i++)
        {
            var m = mutations[i];
            switch (m.Operation)
            {
                case BatchOperation.Add:
                    await RelationalGuardedWrite.SaveOne(this, work, route, m.Record!, ct, m.Guard).ConfigureAwait(false);
                    added++;
                    outcomes.Add(new BatchItemResult(i, m.Operation, BatchItemOutcome.Applied));
                    break;
                case BatchOperation.Update:
                    await RelationalGuardedWrite.SaveOne(this, work, route, m.Record!, ct, m.Guard).ConfigureAwait(false);
                    updated++;
                    outcomes.Add(new BatchItemResult(i, m.Operation, BatchItemOutcome.Applied));
                    break;
                case BatchOperation.Delete:
                {
                    var count = await DeleteCore(work, route, [m.Key.Identity], m.Guard, ct).ConfigureAwait(false);
                    deleted += count;
                    outcomes.Add(new BatchItemResult(
                        i,
                        m.Operation,
                        count == 0 ? BatchItemOutcome.Missing : BatchItemOutcome.Applied));
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(mutations), m.Operation, "Unsupported atomic batch operation.");
            }
        }

        await tx.Commit(ct).ConfigureAwait(false);
        return new BatchResult(added, updated, deleted)
        {
            Atomicity = BatchAtomicity.Atomic,
            Items = outcomes,
            HasCompleteItemOutcomes = true
        };
    }

    // --------------------------------------------------------- IFastClear / IPartialWrite facets

    private async Task<long?> ClearFastCore(ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        if (route.Bound.Columns is { } columns)
            throw new NotSupportedException(columns.FastRemoveRefused());
        SourcePlan.Demand(DataOperationEffect.SchemaOrAdmin, "fast remove");
        var sql = _bindingPlan.FastClear?.Clear(route.QualifiedTable, route.Container).Text ?? route.FastClearSql;
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await ExecuteNonQuery(session, sql, parameters: null, ct).ConfigureAwait(false);
        return -1;
    }

    private async Task<bool> PatchCore(
        RecordKey<TKey> key,
        IReadOnlyDictionary<string, object?> members,
        Filter? guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(members);

        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "patch");
        if (members.Count == 0)
        {
            await using var checkSession = await OpenSession(ct).ConfigureAwait(false);
            return await ExistsById(checkSession, route, key.Identity, ct).ConfigureAwait(false);
        }

        var compiledPatch = route.GetOrCompilePatchSet(members);
        var parameters = new SqlParameters();
        var prefix = Dialect.ParameterPrefix();

        for (var i = 0; i < compiledPatch.Members.Count; i++)
        {
            var m = compiledPatch.Members[i];
            var rawVal = members.FirstOrDefault(kv => string.Equals(kv.Key, m.MemberName, StringComparison.OrdinalIgnoreCase)).Value;
            object? paramVal;
            if (m.SerializeAsJson)
            {
                paramVal = _bindingPlan.Structured.Serialize(rawVal);
            }
            else if (m.DirectBinding is { } direct)
            {
                var encoded = direct.Encode(rawVal);
                paramVal = m.IsColumnsLayout ? encoded : Dialect.EncodeScalar(encoded);
            }
            else if (_bindingPlan.JsonPaths is { PatchBindsTypedScalars: true })
            {
                paramVal = rawVal switch
                {
                    Guid g => g.ToString("D", CultureInfo.InvariantCulture),
                    DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
                    _ => ComparableScalarEncoding.EncodeComparand(rawVal)
                };
            }
            else
            {
                paramVal = Dialect.EncodeScalar(rawVal);
            }
            parameters.Add($"patch_{i}", paramVal);
        }

        BindIdentityParameters(route, key.Identity, parameters);

        string? guardSql = null;
        if (guard is not null)
        {
            var (gSql, gParams) = route.TranslateGuard(guard, reservedParameters: parameters.Count, rowQualifier: route.QualifiedTable.Quoted);
            AddPositionalParameters(parameters, gParams, "p");
            guardSql = gSql;
        }

        var sql = $"UPDATE {route.QualifiedTable.Quoted} SET {compiledPatch.SetSql} WHERE {route.IdentityPredicate}" +
                  (guardSql is null ? string.Empty : $" AND ({guardSql})");

        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false) == 1;
    }

    // --------------------------------------------------------- IStoreInstructionExecutor<TEntity>

    public async Task<TResult> Execute<TResult>(Instruction instruction, ContainerName container, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        switch (instruction.Name)
        {
            case DataInstructions.SchemaInvestigate:
                SourcePlan.Demand(DataOperationEffect.Read, "schema investigation");
                return (TResult)(object)await InvestigateCore(container, ct).ConfigureAwait(false);
            case DataInstructions.EnsureCreated:
            case RelationalInstructions.SchemaEnsureCreated:
            {
                await EnsureRoute(container, ct).ConfigureAwait(false);
                await _binding.VariantNode(container).Ready(ct).ConfigureAwait(false);
                return (TResult)(object)true;
            }
            case DataInstructions.Clear:
            case RelationalInstructions.SchemaClear:
            {
                var route = await EnsureRoute(container, ct).ConfigureAwait(false);
                SourcePlan.Demand(DataOperationEffect.Write, "clear");
                await using var session = await OpenSession(ct).ConfigureAwait(false);
                var count = await ExecuteNonQuery(session, route.DeleteAllSql, parameters: null, ct).ConfigureAwait(false);
                return (TResult)(object)count;
            }
            case RelationalInstructions.SchemaValidate:
            {
                var route = await EnsureRoute(container, ct).ConfigureAwait(false);
                await _binding.VariantNode(container).Ready(ct).ConfigureAwait(false);
                var validation = await ValidateSchema(route, ct).ConfigureAwait(false);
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

    // --------------------------------------------------------- Shared Execution Helpers

    internal ValueTask<RelationalRoutePlan<TEntity, TKey>> EnsureRoute(ContainerName container, CancellationToken ct)
    {
        if (_bindingPlan.DeclaredMapping is not null && _bindingPlan.HasPartitionRefusal(container))
            throw new NotSupportedException(
                $"Explicit {ProviderName} map '{_bindingPlan.DeclaredMapping.Id}' pins one physical container and cannot accept an ambient partition.");

        if (_bindingPlan.EffectiveLayout != StorageLayout.Columns)
        {
            var bound = _bindingPlan.CurrentBound!;
            return ValueTask.FromResult(GetOrCompileVariant(container, bound));
        }

        return EnsureColumnsRoute(container, ct);
    }

    private async ValueTask<RelationalRoutePlan<TEntity, TKey>> EnsureColumnsRoute(ContainerName container, CancellationToken ct)
    {
        var bound = await _bindingPlan.EnsureBound(container, DescribeTable, _services, ct).ConfigureAwait(false);
        return GetOrCompileVariant(container, bound);
    }

    private RelationalRoutePlan<TEntity, TKey> GetOrCompileVariant(
        ContainerName container,
        RelationalBoundModel<TEntity, TKey> bound) =>
        _binding.VariantNode(container).Slot(_ =>
            RelationalStatementCompiler.Compile(_bindingPlan, bound, container, _schema));

    internal async Task<StoredRecord<TEntity>?> ReadById(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        TKey id,
        CancellationToken ct)
    {
        var parameters = BindIdentityParameters(route, id);
        var records = await QueryRecords(session, route, route.GetByIdSql, parameters, ct).ConfigureAwait(false);
        return records.Count == 0 ? null : records[0];
    }

    internal async Task<bool> ExistsById(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        TKey id,
        CancellationToken ct)
    {
        var parameters = BindIdentityParameters(route, id);
        var value = await ExecuteScalar(session, route.ExistsByIdSql, parameters, ct).ConfigureAwait(false);
        return value is not null && value is not DBNull;
    }

    private static SqlParameters BindIdentityParameters(
        RelationalRoutePlan<TEntity, TKey> route,
        TKey id,
        SqlParameters? target = null)
    {
        var parameters = target ?? new SqlParameters();
        var identity = route.Bound.Commands.Get(id).Identity;
        for (var i = 0; i < identity.Count; i++)
            parameters.Add($"k{i}", route.Bound.Parameter(identity[i]));
        return parameters;
    }

    private async Task<int> DeleteCore(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<TKey> ids,
        Filter? guard,
        CancellationToken ct)
    {
        var parameters = new SqlParameters();
        var identities = FormatIdentitySet(route, ids, "d", parameters);
        string sql;
        if (guard is null)
        {
            sql = $"DELETE FROM {route.QualifiedTable.Quoted} WHERE {identities}";
        }
        else
        {
            var (condition, conditionValues) = route.TranslateGuard(guard, reservedParameters: parameters.Count, rowQualifier: route.QualifiedTable.Quoted);
            AddPositionalParameters(parameters, conditionValues, "p");
            sql = condition == "1=1"
                ? $"DELETE FROM {route.QualifiedTable.Quoted} WHERE {identities}"
                : $"DELETE FROM {route.QualifiedTable.Quoted} WHERE ({identities}) AND ({condition})";
        }

        return await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
    }

    internal IRelationalDdlSession CreateDdlSession() =>
        _context.CreateDdlSession is { } custom
            ? custom()
            : new RelationalDdlSession(_route, _connector, _transactions, Dialect);

    private IEnumerable<IReadOnlyList<TKey>> IdentitySlices(
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<TKey> ids,
        int reservedParameters)
    {
        if (ids.Count > 1 &&
            route.Bound.IdentityRoots.Count == 1 &&
            _bindingPlan.SetParameter is { } setParam &&
            setParam.CanBind(route.Mapping.Identity.Parts[0].PhysicalType))
        {
            return [ids];
        }

        var width = Math.Max(1, route.Bound.IdentityRoots.Count);
        var storeMax = _bindingPlan.MaxParameters is { } limit
            ? Math.Max(1, (limit - reservedParameters) / width)
            : int.MaxValue;
        var cap = route.Bound.IdentityRoots.Count > 1 ? 500 : 1000;
        var size = Math.Max(1, Math.Min(cap, storeMax));
        return ids.Chunk(size);
    }

    private string FormatIdentitySet(
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<TKey> ids,
        string prefix,
        SqlParameters parameters)
    {
        if (ids.Count > 1 &&
            route.Bound.IdentityRoots.Count == 1 &&
            _bindingPlan.SetParameter is { } setParam &&
            setParam.CanBind(route.Mapping.Identity.Parts[0].PhysicalType))
        {
            var keys = new object?[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                keys[index] = route.Bound.Parameter(route.Bound.Commands.Get(ids[index]).Identity.Single());
            var paramIndex = 0;
            var column = new SqlOperand(Dialect.QuoteIdent(route.Bound.IdentityRoots[0]));
            var paramPrefix = Dialect.ParameterPrefix();
            if (setParam.MemberOf(column, keys, negate: false, value =>
                {
                    var name = $"{prefix}set_{paramIndex++}";
                    parameters.Add(name, value);
                    return $"{paramPrefix}{name}";
                }) is { } native)
            {
                return native;
            }
        }

        var predicates = new string[ids.Count];
        var sigil = Dialect.ParameterPrefix();
        for (var index = 0; index < ids.Count; index++)
        {
            var identity = route.Bound.Commands.Get(ids[index]).Identity;
            var clauses = new List<string>(identity.Count);
            for (var p = 0; p < identity.Count; p++)
            {
                var name = $"{prefix}{index}_{p}";
                parameters.Add(name, route.Bound.Parameter(identity[p]));
                clauses.Add($"{Dialect.QuoteIdent(identity[p].Binding.PhysicalPath.Name)} = {sigil}{name}");
            }
            predicates[index] = "(" + string.Join(" AND ", clauses) + ")";
        }
        return "(" + string.Join(" OR ", predicates) + ")";
    }

    internal static SqlParameters PositionalParameters(IReadOnlyList<object?> values, string prefix = "p")
    {
        var parameters = new SqlParameters();
        AddPositionalParameters(parameters, values, prefix);
        return parameters;
    }

    internal static void AddPositionalParameters(SqlParameters parameters, IReadOnlyList<object?> values, string prefix = "p")
    {
        for (var index = 0; index < values.Count; index++)
            parameters.Add($"{prefix}{index}", values[index]);
    }

    internal object? NormalizeParam(object? value) =>
        value is null or DBNull or ISqlParameterValue ? value : Dialect.Bind(value, value.GetType());

    internal async ValueTask<RelationalTransactionManager.Turn> EnterTransactionTurn(CancellationToken ct) =>
        _transactions.CurrentUnit(_route.UnitKey) is { } unit
            ? await unit.Enter(ct).ConfigureAwait(false)
            : default;

    internal async Task<RelationalSession> OpenSession(CancellationToken ct)
    {
        if (_transactions.CurrentUnit(_route.UnitKey) is { } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            return new RelationalSession(
                unit.Connection,
                unit.Transaction,
                ownedConnection: false,
                inCallerTransaction: true,
                turn: turn);
        }

        var connection = await _connector.Open(_route, ConnectionUse.Shared, ct).ConfigureAwait(false);
        return new RelationalSession(connection, transaction: null, ownedConnection: true, inCallerTransaction: false);
    }

    internal Task<RelationalSession> OpenReadOnlySession(CancellationToken ct) =>
        RelationalReadOnlySession.Open(_route, _connector, Dialect, _transactions, NormalizeParam, ct);

    internal async ValueTask<RelationalOperationTransaction> BeginOperationTransaction(
        RelationalSession session,
        bool immediate,
        CancellationToken ct)
    {
        if (session.Transaction is not null)
        {
            if (_bindingPlan.Savepoints is not { } savepoints)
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

        var tx = await _connector.BeginTransaction(session.Connection, immediate, ct).ConfigureAwait(false);
        return new RelationalOperationTransaction(
            session.Connection,
            tx,
            Dialect,
            ownedTransaction: true,
            savepoint: null);
    }

    internal Task<int> ExecuteNonQuery(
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

    internal Task<object?> ExecuteScalar(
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

    internal Task<long> ExecuteScalarInt64(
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

    internal async Task<List<(bool Applied, object? ReturnedKey)>> ExecuteBatchReturning(
        RelationalSession session,
        string batchSql,
        SqlParameters parameters,
        int expectedStatements,
        CancellationToken ct)
    {
        using var command = CreateCommand(session, batchSql, parameters);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var outcomes = new List<(bool Applied, object? ReturnedKey)>(expectedStatements);
        for (var i = 0; i < expectedStatements; i++)
        {
            var applied = await reader.ReadAsync(ct).ConfigureAwait(false);
            var key = applied ? reader.GetValue(0) : null;
            outcomes.Add((applied, key));
            if (i + 1 < expectedStatements)
                await reader.NextResultAsync(ct).ConfigureAwait(false);
        }
        return outcomes;
    }

    internal Task<List<TEntity>> QueryEntities(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        QueryEntities(session, route.Bound.Hydrate, sql, parameters, ct);

    internal Task<List<TEntity>> QueryEntities(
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

    internal Task<List<StoredRecord<TEntity>>> QueryRecords(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        string sql,
        SqlParameters? parameters,
        CancellationToken ct) =>
        AdoCommands.QueryEntities(
            session.Connection,
            sql,
            parameters,
            session.Transaction,
            route.Bound.HydrateRecord,
            ct,
            maxRows: null,
            cancelAtBound: false,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil,
            NormalizeParam);

    private DbCommand CreateCommand(RelationalSession session, string sql, SqlParameters? parameters)
    {
        var command = (DbCommand)session.CreateCommand();
        var rewritten = parameters is null
            ? sql
            : parameters.Bind(command, sql, Dialect.ParameterPrefix(), Dialect.StripParameterSigil, NormalizeParam);
        command.CommandText = rewritten;
        return command;
    }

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

    private void ValidateRawRead(string sql, bool isPredicateFragment)
    {
        var inUnit = _transactions.CurrentUnit(_route.UnitKey) is not null;
        if (string.IsNullOrEmpty(Dialect.ReadOnlyBegin) ||
            (inUnit && string.IsNullOrEmpty(Dialect.ReadOnlyEnd)))
        {
            RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
            return;
        }

        RawSql.RequireSingleStatement(sql);
        if (isPredicateFragment)
            RawSql.RequireBalancedParentheses(sql);
    }
}
