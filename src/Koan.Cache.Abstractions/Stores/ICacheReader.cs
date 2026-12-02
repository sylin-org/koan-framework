using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Cache.Abstractions.Primitives;

namespace Koan.Cache.Abstractions.Stores;

public interface ICacheReader
{
    ValueTask<CacheFetchResult> Get(CacheKey key, CacheEntryOptions options, CancellationToken ct);

    ValueTask<T?> Get<T>(CacheKey key, CacheEntryOptions options, CancellationToken ct);

    ValueTask<T?> GetOrAdd<T>(CacheKey key, Func<CancellationToken, ValueTask<T?>> valueFactory, CacheEntryOptions options, CancellationToken ct);

    ValueTask<bool> Exists(CacheKey key, CacheEntryOptions options, CancellationToken ct);
}
