using System.Collections;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core.Querying;

public readonly record struct EntitySearchHit<TEntity>(TEntity Entity, double Score, string? Snippet = null)
    where TEntity : class, IEntity;

public readonly struct EntityScope<TEntity>
    where TEntity : class, IEntity
{
    private readonly Filter? _filter;
    private readonly IReadOnlyList<SortSpec>? _sort;
    private readonly string? _partition;
    private readonly IReadOnlyList<string>? _includes;

    internal EntityScope(
        Filter? filter,
        IReadOnlyList<SortSpec>? sort,
        string? partition,
        IReadOnlyList<string>? includes)
    {
        _filter = filter;
        _sort = sort;
        _partition = partition;
        _includes = includes;
    }

    public EntityScope<TEntity> Where(Expression<Func<TEntity, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new(Filter.And(_filter, LinqFilterCompiler.Compile(predicate)), _sort, _partition, _includes);
    }

    public EntityScope<TEntity> Where(string filterJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filterJson);
        return new(Filter.And(_filter, JsonFilterParser.Parse<TEntity>(filterJson)), _sort, _partition, _includes);
    }

    public EntityScope<TEntity> Where(Filter? filter)
        => new(Filter.And(_filter, filter), _sort, _partition, _includes);

    public EntityScope<TEntity> Sort(string sort)
        => new(_filter, SortSpecParser.ParseStrict<TEntity>(sort), _partition, _includes);

    public EntityScope<TEntity> Sort(Action<ISortBuilder<TEntity>> sort)
    {
        ArgumentNullException.ThrowIfNull(sort);
        return new(_filter, SortBuilder<TEntity>.Build(sort), _partition, _includes);
    }

    public EntityScope<TEntity> InPartition(string? partition)
        => new(_filter, _sort, partition, _includes);

    public EntityScope<TEntity> Include(params string[] edges)
    {
        ArgumentNullException.ThrowIfNull(edges);
        if (edges.Length == 0) return this;
        var list = _includes is null ? new List<string>(edges.Length) : new List<string>(_includes);
        foreach (var edge in edges)
        {
            if (string.IsNullOrWhiteSpace(edge)) continue;
            if (!list.Contains(edge, StringComparer.Ordinal))
                list.Add(edge);
        }
        return new(_filter, _sort, _partition, list.Count == 0 ? null : list.AsReadOnly());
    }

    public EntityScope<TEntity> Include<TProp>(Expression<Func<TEntity, TProp>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var body = selector.Body;
        while (body is UnaryExpression unary &&
               (unary.NodeType == ExpressionType.Convert || unary.NodeType == ExpressionType.ConvertChecked))
        {
            body = unary.Operand;
        }
        if (body is not MemberExpression member)
            throw new ArgumentException("Include selector must reference an entity property.", nameof(selector));
        return Include(member.Member.Name);
    }

    public TaskAwaiter<IReadOnlyList<TEntity>> GetAwaiter() => ToList().GetAwaiter();

    public Task<IReadOnlyList<TEntity>> ToList(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.All(BuildQuery(), ct);

    public Task<QueryResult<TEntity>> WithCount(CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.AllWithCount(BuildQuery(strategy), ct);

    public Task<TEntity?> First(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.First(BuildQuery(), ct);

    public EntityScopeCountAccessor<TEntity> Count => new(BuildQuery());

    public Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.All(BuildQuery().WithPagination(page, size).WithCountStrategy(null), ct);

    public Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default)
        => Page(1, size, ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Page(order, after, size, BuildQuery(), ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, string? after, int size, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        KeysetKey? key = null;
        if (!string.IsNullOrWhiteSpace(after))
        {
            key = order.Read(after)
                ?? throw new ArgumentException("The continuation token is not a valid keyset key for this order.", nameof(after));
        }
        return EntityOperations<TEntity>.Current.Page(order, key, size, BuildQuery(), ct);
    }

    public IAsyncEnumerable<TEntity> Stream(int? batchSize = null, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.QueryStream(BuildQuery(), batchSize, ct);

    public EntityProjectionScope<TEntity, TResult> Select<TResult>(Expression<Func<TEntity, TResult>> selector)
    {
        var analysis = ProjectionExpressionAnalyzer.Analyze(selector);
        var query = BuildQuery();
        if (!analysis.FullEntityRequired)
        {
            var idPropName = EntityDescriptor.For<TEntity>().Identity.Name;
            var fields = new List<FieldPath>(analysis.Paths.Count + 1);
            var hasId = false;
            foreach (var p in analysis.Paths)
            {
                fields.Add(p);
                if (p.Segments.Count == 1 && string.Equals(p.Segments[0], idPropName, StringComparison.Ordinal))
                    hasId = true;
            }
            if (!hasId)
                fields.Add(FieldPath.Of(idPropName));
            query = query.WithSelect(fields);
        }
        return new EntityProjectionScope<TEntity, TResult>(query, selector.Compile());
    }

    public async Task<bool> Exists(CancellationToken ct = default)
    {
        var query = BuildQuery()
            .WithPagination(1, 1)
            .WithCountStrategy(null)
            .WithSelect([FieldPath.Of(EntityDescriptor.For<TEntity>().Identity.Name)]);
        var items = await EntityOperations<TEntity>.Current.All(query, ct).ConfigureAwait(false);
        return items.Count > 0;
    }

    public Task<int> Sum(Expression<Func<TEntity, int>> selector, CancellationToken ct = default)
        => AggregateScalar<int, int>(selector, ScalarAggregateKind.Sum, ct);

    public Task<int?> Sum(Expression<Func<TEntity, int?>> selector, CancellationToken ct = default)
        => AggregateScalar<int?, int?>(selector, ScalarAggregateKind.Sum, ct);

    public Task<long> Sum(Expression<Func<TEntity, long>> selector, CancellationToken ct = default)
        => AggregateScalar<long, long>(selector, ScalarAggregateKind.Sum, ct);

    public Task<long?> Sum(Expression<Func<TEntity, long?>> selector, CancellationToken ct = default)
        => AggregateScalar<long?, long?>(selector, ScalarAggregateKind.Sum, ct);

    public Task<float> Sum(Expression<Func<TEntity, float>> selector, CancellationToken ct = default)
        => AggregateScalar<float, float>(selector, ScalarAggregateKind.Sum, ct);

    public Task<float?> Sum(Expression<Func<TEntity, float?>> selector, CancellationToken ct = default)
        => AggregateScalar<float?, float?>(selector, ScalarAggregateKind.Sum, ct);

    public Task<double> Sum(Expression<Func<TEntity, double>> selector, CancellationToken ct = default)
        => AggregateScalar<double, double>(selector, ScalarAggregateKind.Sum, ct);

    public Task<double?> Sum(Expression<Func<TEntity, double?>> selector, CancellationToken ct = default)
        => AggregateScalar<double?, double?>(selector, ScalarAggregateKind.Sum, ct);

    public Task<decimal> Sum(Expression<Func<TEntity, decimal>> selector, CancellationToken ct = default)
        => AggregateScalar<decimal, decimal>(selector, ScalarAggregateKind.Sum, ct);

    public Task<decimal?> Sum(Expression<Func<TEntity, decimal?>> selector, CancellationToken ct = default)
        => AggregateScalar<decimal?, decimal?>(selector, ScalarAggregateKind.Sum, ct);

    public Task<double> Avg(Expression<Func<TEntity, int>> selector, CancellationToken ct = default)
        => AggregateScalar<int, double>(selector, ScalarAggregateKind.Average, ct);

    public Task<double?> Avg(Expression<Func<TEntity, int?>> selector, CancellationToken ct = default)
        => AggregateScalar<int?, double?>(selector, ScalarAggregateKind.Average, ct);

    public Task<double> Avg(Expression<Func<TEntity, long>> selector, CancellationToken ct = default)
        => AggregateScalar<long, double>(selector, ScalarAggregateKind.Average, ct);

    public Task<double?> Avg(Expression<Func<TEntity, long?>> selector, CancellationToken ct = default)
        => AggregateScalar<long?, double?>(selector, ScalarAggregateKind.Average, ct);

    public Task<float> Avg(Expression<Func<TEntity, float>> selector, CancellationToken ct = default)
        => AggregateScalar<float, float>(selector, ScalarAggregateKind.Average, ct);

    public Task<float?> Avg(Expression<Func<TEntity, float?>> selector, CancellationToken ct = default)
        => AggregateScalar<float?, float?>(selector, ScalarAggregateKind.Average, ct);

    public Task<double> Avg(Expression<Func<TEntity, double>> selector, CancellationToken ct = default)
        => AggregateScalar<double, double>(selector, ScalarAggregateKind.Average, ct);

    public Task<double?> Avg(Expression<Func<TEntity, double?>> selector, CancellationToken ct = default)
        => AggregateScalar<double?, double?>(selector, ScalarAggregateKind.Average, ct);

    public Task<decimal> Avg(Expression<Func<TEntity, decimal>> selector, CancellationToken ct = default)
        => AggregateScalar<decimal, decimal>(selector, ScalarAggregateKind.Average, ct);

    public Task<decimal?> Avg(Expression<Func<TEntity, decimal?>> selector, CancellationToken ct = default)
        => AggregateScalar<decimal?, decimal?>(selector, ScalarAggregateKind.Average, ct);

    public Task<TValue?> Min<TValue>(Expression<Func<TEntity, TValue>> selector, CancellationToken ct = default)
        => AggregateScalar<TValue, TValue?>(selector, ScalarAggregateKind.Min, ct);

    public Task<TValue?> Max<TValue>(Expression<Func<TEntity, TValue>> selector, CancellationToken ct = default)
        => AggregateScalar<TValue, TValue?>(selector, ScalarAggregateKind.Max, ct);

    private Task<TResult> AggregateScalar<TValue, TResult>(
        Expression<Func<TEntity, TValue>> selector,
        ScalarAggregateKind kind,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(selector);

        if (ProjectionExpressionAnalyzer.TryExtractSingleFieldPath(selector, out var fieldPath))
        {
            ProjectionExpressionAnalyzer.ValidateFieldPolicy(typeof(TEntity), fieldPath);
            (Koan.Core.Hosting.App.AppHost.Current?.GetService(typeof(IEntityFieldAccessEvaluator)) as IEntityFieldAccessEvaluator)?.DemandReadPaths(typeof(TEntity), [fieldPath]);
            return EntityOperations<TEntity>.Current.Aggregate<TResult>(BuildQuery(), kind, fieldPath, ct);
        }

        return EvaluateComputedAggregate<TValue, TResult>(selector, kind, ct);
    }

    private async Task<TResult> EvaluateComputedAggregate<TValue, TResult>(
        Expression<Func<TEntity, TValue>> selector,
        ScalarAggregateKind kind,
        CancellationToken ct)
    {
        var values = await Select(selector).ToList(ct).ConfigureAwait(false);
        QueryFallbackFacts.Record<TEntity>(filter: false, sort: false, pagination: false, materialized: true, aggregate: true);

        var resultType = typeof(TResult);
        var underlying = Nullable.GetUnderlyingType(resultType);
        var baseType = underlying ?? resultType;

        long count = 0;
        long intSum = 0;
        double doubleSum = 0;
        decimal decimalSum = 0;
        object? best = null;
        var hasValue = false;

        foreach (var value in values)
        {
            if (value is null) continue;
            hasValue = true;
            count++;

            switch (kind)
            {
                case ScalarAggregateKind.Sum:
                case ScalarAggregateKind.Average:
                    if (baseType == typeof(decimal))
                        decimalSum += Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
                    else if (kind == ScalarAggregateKind.Sum && (baseType == typeof(int) || baseType == typeof(long)))
                        intSum = checked(intSum + Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                    else
                        doubleSum += Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case ScalarAggregateKind.Min:
                    if (best is null || Comparer.Default.Compare(value, best) < 0)
                        best = value;
                    break;
                case ScalarAggregateKind.Max:
                    if (best is null || Comparer.Default.Compare(value, best) > 0)
                        best = value;
                    break;
            }
        }

        if (!hasValue)
        {
            if (kind == ScalarAggregateKind.Sum)
            {
                object zero = baseType == typeof(int) ? 0
                    : baseType == typeof(long) ? 0L
                    : baseType == typeof(float) ? 0f
                    : baseType == typeof(double) ? 0d
                    : baseType == typeof(decimal) ? 0m
                    : Activator.CreateInstance(baseType)!;
                return (TResult)zero;
            }

            if (resultType.IsValueType && underlying is null)
                throw new InvalidOperationException("Sequence contains no elements.");

            return default!;
        }

        object? raw = kind switch
        {
            ScalarAggregateKind.Sum => baseType == typeof(decimal)
                ? decimalSum
                : baseType == typeof(int)
                    ? checked((int)intSum)
                    : baseType == typeof(long)
                        ? intSum
                        : baseType == typeof(float)
                            ? (float)doubleSum
                            : doubleSum,
            ScalarAggregateKind.Average => baseType == typeof(decimal)
                ? decimalSum / count
                : baseType == typeof(float)
                    ? (float)(doubleSum / count)
                    : doubleSum / count,
            ScalarAggregateKind.Min or ScalarAggregateKind.Max => best,
            _ => null
        };

        return (TResult)raw!;
    }

    public Task<long> Remove(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.RemoveWhere(_filter, _partition, ct);

    public Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives(CancellationToken ct = default)
        => Relatives(RelationshipQueryPolicy.Strict, ct);

    public async Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives(RelationshipQueryPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var items = await ToList(ct).ConfigureAwait(false);
        using var partitionScope = _partition is null ? null : EntityContext.Partition(_partition);
        return await EntityOperations<TEntity>.Current.LoadRelativesMany(items, policy, _includes, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TEntity>> Search(string query, int limit = 20, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Search(query, limit, _filter, _partition, minScore: null, ct);

    public Task<IReadOnlyList<TEntity>> Search(string query, int limit, double minScore, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Search(query, limit, _filter, _partition, minScore, ct);

    public Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit = 20, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.SearchScored(query, limit, _filter, _partition, minScore: null, ct);

    public Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit, double minScore, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.SearchScored(query, limit, _filter, _partition, minScore, ct);

    internal QueryDefinition BuildQuery(CountStrategy? countStrategy = null)
    {
        var query = QueryDefinition.All;
        if (_filter is not null) query = query.Where(_filter);
        if (_sort is { Count: > 0 }) query = query.WithSort(_sort);
        if (_partition is not null) query = query.ForPartition(_partition);
        if (countStrategy is not null) query = query.WithCountStrategy(countStrategy);
        return query;
    }
}

public readonly struct EntityScopeCountAccessor<TEntity>
    where TEntity : class, IEntity
{
    private readonly QueryDefinition _query;

    internal EntityScopeCountAccessor(QueryDefinition query)
        => _query = query;

    public TaskAwaiter<long> GetAwaiter() => Optimized().GetAwaiter();

    public Task<long> Exact(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(_query.WithCountStrategy(CountStrategy.Exact), ct);

    public Task<long> Fast(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(_query.WithCountStrategy(CountStrategy.Fast), ct);

    public Task<long> Optimized(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(_query.WithCountStrategy(CountStrategy.Optimized), ct);
}
