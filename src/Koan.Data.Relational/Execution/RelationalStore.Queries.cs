using System.Collections.Frozen;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Execution;

public sealed partial class RelationalStore<TEntity, TKey>
{
    public async Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await QueryCore(session, route, query, ct).ConfigureAwait(false);
    }

    public async Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var (where, values) = Where(route, query.Filter, rowQualifier: route.QualifiedTable.Quoted);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (query.CountStrategy == CountStrategy.Fast &&
            where is null &&
            await TryFastCount(session, route, ct).ConfigureAwait(false) is { } fast)
            return fast;

        return CountResult.Exact(await CountExactCore(session, route, where, values, ct).ConfigureAwait(false));
    }

    private async Task<CountResult> CountFastCore(Filter? filter, ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var (where, values) = Where(route, filter, rowQualifier: route.QualifiedTable.Quoted);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (where is null && await TryFastCount(session, route, ct).ConfigureAwait(false) is { } fast)
            return fast;
        return CountResult.Exact(await CountExactCore(session, route, where, values, ct).ConfigureAwait(false));
    }

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (maxCandidates <= 0) throw new ArgumentOutOfRangeException(nameof(maxCandidates));
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var bounded = query with { Page = 1, PageSize = checked(maxCandidates + 1), CountStrategy = null };
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var result = await QueryCore(session, route, bounded, ct).ConfigureAwait(false);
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
        ContainerName container,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException($"A {ProviderName} predicate is required.", nameof(query));
        ArgumentNullException.ThrowIfNull(shaping);
        var trimmed = query.TrimStart();
        var full = trimmed.StartsWith("select", StringComparison.OrdinalIgnoreCase) &&
                   (trimmed.Length == 6 || char.IsWhiteSpace(trimmed[6]));
        ValidateRawRead(query, isPredicateFragment: !full);

        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var paged = shaping.HasPagination;
        var sql = full
            ? query
            : $"SELECT {route.SelectList} FROM {route.QualifiedTable.Quoted} WHERE ({query}) {route.StableOrder}" +
              (paged ? " " + Dialect.PageClause(shaping.EffectiveOffset(), shaping.EffectivePageSize()) : string.Empty);

        await using var session = await OpenReadOnlySession(ct).ConfigureAwait(false);
        var items = await QueryEntities(
            session,
            route,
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

    public async Task<CountResult> CountRaw(string query, object? parameters, ContainerName container, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException($"A {ProviderName} predicate is required.", nameof(query));
        ValidateRawRead(query, isPredicateFragment: true);

        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        await using var session = await OpenReadOnlySession(ct).ConfigureAwait(false);
        var sql = $"SELECT {Dialect.CountExpression()} FROM {route.QualifiedTable.Quoted} WHERE ({query})";
        var count = await ExecuteScalarInt64(
            session,
            sql,
            SqlParameters.FromObject(parameters),
            ct).ConfigureAwait(false);
        return CountResult.Exact(count);
    }

    private async Task<CountResult?> TryFastCount(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        CancellationToken ct)
    {
        if (_bindingPlan.FastCount is not { } fast) return null;
        var stmt = fast.Estimate(route.QualifiedTable, route.Container);
        var value = await ExecuteScalarInt64(session, stmt.Text, parameters: null, ct).ConfigureAwait(false);
        if (value == 0)
            value = await CountExactCore(session, route, where: null, [], ct).ConfigureAwait(false);
        return CountResult.Estimate(value);
    }

    private async Task<RepositoryQueryResult<TEntity>> QueryCore(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        QueryDefinition query,
        CancellationToken ct)
    {
        var (where, values) = Where(route, query.Filter, rowQualifier: route.QualifiedTable.Quoted);
        var (order, handledSort) = Order(route, query.Sort);
        var sortComplete = query.Sort.Count == 0 || handledSort.Count == query.Sort.Count;
        var paged = query.HasPagination && sortComplete;
        var projection = query.Select is { Count: > 0 }
            ? route.Bound.TryBuildProjection(query.Select, Dialect is IRelationalJsonPaths { MaxDepth: > 1 })
            : null;
        var selectClause = projection?.SelectClause ?? route.SelectList;
        var sql = $"SELECT {selectClause} FROM {route.QualifiedTable.Quoted}" +
                  (where is null ? string.Empty : $" WHERE {where}") +
                  $" {order}" +
                  (paged ? " " + Dialect.PageClause(query.EffectiveOffset(), query.EffectivePageSize()) : string.Empty);
        var items = projection is not null
            ? await QueryEntities(session, projection.Hydrate, sql, PositionalParameters(values), ct).ConfigureAwait(false)
            : await QueryEntities(session, route, sql, PositionalParameters(values), ct).ConfigureAwait(false);
        long? total = null;
        if (query.CountStrategy is not null)
            total = paged
                ? await CountExactCore(session, route, where, values, ct).ConfigureAwait(false)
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

    private Task<long> CountExactCore(
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        string? where,
        IReadOnlyList<object?> values,
        CancellationToken ct)
    {
        var sql = $"SELECT {Dialect.CountExpression()} FROM {route.QualifiedTable.Quoted}" +
                  (where is null ? string.Empty : $" WHERE {where}");
        return ExecuteScalarInt64(session, sql, PositionalParameters(values), ct);
    }

    internal (string? Sql, IReadOnlyList<object?> Values) Where(
        RelationalRoutePlan<TEntity, TKey> route,
        Filter? filter,
        int reservedParameters = 0,
        string? rowQualifier = null)
    {
        if (filter is null) return (null, []);
        var (walked, spelling) = SqlFilterSpelling.Walk(
            filter,
            typeof(TEntity),
            (lowered, unmovable) => route.Bound.CreateFilterSpelling(rowQualifier ?? route.QualifiedTable.Quoted, lowered, unmovable),
            reservedParameters);
        if (walked.Residual is not null)
            throw new NotSupportedException($"Filter residual '{walked.Residual}' could not be pushed down to {ProviderName}.");
        if (walked.MatchesAll) return (null, []);
        if (walked.MatchesNone) return ("1=0", []);
        return (walked.Node.Sql, spelling.Parameters);
    }

    private (string Sql, IReadOnlySet<SortSpec> Handled) Order(
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<SortSpec> sort)
    {
        if (sort.Count == 0) return (route.StableOrder, RepositoryQueryResult<TEntity>.NoSortHandled);
        var clauses = new List<string>(sort.Count);
        var handled = new List<SortSpec>(sort.Count);
        foreach (var item in sort)
        {
            if (item.Path.Members.Count != 0 &&
                route.Bound.Columns?.RefuseMember(item.Path.Members[0].Name) is { } claimed)
                throw new NotSupportedException(claimed);

            if (item.Path.TraversesCollection || item.Aggregation != SortAggregation.None)
            {
                var term = RelationalCollectionOrder.Term(Dialect, route.Mapping, item, route.QualifiedTable.Quoted);
                if (term is null) continue;
                clauses.Add(term);
                handled.Add(item);
                continue;
            }

            try
            {
                var binding = route.Mapping.Use(
                    MappingPath.Of(item.Path.Members.Select(static member => member.Name).ToArray()),
                    MappingConsumer.Order).Bindings.Single();
                if (route.Bound.Columns?.Traits.TryGetValue(binding.Id, out var traits) == true && !traits.Orderable)
                    continue;
                var expr = RelationalEnumOrder.Read(Dialect, route.Mapping.EntityType, binding, route.QualifiedTable.Quoted);
                clauses.Add(Dialect.FormatOrderTerm(expr, item.Desc));
                handled.Add(item);
            }
            catch (MappingValueException) { }
        }
        return clauses.Count == 0
            ? (route.StableOrder, RepositoryQueryResult<TEntity>.NoSortHandled)
            : ("ORDER BY " + string.Join(", ", clauses), handled.ToFrozenSet());
    }
}
