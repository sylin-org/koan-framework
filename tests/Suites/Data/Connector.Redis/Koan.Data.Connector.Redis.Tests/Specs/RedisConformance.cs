using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.Redis.Tests.Specs;

/// <summary>
/// Redis's record-plane conformance suite: derives Data's single conformance class and isolates routed conformance
/// sources by logical Redis database index.
/// </summary>
public sealed class RedisConformance(RedisFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<RedisFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "redis",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = Fixture.ConnectionString,
        ["Koan:Data:Sources:conformance_a:redis:Database"] = "1",
        ["Koan:Data:Sources:conformance_b:Adapter"] = "redis",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = Fixture.ConnectionString,
        ["Koan:Data:Sources:conformance_b:redis:Database"] = "2",
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"127.0.0.1:{port},password={credential},connectTimeout=1500,abortConnect=true";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "redis")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("ConnectionStrings:Redis", cs);
    }
}
