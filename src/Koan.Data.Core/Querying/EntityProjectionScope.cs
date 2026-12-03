using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Querying;

public readonly struct EntityProjectionScope<TEntity, TResult>
    where TEntity : class, IEntity
{
    private readonly QueryDefinition _query;
    private readonly Func<TEntity, TResult> _projector;

    internal EntityProjectionScope(QueryDefinition query, Func<TEntity, TResult> projector)
    {
        _query = query;
        _projector = projector;
    }

    public TaskAwaiter<IReadOnlyList<TResult>> GetAwaiter() => ToList().GetAwaiter();

    public async Task<IReadOnlyList<TResult>> ToList(CancellationToken ct = default)
    {
        var items = await EntityOperations<TEntity>.Current.All(_query, ct).ConfigureAwait(false);
        return ProjectItems(items);
    }

    public async Task<TResult?> First(CancellationToken ct = default)
    {
        var item = await EntityOperations<TEntity>.Current.First(_query, ct).ConfigureAwait(false);
        return item is null ? default : _projector(item);
    }

    public async Task<IReadOnlyList<TResult>> Page(int page, int size, CancellationToken ct = default)
    {
        var items = await EntityOperations<TEntity>.Current
            .All(_query.WithPagination(page, size).WithCountStrategy(null), ct)
            .ConfigureAwait(false);
        return ProjectItems(items);
    }

    public Task<IReadOnlyList<TResult>> FirstPage(int size, CancellationToken ct = default)
        => Page(1, size, ct);

    public async IAsyncEnumerable<TResult> Stream(
        int? batchSize = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in EntityOperations<TEntity>.Current
            .QueryStream(_query, batchSize, ct)
            .WithCancellation(ct)
            .ConfigureAwait(false))
        {
            yield return _projector(item);
        }
    }

    private IReadOnlyList<TResult> ProjectItems(IReadOnlyList<TEntity> items)
    {
        if (items.Count == 0) return Array.Empty<TResult>();
        var projected = new TResult[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            projected[i] = _projector(items[i]);
        }
        return projected;
    }
}
