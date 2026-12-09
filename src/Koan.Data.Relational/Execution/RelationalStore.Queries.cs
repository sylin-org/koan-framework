using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Querying;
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
        if (!result.WindowApplied)
            throw new NotSupportedException(
                $"{ProviderName} bounded candidates require a fully provider-handled order and page.");
        var exceeded = result.Items.Count > maxCandidates;
        return new BoundedQueryResult<TEntity>(
            exceeded ? result.Items.Take(maxCandidates).ToArray() : result.Items,
            result.Items.Count,
            exceeded)
        { WindowApplied = result.WindowApplied };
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
            WindowApplied = paged && !full,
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
        // The window (order, seek, take) is applied whole or not at all. It arrives only for an order Window judges; the
        // order is spelled in the store's stored form, so the seek and the order share one judge. Execution checks the same
        // traits the judge does: an order it cannot keep is not applied, and the receipt refuses the window loudly. That
        // happens only on the first window of a fresh host, judged from the mapping before the bind (R93, closed by RW4, whose executor binds the store before it compiles the read plan);
        // the refusal is declared before any row is read, never after reading the whole filtered table.
        var order = query.HasSort ? OrderClause(route, query.Sort) : route.StableOrder;
        if (query.HasWindow && order is null)
            return new RepositoryQueryResult<TEntity>
            {
                Items = [],
                FilterHandled = query.Filter is not null,
                WindowApplied = false,
                IsEstimate = false
            };
        var windowApplied = query.HasWindow;
        var (where, values) = Where(route, windowApplied ? StoreWindow.FilterWithSeek(query) : query.Filter,
            rowQualifier: route.QualifiedTable.Quoted);
        var paged = windowApplied && query.HasPagination;
        var projection = query.Select is { Count: > 0 }
            ? route.Bound.TryBuildProjection(query.Select, Dialect is IRelationalJsonPaths { MaxDepth: > 1 })
            : null;
        var selectClause = projection?.SelectClause ?? route.SelectList;
        var sql = $"SELECT {selectClause} FROM {route.QualifiedTable.Quoted}" +
                  (where is null ? string.Empty : $" WHERE {where}") +
                  $" {order ?? route.StableOrder}" +
                  (paged ? " " + Dialect.PageClause(query.EffectiveOffset(), query.EffectivePageSize()) : string.Empty);
        var items = projection is not null
            ? await QueryEntities(session, projection.Hydrate, sql, PositionalParameters(values), ct).ConfigureAwait(false)
            : await QueryEntities(session, route, sql, PositionalParameters(values), ct).ConfigureAwait(false);
        long? total = null;
        if (query.CountStrategy is not null)
        {
            if (paged)
            {
                var (countWhere, countValues) = query.Seek is null
                    ? (where, values)
                    : Where(route, query.Filter, rowQualifier: route.QualifiedTable.Quoted);
                total = await CountExactCore(session, route, countWhere, countValues, ct).ConfigureAwait(false);
            }
            else
            {
                total = items.Count;
            }
        }
        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            FilterHandled = query.Filter is not null,
            TotalCount = total,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            WindowApplied = windowApplied,
            ProjectionHandled = projection is not null,
            IsEstimate = false
        };
    }

    /// <summary>
    /// Whether this store judges <paramref name="order"/>'s window, whole: every term spelled in the store, the seek compared
    /// by its filter language. A term whose stored form does not keep its order (a Columns-layout column bound to such a
    /// form) is Koan's to order, so the whole window is. A Columns-layout table's traits come from the catalog, so before it
    /// is bound the order is judged from its mapping alone; execution checks the bound traits again, and an order the bound
    /// column cannot keep is not applied, so the receipt refuses that first window loudly, before any row is read, rather
    /// than ordering it wrongly. The answer is therefore stable only from the first bind; binding before the first
    /// judgement (RW4, register R93: the executor binds the store before it compiles the read plan) closes that gap.
    /// </summary>
    private bool JudgesOrder(IReadOnlyList<SortSpec> order)
    {
        if (order.Count == 0) return true;
        var identity = Core.Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property.Name;
        if (order.All(term => term.Path.Members.Count == 1 && string.Equals(term.Path.Members[0].Name, identity, StringComparison.Ordinal)))
            return true;
        if (!StoreWindow.Compares(order, FilterSupport, typeof(TEntity))) return false;
        if (_bindingPlan.CurrentBound is not { } bound)
            return order.All(static term => !term.Path.TraversesCollection && term.Aggregation == SortAggregation.None);
        var route = GetOrCompileVariant(_bindingPlan.Binding.BaseContainer, bound);
        return OrderClause(route, order) is not null;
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

    /// <summary>
    /// The ORDER BY of <paramref name="sort"/>, every term spelled, or null when one cannot be: a collection term the dialect
    /// does not spell, a member the mapping cannot order, or a column whose stored form does not keep its order. A member the
    /// row converter claims is refused (F6) before any SQL is written.
    /// </summary>
    private string? OrderClause(
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<SortSpec> sort)
    {
        var clauses = new List<string>(sort.Count);
        foreach (var item in sort)
        {
            if (item.Path.Members.Count != 0 &&
                route.Bound.Columns?.RefuseMember(item.Path.Members[0].Name) is { } claimed)
                throw new NotSupportedException(claimed);

            if (item.Path.TraversesCollection || item.Aggregation != SortAggregation.None)
            {
                var term = RelationalCollectionOrder.Term(Dialect, route.Mapping, item, route.QualifiedTable.Quoted);
                if (term is null) return null;
                clauses.Add(term);
                continue;
            }

            try
            {
                var binding = route.Mapping.Use(
                    MappingPath.Of(item.Path.Members.Select(static member => member.Name).ToArray()),
                    MappingConsumer.Order).Bindings.Single();
                if (route.Bound.Columns?.Traits.TryGetValue(binding.Id, out var traits) == true && !traits.Orderable)
                    return null;
                var expr = RelationalEnumOrder.Read(Dialect, route.Mapping.EntityType, binding, route.QualifiedTable.Quoted);
                clauses.Add(Dialect.FormatOrderTerm(expr, item.Desc));
            }
            catch (MappingValueException)
            {
                return null;
            }
        }
        return clauses.Count == 0 ? route.StableOrder : "ORDER BY " + string.Join(", ", clauses);
    }
}
