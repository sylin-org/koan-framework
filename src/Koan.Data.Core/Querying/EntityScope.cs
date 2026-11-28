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
        => EntityShape<TEntity>.Current.Ops.All(BuildQuery(), ct);

    public Task<QueryResult<TEntity>> WithCount(CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.AllWithCount(BuildQuery(strategy), ct);

    public Task<TEntity?> First(CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.First(BuildQuery(), ct);

    public EntityScopeCountAccessor<TEntity> Count => new(BuildQuery());

    public Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.All(BuildQuery().WithPagination(page, size).WithCountStrategy(null), ct);

    public Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default)
        => Page(1, size, ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.Page(order, after, size, BuildQuery(), ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, string? after, int size, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        KeysetKey? key = null;
        if (!string.IsNullOrWhiteSpace(after))
        {
            key = order.Read(after)
                ?? throw new ArgumentException("The continuation token is not a valid keyset key for this order.", nameof(after));
        }
        return EntityShape<TEntity>.Current.Ops.Page(order, key, size, BuildQuery(), ct);
    }

    public IAsyncEnumerable<TEntity> Stream(int? batchSize = null, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.QueryStream(BuildQuery(), batchSize, ct);

    public Task<long> Remove(CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.RemoveWhere(_filter, _partition, ct);

    public Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives(CancellationToken ct = default)
        => Relatives(RelationshipQueryPolicy.Strict, ct);

    public async Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives(RelationshipQueryPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var items = await ToList(ct).ConfigureAwait(false);
        using var partitionScope = _partition is null ? null : EntityContext.Partition(_partition);
        return await EntityShape<TEntity>.Current.Ops.LoadRelativesMany(items, policy, _includes, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TEntity>> Search(string query, int limit = 20, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.Search(query, limit, _filter, _partition, minScore: null, ct);

    public Task<IReadOnlyList<TEntity>> Search(string query, int limit, double minScore, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.Search(query, limit, _filter, _partition, minScore, ct);

    public Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit = 20, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.SearchScored(query, limit, _filter, _partition, minScore: null, ct);

    public Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit, double minScore, CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.SearchScored(query, limit, _filter, _partition, minScore, ct);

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
        => EntityShape<TEntity>.Current.Ops.Count(_query.WithCountStrategy(CountStrategy.Exact), ct);

    public Task<long> Fast(CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.Count(_query.WithCountStrategy(CountStrategy.Fast), ct);

    public Task<long> Optimized(CancellationToken ct = default)
        => EntityShape<TEntity>.Current.Ops.Count(_query.WithCountStrategy(CountStrategy.Optimized), ct);
}
