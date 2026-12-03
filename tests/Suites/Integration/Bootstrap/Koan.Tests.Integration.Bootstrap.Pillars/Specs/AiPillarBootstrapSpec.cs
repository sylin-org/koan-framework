using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Pillars.Specs;

/// <summary>
/// Boot-smoke for the AI pillar (per ARCH-0079). Proves <c>IAiPipeline</c> resolves
/// through real <c>AddKoan()</c> reflective discovery.
/// </summary>
/// <remarks>
/// No AI connector is referenced here, so the AI layer's compose step declares no source node and
/// probes nothing: safe for offline bootstrap.
/// </remarks>
public sealed class AiPillarBootstrapSpec
{
    private readonly ITestOutputHelper _output;

    public AiPillarBootstrapSpec(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task AddKoan_resolves_IAiPipeline_through_real_bootstrap()
    {
        await using var host = await PillarHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start();

        var pipeline = host.Services.GetRequiredService<IAiPipeline>();
        pipeline.Should().NotBeNull();
    }
}
