using Koan.Core.Failures;
using Koan.Testing;

namespace Koan.Data.Connector.Couchbase.Tests.Specs.Health;

public sealed class CouchbaseParticipationSpec
{
    [Fact]
    public async Task Probe_against_closed_port_honours_node_probe_contract()
    {
        var probe = new CouchbaseSourceProbe(fallbackUser: null, fallbackPassword: null, TimeSpan.FromSeconds(1));
        var closedRoute = $"couchbase://127.0.0.1:{AdapterConformance.ClosedPort()}";

        await AdapterConformance.ProbeHolds(probe, closedRoute);
    }

    [Fact]
    public async Task Auto_route_without_backing_cluster_fails_as_missing_dependency()
    {
        var probe = new CouchbaseSourceProbe(fallbackUser: null, fallbackPassword: null, TimeSpan.FromSeconds(1));

        var result = await probe.Probe("auto", TestContext.Current.CancellationToken);

        result.Reachable.Should().BeFalse();
        result.Reason.Should().Be(AdapterReason.MissingDependency);
    }
}
