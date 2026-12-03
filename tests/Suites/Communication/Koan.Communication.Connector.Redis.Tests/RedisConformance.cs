using Koan.Communication.AdapterSurface;

namespace Koan.Communication.Connector.Redis.Tests;

/// <summary>Redis broadcasts against the shared messaging conformance and core's, on a server in a container.</summary>
public sealed class RedisConformance(RedisFixture redis)
    : CommunicationAdapterConformance, IClassFixture<RedisFixture>
{
    protected override string AdapterId => "redis";

    protected override string AssuranceName => "best-effort";

    protected override KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host)
        => host.WithSetting("ConnectionStrings:Redis", redis.ConnectionString);

    /// <summary>Points the node at <paramref name="port"/> on loopback with <paramref name="credential"/> as its password.</summary>
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("ConnectionStrings:Redis", $"127.0.0.1:{port},password={credential}");
}
