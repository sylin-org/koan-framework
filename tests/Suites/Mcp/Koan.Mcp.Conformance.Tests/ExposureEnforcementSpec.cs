using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Endpoints;

namespace Koan.Mcp.Conformance.Tests;

[McpEntity(Name = "marble", Exposure = McpExposureMode.Full)]
[StorageName("conformance_marbles")]
public sealed class Marble : Entity
{
    public string Tag { get; set; } = "";
}

/// <summary>Boots an open entity and the conformance custom verbs under <c>Exposure = None</c>.</summary>
public sealed class NoneExposureFixture : McpHarnessFixtureBase
{
    protected override McpExposureMode Exposure => McpExposureMode.None;

    protected override void ConfigureMcp(McpServerOptions options) => options.AllowedEntities.Add("marble");
}

/// <summary>
/// SEC-0014: under <c>Exposure = None</c> entity tools and custom verbs are neither listed nor callable by name.
/// </summary>
public sealed class ExposureEnforcementSpec : IClassFixture<NoneExposureFixture>
{
    private readonly NoneExposureFixture _fx;

    public ExposureEnforcementSpec(NoneExposureFixture fx) => _fx = fx;

    [Fact]
    public async Task An_entity_tool_is_refused_by_name()
    {
        var call = await _fx.CallToolAsync(_fx.ResolveToolName("marble", EntityEndpointOperationKind.DeleteAll), new JsonObject());

        McpHarnessFixtureBase.IsError(call).Should().BeTrue(call.ToJsonString());
        call["_meta"]!["errorCode"]!.GetValue<string>().Should().Be("exposure_mode");
    }

    [Fact]
    public async Task A_custom_verb_is_refused_by_name()
    {
        var call = await _fx.CallToolAsync("gadget_ping", new JsonObject());

        McpHarnessFixtureBase.IsError(call).Should().BeTrue(call.ToJsonString());
        call["_meta"]!["errorCode"]!.GetValue<string>().Should().Be("exposure_mode");
    }
}
