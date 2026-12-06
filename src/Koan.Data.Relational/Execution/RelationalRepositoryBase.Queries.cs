using System.Collections.Frozen;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    public async Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await QueryCore(session, plan, query, ct).ConfigureAwait(false);
    }

    public async Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        var (where, values) = Where(plan, query.Filter, rowQualifier: plan.QualifiedTable);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (query.CountStrategy == CountStrategy.Fast &&
            where is null &&
            await TryFastCount(session, plan, ct).ConfigureAwait(false) is { } fast)
            return fast;

        return CountResult.Exact(await CountExactCore(session, plan, where, values, ct).ConfigureAwait(false));
    }

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (maxCandidates <= 0) throw new ArgumentOutOfRangeException(nameof(maxCandidates));
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        var bounded = query with { Page = 1, PageSize = checked(maxCandidates + 1), CountStrategy = null };
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var result = await QueryCore(session, plan, bounded, ct).ConfigureAwait(false);
        if (!result.PaginationHandled || !result.SortFullyHandled(bounded))
            throw new NotSupportedException(
                $"{ProviderName} bounded candidates require a fully provider-handled order and page.");
        var exceeded = result.Items.Count > maxCandidates;
        return new BoundedQueryResult<TEntity>(
            exceeded ? result.Items.Take(maxCandidates).ToArray() : result.Items,
            result.Items.Count,
            exceeded);
    }

    public async Task<RepositoryQueryResult<TEntity>> QueryRaw(
        string query,
        object? parameters,
        QueryDefinition shaping,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException($"A {ProviderName} predicate is required.", nameof(query));
        ArgumentNullException.ThrowIfNull(shaping);
        var trimmed = query.TrimStart();
        var full = trimmed.StartsWith("select", StringComparison.OrdinalIgnoreCase) &&
                   (trimmed.Length == 6 || char.IsWhiteSpace(trimmed[6]));
        ValidateRawRead(query, isPredicateFragment: !full);

        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        var paged = shaping.HasPagination;
        var sql = full
            ? query
            : $"SELECT {plan.Select} FROM {FromTable(plan)} WHERE ({query}) {StableOrder(plan)}" +
              (paged ? " " + Dialect.PageClause(shaping.EffectiveOffset(), shaping.EffectivePageSize()) : string.Empty);

        await using var session = await OpenReadOnlySession(ct).ConfigureAwait(false);
        var items = await QueryEntities(
            session,
            plan,
            sql,
            SqlParameters.FromObject(parameters),
            ct).ConfigureAwait(false);
        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            PaginationHandled = paged && !full,
            CountExecution = CountExecutionKind.None
        };
    }

    public async Task<CountResult> CountRaw(string query, object? parameters, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException($"A {ProviderName} predicate is required.", nameof(query));
        ValidateRawRead(query, isPredicateFragment: true);

        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenReadOnlySession(ct).ConfigureAwait(false);
        var sql = $"SELECT {Dialect.CountExpression()} FROM {FromTable(plan)} WHERE ({query})";
        var count = await ExecuteScalarInt64(
            session,
            sql,
            SqlParameters.FromObject(parameters),
            ct).ConfigureAwait(false);
        return CountResult.Exact(count);
    }

    protected virtual Task<CountResult?> TryFastCount(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct) => Task.FromResult<CountResult?>(null);

    protected async Task<RepositoryQueryResult<TEntity>> QueryCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        QueryDefinition query,
        CancellationToken ct)
    {
        var (where, values) = Where(plan, query.Filter, rowQualifier: plan.QualifiedTable);
        var (order, handledSort) = Order(plan, query.Sort);
        var sortComplete = query.Sort.Count == 0 || handledSort.Count == query.Sort.Count;
        var paged = query.HasPagination && sortComplete;
        var projection = query.Select is { Count: > 0 }
            ? plan.TryBuildProjection(query.Select, Dialect is IRelationalJsonPaths { MaxDepth: > 1 })
            : null;
        var selectClause = projection?.SelectClause ?? plan.Select;
        var sql = $"SELECT {selectClause} FROM {FromTable(plan)}" +
                  (where is null ? string.Empty : $" WHERE {where}") +
                  $" {order}" +
                  (paged ? " " + Dialect.PageClause(query.EffectiveOffset(), query.EffectivePageSize()) : string.Empty);
        var items = projection is not null
            ? await QueryEntities(session, projection.Hydrate, sql, PositionalParameters(values), ct).ConfigureAwait(false)
            : await QueryEntities(session, plan, sql, PositionalParameters(values), ct).ConfigureAwait(false);
        long? total = null;
        if (query.CountStrategy is not null)
            total = paged
                ? await CountExactCore(session, plan, where, values, ct).ConfigureAwait(false)
                : items.Count;
        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            FilterHandled = query.Filter is not null,
            TotalCount = total,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            SortHandled = handledSort,
            PaginationHandled = paged,
            ProjectionHandled = projection is not null,
            IsEstimate = false
        };
    }

    protected Task<long> CountExactCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        string? where,
        IReadOnlyList<object?> values,
        CancellationToken ct)
    {
        var sql = $"SELECT {Dialect.CountExpression()} FROM {FromTable(plan)}" +
                  (where is null ? string.Empty : $" WHERE {where}");
        return ExecuteScalarInt64(session, sql, PositionalParameters(values), ct);
    }

    protected (string? Sql, IReadOnlyList<object?> Values) Where(
        RelationalEntityPlan<TEntity, TKey> plan,
        Filter? filter,
        int reservedParameters = 0,
        string? rowQualifier = null)
    {
        if (filter is null) return (null, []);
        var (walked, spelling) = SqlFilterSpelling.Walk(
            filter,
            typeof(TEntity),
            (lowered, unmovable) => plan.CreateFilterSpelling(rowQualifier ?? plan.QualifiedTable, lowered, unmovable),
            reservedParameters);
        if (walked.Residual is not null)
            throw new NotSupportedException($"Filter residual '{walked.Residual}' could not be pushed down to {ProviderName}.");
        if (walked.MatchesAll) return (null, []);
        if (walked.MatchesNone) return ("1=0", []);
        return (walked.Node.Sql, spelling.Parameters);
    }

    protected (string Sql, IReadOnlySet<SortSpec> Handled) Order(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<SortSpec> sort)
    {
        if (sort.Count == 0) return (StableOrder(plan), RepositoryQueryResult<TEntity>.NoSortHandled);
        var clauses = new List<string>(sort.Count);
        var handled = new List<SortSpec>(sort.Count);
        foreach (var item in sort)
        {
            // F6 (DATA-0183): a property the row converter produces is refused, not declined, and never reaches Mapping.Use.
            if (item.Path.Members.Count != 0 &&
                plan.Columns?.RefuseMember(item.Path.Members[0].Name) is { } claimed)
                throw new NotSupportedException(claimed);

            if (item.Path.TraversesCollection || item.Aggregation != SortAggregation.None)
            {
                var term = RelationalCollectionOrder.Term(plan.Dialect, plan.Mapping, item, plan.QualifiedTable);
                if (term is null) continue;
                clauses.Add(term);
                handled.Add(item);
                continue;
            }

            try
            {
                var binding = plan.Mapping.Use(
                    MappingPath.Of(item.Path.Members.Select(static member => member.Name).ToArray()),
                    MappingConsumer.Order).Bindings.Single();
                // A Columns binding whose stored form does not order like the value is declined to the framework
                // sorter (SortHandled stays false; a paged query is then refused by the receipt validator).
                if (plan.Columns?.Traits.TryGetValue(binding.Id, out var traits) == true && !traits.Orderable)
                    continue;
                var expr = RelationalEnumOrder.Read(plan.Dialect, plan.Mapping.EntityType, binding, plan.QualifiedTable);
                clauses.Add(Dialect.FormatOrderTerm(expr, item.Desc));
                handled.Add(item);
            }
            catch (MappingValueException) { }
        }
        return clauses.Count == 0
            ? (StableOrder(plan), RepositoryQueryResult<TEntity>.NoSortHandled)
            : ("ORDER BY " + string.Join(", ", clauses), handled.ToFrozenSet());
    }

    protected string StableOrder(RelationalEntityPlan<TEntity, TKey> plan) =>
        "ORDER BY " + string.Join(", ", plan.IdentityRoots.Select(plan.Dialect.QuoteIdent));
}
