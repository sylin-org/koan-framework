using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.InMemory.Tests.Specs;

/// <summary>
/// InMemory's record-plane conformance suite: derives Data's single conformance class and proves every mandate
/// and capability spec over the primitive path.
/// </summary>
public sealed class InMemoryConformance(InMemoryFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<InMemoryFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "inmemory",
        ["Koan:Data:Sources:conformance_b:Adapter"] = "inmemory",
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(Fixture.SettingsForBoot());
}
