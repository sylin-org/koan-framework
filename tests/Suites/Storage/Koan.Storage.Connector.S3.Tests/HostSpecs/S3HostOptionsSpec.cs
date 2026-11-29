using Koan.Storage.Connector.S3.Discovery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

/// <summary>
/// STOR-0013 through a real <c>AddKoan()</c> host: the emulator-discovery post-configure is registered by the module
/// and runs after configuration binding, so an explicit <c>Koan:Storage:Providers:S3:Endpoint</c> and its keys survive
/// it even though discovery is on and the Test environment lets the gate through.
/// </summary>
[Collection(S3HostCollection.Name)]
public sealed class S3HostOptionsSpec(S3HostFixture fixture)
{
    [Fact]
    public void The_module_registers_the_emulator_discovery_post_configure()
        => fixture.Host.Services.GetServices<IPostConfigureOptions<S3StorageOptions>>()
            .Should().ContainSingle(configurator => configurator is S3EmulatorDiscoveryConfigurator);

    [Fact]
    public void An_explicit_endpoint_and_keys_survive_the_post_configure()
    {
        var options = fixture.Host.Services.GetRequiredService<IOptions<S3StorageOptions>>().Value;

        options.DiscoverEmulator.Should().BeTrue("the fixture leaves discovery on so the post-configure really decides");
        options.Endpoint.Should().Be(fixture.Wire.EndpointUrl);
        options.AccessKey.Should().Be(fixture.Wire.AccessKey);
        options.SecretKey.Should().Be(fixture.Wire.SecretKey);
        options.Region.Should().Be(fixture.Wire.Region);
        options.CaCertificatePath.Should().BeNull();
    }
}
