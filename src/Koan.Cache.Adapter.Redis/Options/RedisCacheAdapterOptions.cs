using Koan.Cache.Adapter.Redis.Infrastructure;

namespace Koan.Cache.Adapter.Redis.Options;

/// <summary>
/// Storage-side options for the Redis cache adapter. Peer-broadcast settings live in
/// <see cref="RedisCacheBroadcastOptions"/>.
/// </summary>
/// <remarks>The shared endpoint belongs to <c>Koan.Redis</c>; these options express only Cache semantics.</remarks>
public sealed class RedisCacheAdapterOptions
{
    public int Database { get; set; } = -1;
}
