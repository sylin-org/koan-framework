using System;
using Koan.Testing;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// Source probe health-validates through <see cref="CouchDbEndpoint.Parse"/> so <c>couchdb://</c>
/// URIs (with or without credentials) work identically to http(s) URLs, and an unreachable loopback
/// port satisfies <see cref="AdapterConformance.ProbeHolds"/> without throwing (R21).
/// </summary>
public sealed class CouchDbDiscoveryHealthSpec(CouchDbFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<CouchDbFixture>(fixture, output)
{
    [Fact]
    public async Task Unreachable_route_answers_unreachable_via_AdapterConformance()
    {
        var probe = new CouchDbSourceProbe(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), TimeProvider.System, fallbackUser: null, fallbackPassword: null);
        await AdapterConformance.ProbeHolds(probe, $"http://127.0.0.1:{AdapterConformance.ClosedPort()}");
    }

    [Fact]
    public async Task Couchdb_uri_connection_string_health_validates()
    {
        RequireBackingStore();
        var http = new Uri(Fixture.ConnectionString);
        var uri = $"couchdb://koan:koan@{http.Host}:{http.Port}";

        var probe = new CouchDbSourceProbe(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), TimeProvider.System, fallbackUser: null, fallbackPassword: null);
        var result = await probe.Probe(uri, CancellationToken.None);

        result.Reachable.Should().BeTrue();
    }

    [Fact]
    public async Task Couchdb_uri_without_credentials_still_probes_the_up_endpoint()
    {
        RequireBackingStore();
        var http = new Uri(Fixture.ConnectionString);
        var uri = $"couchdb://{http.Host}:{http.Port}";

        var probe = new CouchDbSourceProbe(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), TimeProvider.System, fallbackUser: null, fallbackPassword: null);
        var result = await probe.Probe(uri, CancellationToken.None);

        result.Reachable.Should().BeTrue();
    }
}
