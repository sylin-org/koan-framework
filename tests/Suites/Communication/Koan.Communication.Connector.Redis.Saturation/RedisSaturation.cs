using Koan.Communication.AdapterSurface;
using Koan.Communication.Connector.Redis.Tests;

namespace Koan.Communication.Connector.Redis.Saturation;

/// <summary>Redis at real size (TEST-0004 Saturation tier): the shared kit's burst specs on a broker in a container.</summary>
public sealed class RedisSaturation(RedisFixture fixture)
    : CommunicationAdapterSaturation, IClassFixture<RedisFixture>
{
    protected override string AdapterId => "redis";

    protected override KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host)
        => host.WithSetting("ConnectionStrings:Redis", fixture.ConnectionString);
}
