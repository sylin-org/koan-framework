using System;
using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.Couchbase.Tests.Specs;

/// <summary>
/// Couchbase's record-plane conformance suite: derives Data's single conformance class and supplies Couchbase's routed
/// buckets.
/// </summary>
public sealed class CouchbaseConformance(CouchbaseFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<CouchbaseFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings()
    {
        var conn = Fixture.ConnectionString;
        var bucketA = ProvisionBucket("a");
        var bucketB = ProvisionBucket("b");
        return new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:conformance_a:Adapter"] = "couchbase",
            ["Koan:Data:Sources:conformance_a:couchbase:ConnectionString"] = conn,
            ["Koan:Data:Sources:conformance_a:couchbase:Bucket"] = bucketA,
            ["Koan:Data:Sources:conformance_a:couchbase:Username"] = Fixture.AdminUser,
            ["Koan:Data:Sources:conformance_a:couchbase:Password"] = Fixture.AdminPassword,
            ["Koan:Data:Sources:conformance_a:couchbase:ManagementUrl"] = Fixture.ManagementUrl,
            ["Koan:Data:Sources:conformance_b:Adapter"] = "couchbase",
            ["Koan:Data:Sources:conformance_b:couchbase:ConnectionString"] = conn,
            ["Koan:Data:Sources:conformance_b:couchbase:Bucket"] = bucketB,
            ["Koan:Data:Sources:conformance_b:couchbase:Username"] = Fixture.AdminUser,
            ["Koan:Data:Sources:conformance_b:couchbase:Password"] = Fixture.AdminPassword,
            ["Koan:Data:Sources:conformance_b:couchbase:ManagementUrl"] = Fixture.ManagementUrl,
        };
    }

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "couchbase")
            .WithSetting("Koan:Data:Sources:Default:Database", "koan")
            .WithSetting("Koan:Data:Couchbase:ConnectionString", $"couchbase://127.0.0.1:{port}")
            .WithSetting("Koan:Data:Couchbase:Bucket", "koan")
            .WithSetting("Koan:Data:Couchbase:Username", "Administrator")
            .WithSetting("Koan:Data:Couchbase:Password", credential)
            .WithSetting("Koan:Data:Couchbase:BootstrapTimeout", "00:00:02")
            .WithSetting("Koan:Data:Couchbase:QueryTimeout", "00:00:02");
    }

    private string ProvisionBucket(string slot)
    {
        var name = "koan_aodb_" + slot + "_" + Guid.CreateVersion7().ToString("n")[..8];
        Fixture.ProvisionBucket(name).GetAwaiter().GetResult();
        return name;
    }
}
