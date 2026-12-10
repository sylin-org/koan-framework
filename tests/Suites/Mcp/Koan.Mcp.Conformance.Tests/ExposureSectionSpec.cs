using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>An Entity that declares nothing, so its removal tool answers any caller.</summary>
[McpEntity(Name = "exposed_crate", Exposure = McpExposureMode.Full)]
[StorageName("conformance_exposed_crates")]
public sealed class ExposedCrate : Entity
{
    public string Tag { get; set; } = "";
}

/// <summary>An Entity whose removal is an administrator's.</summary>
[McpEntity(Name = "guarded_crate", Exposure = McpExposureMode.Full)]
[StorageName("conformance_guarded_crates")]
[Access(remove: "is:admin")]
public sealed class GuardedCrate : Entity
{
    public string Tag { get; set; } = "";
}

public sealed class ExposureFixture : McpHarnessFixtureBase
{
    protected override void ConfigureMcp(McpServerOptions options)
    {
        options.AllowedEntities.Add("exposed_crate");
        options.AllowedEntities.Add("guarded_crate");
    }
}

/// <summary>ARCH-0155: an MCP-projected Entity appears in the host's exposure as a tool, under the gate its call is judged by.</summary>
public sealed class ExposureSectionSpec(ExposureFixture fx) : IClassFixture<ExposureFixture>
{
    private IReadOnlyList<KoanExposure> Exposure => fx.Services.GetRequiredService<KoanExposureRecord>().Entries;

    [Fact]
    public void An_entity_projected_as_a_tool_is_listed_with_the_gate_of_each_action()
    {
        var removeOpen = fx.ResolveToolName("exposed_crate", EntityEndpointOperationKind.Delete);
        var removeGuarded = fx.ResolveToolName("guarded_crate", EntityEndpointOperationKind.Delete);
        var readGuarded = fx.ResolveToolName("guarded_crate", EntityEndpointOperationKind.GetById);

        Exposure.Should().Contain(new KoanExposure(KoanExposure.Mcp, removeOpen, nameof(ExposedCrate), "remove", KoanExposure.OpenGate));
        Exposure.Should().Contain(new KoanExposure(KoanExposure.Mcp, removeGuarded, nameof(GuardedCrate), "remove", "requires role in [admin]"));
        Exposure.Should().Contain(new KoanExposure(KoanExposure.Mcp, readGuarded, nameof(GuardedCrate), "read", KoanExposure.OpenGate));
    }

    [Fact]
    public void The_tools_exposure_reaches_the_facts_the_host_projects()
    {
        var removeOpen = fx.ResolveToolName("exposed_crate", EntityEndpointOperationKind.Delete);

        fx.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().Contain(fact => fact.Code == "koan.composition.exposure" && fact.Subject == $"mcp {removeOpen} remove");
    }
}
