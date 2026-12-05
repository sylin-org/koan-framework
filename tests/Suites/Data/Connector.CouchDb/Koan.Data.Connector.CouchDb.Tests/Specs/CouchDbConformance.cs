using System;
using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// CouchDB's record-plane conformance suite: derives Data's single conformance class and supplies CouchDB's routed
/// database-name prefixes.
/// </summary>
public sealed class CouchDbConformance(CouchDbFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<CouchDbFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() =>
        new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:conformance_a:Adapter"] = "couchdb",
            ["Koan:Data:Sources:conformance_a:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:conformance_a:CouchDb:Database"] = Prefix("a"),
            ["Koan:Data:Sources:conformance_b:Adapter"] = "couchdb",
            ["Koan:Data:Sources:conformance_b:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:conformance_b:CouchDb:Database"] = Prefix("b"),
        };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "couchdb")
            .WithSetting("Koan:Data:CouchDb:Endpoint", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Data:CouchDb:UserId", "koan")
            .WithSetting("Koan:Data:CouchDb:Password", credential)
            .WithSetting("Koan:Data:CouchDb:Database", "koan")
            .WithSetting("Koan:Data:CouchDb:Readiness:EnableReadinessGating", "false");
    }

    private static string Prefix(string slot) => $"koan_aodb_conf_{slot}_{Guid.CreateVersion7():N}";
}
