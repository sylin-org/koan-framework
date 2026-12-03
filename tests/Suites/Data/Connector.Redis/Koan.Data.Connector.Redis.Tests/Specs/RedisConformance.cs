using Koan.Redis;
using Koan.Testing;
using Koan.Testing.Integration;

namespace Koan.Data.Connector.Redis.Tests.Specs;

/// <summary>
/// The core layer's conformance class on Redis: the shared backend is pointed at a loopback port by its connection
/// string, with the password as its credential, and inherits every core spec.
/// </summary>
public sealed class RedisConformance : AdapterConformance
{
    protected override string Node => RedisAdapter.NodeId;

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("ConnectionStrings:Redis", $"127.0.0.1:{port},password={credential}");
}
