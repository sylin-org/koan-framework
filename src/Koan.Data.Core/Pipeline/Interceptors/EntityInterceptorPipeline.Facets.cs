using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Transfers;

namespace Koan.Data.Core;

internal sealed partial class EntityInterceptorPipeline<TEntity, TKey> :
    ILexicalSearchRepository<TEntity, TKey>,
    ITransferRows<TEntity, TKey>
{
    // --- lexical facet ---

    private const string LexicalSearchOperation = "entity lexical search";
    private const string LexicalRebuildOperation = "entity lexical rebuild";
    private const string LexicalStatusOperation = "entity lexical status";

    private FilterSupport? _lexicalScopeSupport;

    public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search(LexicalQuery query, Filter? scope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lexical = RequireLexical();
        if (scope is not null && FilterSplitter.Split(scope, LexicalScopeSupport(), typeof(TEntity)).Residual is not null)
            throw new NotSupportedException(
                $"A lexical search of {typeof(TEntity).Name} runs its scope in the store, and provider '{_sourcePlan.Adapter}' " +
                "cannot run all of this one. Compare the entity's own fields with values, or read the matches and judge them yourself.");
        await using var operationScope = await Guard(DataOperationEffect.Read, LexicalSearchOperation, ct);
        var managed = ReadScopeFilter(operationScope.Scope);
        var effective = scope is null ? managed : managed is null ? scope : Filter.All(scope, managed);
        return await lexical.Search(query, effective, ct);
    }

    public async Task<long> Rebuild(CancellationToken ct = default)
    {
        var lexical = RequireLexical();
        await using var operationScope = await Guard(DataOperationEffect.SchemaOrAdmin, LexicalRebuildOperation, ct);
        return await lexical.Rebuild(ct);
    }

    public async Task<LexicalIndexStatus> Status(CancellationToken ct = default)
    {
        var lexical = RequireLexical();
        await using var operationScope = await Guard(DataOperationEffect.Read, LexicalStatusOperation, ct);
        return await lexical.Status(ct);
    }

    /// <summary>What the store can run of a search's scope: the adapter's own filter support, a type-plane constant read
    /// once, since the pipeline's scope support is only inspected for an entity a managed scope could reach.</summary>
    private FilterSupport LexicalScopeSupport() =>
        _lexicalScopeSupport ??= DataCaps.Describe(_inner, _inner.GetType().Name).Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;

    private ILexicalSearchRepository<TEntity, TKey> RequireLexical()
    {
        if (Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Lexical is null)
            throw new NotSupportedException(
                $"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the entity or string properties to search.");
        if (!DataCaps.Describe(_inner, _inner.GetType().Name).Has(DataCaps.Query.Lexical) ||
            _inner is not ILexicalSearchRepository<TEntity, TKey> lexical)
            throw new NotSupportedException(
                $"{typeof(TEntity).Name} declares [Searchable] properties, but route '{_sourcePlan.Source}' on provider " +
                $"'{_sourcePlan.Adapter}' does not declare '{DataCaps.Query.Lexical.Id}'.");
        return lexical;
    }

    // --- transfer rows (DATA-0155) ---

    bool ITransferRows<TEntity, TKey>.HasDeleteOverride => _deleteOverride is not null;

    async Task<IReadOnlySet<TKey>> ITransferRows<TEntity, TKey>.Marked(IReadOnlyList<TKey> ids, CancellationToken ct)
    {
        if (_deleteOverride is not { } mark || ids.Count == 0) return new HashSet<TKey>();
        await using var operation = await Guard(DataOperationEffect.Read, "entity transfer marked read", ct);
        var marked = Filter.All(
            Filter.In(_idField, ids.Cast<object?>().ToList()),
            Filter.On(FieldPath.Of(mark.Field), FilterOperator.Eq, FilterValue.Of(mark.OnDeleteValue)));
        var scope = ReadScopeFilter(operation.Scope);
        var rows = await RequireQuery().Query(
            QueryDefinition.All.Where(scope is null ? marked : Filter.All(marked, scope)), ct);
        return rows.Items.Select(static row => row.Id).ToHashSet();
    }

    async Task<int> ITransferRows<TEntity, TKey>.UpsertMarked(IReadOnlyList<TEntity> rows, CancellationToken ct)
    {
        var mark = _deleteOverride
            ?? throw new InvalidOperationException($"'{typeof(TEntity).Name}' has no delete override to mark rows with.");
        await using var operation = await Guard(DataOperationEffect.Write, "entity transfer marked write", ct);
        var overrides = new Dictionary<string, object?>(StringComparer.Ordinal) { [mark.Field] = mark.OnDeleteValue };
        var values = CurrentManagedValues(operation.Scope);
        var transformContext = TransformContextFor(operation.Scope);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            WritePlanFor(row).ApplyAll(row);
            var payload = WritePayload(row, in transformContext);
            try
            {
                if (values is null)
                    using (ManagedFieldWriteScope.EnterOverrides(overrides)) await _inner.Upsert(payload, ct);
                else
                    using (ManagedFieldWriteScope.Enter(values, overrides)) await _inner.Upsert(payload, ct);
            }
            catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }
        }
        return rows.Count;
    }

    async Task<int> ITransferRows<TEntity, TKey>.Purge(IReadOnlyList<TKey> ids, CancellationToken ct)
    {
        await using var operation = await Guard(DataOperationEffect.Write, "entity transfer purge", ct);
        return await PhysicalDeleteMany(ids, ReadScopeFilter(operation.Scope), ct);
    }

    // --- instructions ---

    public async Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        var effect = instruction.EffectiveEffect();
        if (typeof(IRequiresLifecycleEnforcement).IsAssignableFrom(typeof(TEntity)) &&
            instruction.Name != DataInstructions.EnsureCreated && effect != DataOperationEffect.Read)
            throw new NotSupportedException(
                $"Instruction '{instruction.Name}' is unavailable for '{typeof(TEntity).Name}' because it could bypass required lifecycle enforcement. " +
                "Use the entity's guarded domain operation instead.");
        _sourcePlan.Demand(effect, "entity instruction");
        // Schema investigation reads catalog metadata only and never a row (DATA-0183), so a scoped Entity can answer it.
        if (!_scope.IsEmpty && instruction.Name != DataInstructions.EnsureCreated &&
            instruction.Name != DataInstructions.SchemaInvestigate)
        {
            _ = _scope.Bind("entity instruction");
            throw new NotSupportedException(
                $"Instruction '{instruction.Name}' cannot preserve the compiled scope guarantee for " +
                $"entity '{typeof(TEntity).Name}'. Use the Entity query/write surface, or model a genuine " +
                "control-plane entity as host-scoped.");
        }
        var carriesRows = !InstructionCarriesNoRows(instruction.Name);
        if (instruction.Name == DataInstructions.Clear)
        {
            // Clear means DeleteAll. It refuses under an active scope first, as every opaque instruction does, rather
            // than silently narrowing; lowered, it inherits DeleteAll's write effect, remove Lifecycle and bounded pages
            // instead of the adapter's table wipe (NK-046, NK-101).
            GuardRawAgainstActiveScope(_scope.Bind("entity instruction"));
            // A soft-delete entity outside its hiding scope (WithDeleted) would be re-soft-deleted page after page
            // without end (NK-100), and a wipe would bypass the override; Clear is refused for it instead.
            if (_deleteOverride is not null)
                throw new NotSupportedException(
                    $"Instruction '{instruction.Name}' cannot clear '{typeof(TEntity).Name}', whose deletes are overridden " +
                    $"(soft delete). Use {typeof(TEntity).Name}.RemoveAll() to soft-remove visible rows, or hard-delete rows explicitly.");
            var cleared = await DeleteAll(ct);
            return cleared is TResult typed
                ? typed
                : (TResult)Convert.ChangeType(cleared, typeof(TResult), System.Globalization.CultureInfo.InvariantCulture);
        }
        // Schema investigation never runs readiness (DATA-0183, ruling Q4): legacy readiness can provision a table or a
        // file, and a Columns binding's readiness would throw its refusals instead of reporting them.
        await using var operationScope = await Guard(
            effect,
            instruction.Name == DataInstructions.SchemaInvestigate
                ? SchemaInvestigateOperation
                : carriesRows ? "entity instruction" : SchemaInstructionOperation,
            ct,
            ensureReadiness: instruction.Name != DataInstructions.SchemaInvestigate);
        // Opaque instructions carry no framework predicate, so they fail closed under any active managed or read scope
        // (soft delete, data axes, request row filters), exactly as QueryRaw does (NK-046).
        if (carriesRows) GuardRawAgainstActiveScope(operationScope.Scope);
        if (_inner is IInstructionExecutor<TEntity> exec)
            return await exec.Execute<TResult>(instruction, ct);
        throw new NotSupportedException($"Repository for {typeof(TEntity).Name} does not support instruction '{instruction.Name}'.");
    }

    /// <summary>Instructions that provision or inspect schema and read or change no rows.</summary>
    private static bool InstructionCarriesNoRows(string name) =>
        name is DataInstructions.EnsureCreated or RelationalInstructions.SchemaEnsureCreated or RelationalInstructions.SchemaValidate
            or DataInstructions.SchemaInvestigate;

    // --- analytics (DATA-0128): an aggregate is a read, so it carries the same read scope as Query ---

    /// <summary>
    /// Compose what <see cref="IAnalyticsQueryExecutor{TEntity}.ExecuteAnalytics(AnalyticsQuestion, IReadOnlyDictionary{string, object?}?, int?, Filter?, CancellationToken)"/> would run now: the adapter that owns the mapping and dialect writes
    /// the SQL, and the caller's folded read scope (segmentation, managed equality, read-filter contributors such as
    /// soft delete, data axes and Web row filters) is ANDed into its predicate. The pipeline adds no words of its own.
    /// </summary>
    bool IAnalyticsQueryComposer<TEntity>.TryCompose(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        out AnalyticsSql sql,
        out string? corrective)
        => ((IAnalyticsQueryComposer<TEntity>)this).TryCompose(question, parameterValues, scope: null, out sql, out corrective);

    bool IAnalyticsQueryComposer<TEntity>.TryCompose(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
    {
        _sourcePlan.Demand(DataOperationEffect.Read, "entity analytics compose");
        var effective = Filter.And(ReadScopeFilter(_scope.Bind("entity analytics compose")), scope);
        return TryComposeScoped(question, parameterValues, effective, out sql, out corrective);
    }

    Task<object?> IAnalyticsQueryExecutor<TEntity>.ExecuteAnalytics(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        int? rowLimit,
        CancellationToken ct)
        => ExecuteAnalyticsCore(question, parameterValues, rowLimit, callerScope: null, ct);

    Task<object?> IAnalyticsQueryExecutor<TEntity>.ExecuteAnalytics(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        int? rowLimit,
        Filter? scope,
        CancellationToken ct)
        => ExecuteAnalyticsCore(question, parameterValues, rowLimit, scope, ct);

    private async Task<object?> ExecuteAnalyticsCore(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        int? rowLimit,
        Filter? callerScope,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity analytics", ct);
        var scope = Filter.And(ReadScopeFilter(operationScope.Scope), callerScope);
        if (!TryComposeScoped(question, parameterValues, scope, out var sql, out var corrective))
            throw new NotSupportedException(corrective ?? "The store cannot answer this question honestly.");
        if (_inner is not IInstructionExecutor<TEntity> executor)
            throw new NotSupportedException(
                $"The store for '{typeof(TEntity).Name}' does not execute aggregate asks; analytics cannot run there.");
        // The composed SQL carries the scope it was composed under and runs inside the same guard, so it is not the
        // opaque caller SQL the instruction gate refuses. LIMIT follows the composers' shared contract: they leave it
        // off so the execution layer can add the cap.
        var text = rowLimit is { } limit ? $"{sql.Text} LIMIT {limit}" : sql.Text;
        var instruction = question.GroupMember is null
            ? InstructionSql.Scalar(text, DataOperationEffect.Read, sql.Parameters)
            : InstructionSql.Query(text, DataOperationEffect.Read, sql.Parameters);
        return await executor.Execute<object?>(instruction, ct);
    }

    async Task<IAsyncDisposable?> IAnalyticsQueryExecutor<TEntity>.TryEnterProjection(
        string operation,
        CancellationToken ct)
    {
        var operationScope = await Guard(DataOperationEffect.Read, operation, ct);
        if (FoldReadScope(operationScope.Scope) is null
            && string.IsNullOrEmpty(EntityContext.Current?.Partition)
            && operationScope.Scope.IsEmpty)
        {
            return operationScope;
        }
        await operationScope.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    private bool TryComposeScoped(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
    {
        if (_inner is IAnalyticsQueryComposer<TEntity> composer)
            return composer.TryCompose(question, parameterValues, scope, out sql, out corrective);
        sql = null!;
        corrective =
            "Analytics questions need a record store that can compose aggregate asks. " +
            $"This entity is routed to '{_inner.GetType().Name}', which offers none. " +
            "Reference a relational connector (for example Sylin.Koan.Data.Connector.Sqlite) for the entity's store.";
        return false;
    }
}
