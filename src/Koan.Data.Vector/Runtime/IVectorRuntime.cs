using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Vector.Abstractions;

namespace Koan.Data.Vector;

internal interface IVectorRuntime
{
    VectorExecution<TEntity, TKey> Resolve<TEntity, TKey>(DataOperationEffect effect, string operation)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;

    ValueTask<VectorExecution<TEntity, TKey>> RentAsync<TEntity, TKey>(
        DataOperationEffect effect,
        string operation,
        CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}

internal sealed class VectorExecution<TEntity, TKey>(
    VectorSpacePlan plan,
    DataSourcePlan source,
    IVectorSearchRepository<TEntity, TKey> repository,
    VectorMetadataMaterializer metadata,
    IAsyncDisposable lease) : IAsyncDisposable, IDisposable
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly IAsyncDisposable _lease = lease ?? throw new ArgumentNullException(nameof(lease));
    private int _disposed;

    public VectorSpacePlan Plan { get; } = plan;
    public DataSourcePlan Source { get; } = source;
    public IVectorSearchRepository<TEntity, TKey> Repository { get; } = repository;
    public VectorMetadataMaterializer Metadata { get; } = metadata;

    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 ? _lease.DisposeAsync() : default;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
