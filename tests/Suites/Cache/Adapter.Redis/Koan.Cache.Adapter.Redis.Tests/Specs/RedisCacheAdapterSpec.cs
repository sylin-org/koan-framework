using System;
using System.Threading.Tasks;
using Koan.Cache.Adapter.Redis.Tests.Support;
using Koan.Data.Abstractions;
using StackExchange.Redis;

namespace Koan.Cache.Adapter.Redis.Tests.Specs;

/// <summary>
/// Integration tests for the Redis L2 store. Proves writes survive across separate
/// <c>ICacheClient</c> instances (sharing the same Redis container), tag indexing roundtrips,
/// and tag-flush actually removes keys from L2. Expiry and stale serving are the kit's
/// (<see cref="RedisConformanceSpec"/>), on the host clock.
/// </summary>
public sealed class RedisCacheAdapterSpec(RedisFixture fixture, ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task Cache_reference_activates_the_shared_backend_without_a_Redis_Data_provider()
    {
        Assert.SkipWhen(!fixture.IsAvailable, fixture.Reason ?? "Redis unavailable");
        var ct = TestContext.Current.CancellationToken;
        var token = Guid.CreateVersion7().ToString("N");

        await using var node = await RedisCacheNode.Start(
            fixture.ConnectionString!,
            $"cache-{token}",
            $"koan-cache-{token}-boundary",
            ct);

        node.Provider.GetRequiredService<IConnectionMultiplexer>().Should().NotBeNull();
        node.Provider.GetServices<IDataAdapterFactory>()
            .Should().NotContain(static factory =>
                string.Equals(factory.Provider, "redis", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Set_and_fetch_roundtrip_across_clients()
    {
        Assert.SkipWhen(!fixture.IsAvailable, fixture.Reason ?? "Redis unavailable");
        var ct = TestContext.Current.CancellationToken;

        var token = Guid.CreateVersion7().ToString("N");
        var application = $"cache-{token}";
        var channel = $"koan-cache-{token}";

        await using var nodeA = await RedisCacheNode.Start(fixture.ConnectionString!, application, channel, ct);
        await using var nodeB = await RedisCacheNode.Start(fixture.ConnectionString!, application, channel, ct);

        var clientA = nodeA.Provider.GetRequiredService<ICacheClient>();
        var clientB = nodeB.Provider.GetRequiredService<ICacheClient>();

        var key = new CacheKey($"redis-roundtrip-{token}");
        await clientA.CreateEntry<string>(key)
            .WithAbsoluteTtl(TimeSpan.FromMinutes(5))
            .WithTags("redis-integration", token)
            .Set("payload", ct);

        // B reads from a separate node — must hit L2 (B has no L1 entry for this key).
        var read = await clientB.CreateEntry<string>(key).Get(ct);
        read.Should().Be("payload");

        // Tag index roundtrip via L2.
        var tagCount = await clientB.CountTags(new[] { "redis-integration" }, ct);
        tagCount.Should().Be(1);

        // Tag flush removes from L2 + broadcasts EvictByTag → both nodes evict L1.
        var removed = await clientB.FlushTags(new[] { "redis-integration" }, ct);
        removed.Should().Be(1);

        // After flush, both nodes return null.
        var afterFlushB = await clientB.CreateEntry<string>(key).Get(ct);
        afterFlushB.Should().BeNull();

        // Give the broadcast a moment to reach A; then A is also empty.
        await Task.Delay(250, ct);
        var afterFlushA = await clientA.CreateEntry<string>(key).Get(ct);
        afterFlushA.Should().BeNull();
    }
}
