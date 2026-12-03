using Koan.Cache.Adapter.Redis.Infrastructure;

namespace Koan.Cache.Adapter.Redis.Options;

/// <summary>Options for the Redis cache store.</summary>
/// <remarks>The shared endpoint belongs to <c>Koan.Redis</c>; these options express only Cache semantics.</remarks>
public sealed class RedisCacheAdapterOptions
{
    public int Database { get; set; } = -1;
}
