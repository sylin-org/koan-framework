using System;
using System.Linq;
using System.Threading.Tasks;
using Koan.Cache.Adapter.Redis.Tests.Support;
using Koan.Core.Failures;
using Koan.Redis;
using StackExchange.Redis;

namespace Koan.Cache.Adapter.Redis.Tests.Specs;

/// <summary>
/// <c>FailureClassification</c> on the Redis store (core layer 5.8): the client's connection and timeout failures and
/// the server's error replies each have one meaning; a reply the store does not know reaches the caller.
/// </summary>
public sealed class RedisCacheFailureSpec(RedisFixture fixture)
{
    [Fact]
    public async Task Each_redis_failure_has_one_meaning()
    {
        Assert.SkipWhen(!fixture.IsAvailable, fixture.Reason ?? "Redis unavailable");
        var ct = TestContext.Current.CancellationToken;
        var token = Guid.CreateVersion7().ToString("N");
        await using var node = await RedisCacheNode.Start(fixture.ConnectionString!, $"cache-{token}", ct);
        var failures = node.Provider.GetServices<ICacheStore>().Single(store => store.Name == "redis").Failures;
        failures.Should().BeSameAs(RedisAdapter.Failures, "the shared backend owns what Redis's failures mean");

        Kind(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no server")).Should().Be(AdapterFailureKind.Unreachable);
        Kind(new RedisTimeoutException("timed out", CommandStatus.Sent)).Should().Be(AdapterFailureKind.Timeout);
        Kind(new RedisServerException("LOADING Redis is loading the dataset in memory")).Should().Be(AdapterFailureKind.Transient);
        Kind(new RedisServerException("NOAUTH Authentication required.")).Should().Be(AdapterFailureKind.Unauthenticated);
        Kind(new RedisServerException("OOM command not allowed when used memory > 'maxmemory'.")).Should().Be(AdapterFailureKind.Overloaded);
        Kind(new RedisServerException("READONLY You can't write against a read only replica.")).Should().Be(AdapterFailureKind.Forbidden);
        RedisAdapter.Failures.Classify("READONLY").Kind.Should().Be(AdapterFailureKind.Forbidden, "the probe reads the same codes");
        Kind(new RedisServerException("ERR unknown command")).Should().Be(AdapterFailureKind.Unknown);

        AdapterFailureKind Kind(Exception failure) => failures.Classify(failure, out _).Kind;
    }
}
