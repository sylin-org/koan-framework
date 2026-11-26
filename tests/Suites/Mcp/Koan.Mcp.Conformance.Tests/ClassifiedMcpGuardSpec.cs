using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.Execution;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;

namespace Koan.Mcp.Conformance.Tests;

[McpEntity(Name = "classified-guard-record", Exposure = McpExposureMode.Full)]
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class ClassifiedGuardRecord : Entity
{
    public string Title { get; set; } = "";

    [Secret]
    public string Secret { get; set; } = "";

    [IgnoreStorage]
    public string ComputedNote { get; set; } = "";

    [NotMapped]
    public string TransientFlag { get; set; } = "";
}

public sealed class ClassifiedMcpGuardFixture : McpHarnessFixtureBase
{
    protected override void ConfigureMcp(McpServerOptions options)
        => options.AllowedEntities.Add("classified-guard-record");
}

public sealed class ClassifiedMcpGuardSpec(ClassifiedMcpGuardFixture fixture) : IClassFixture<ClassifiedMcpGuardFixture>
{
    [Fact]
    public void Input_schema_excludes_IgnoreStorage_and_NotMapped_while_preserving_Classified_write_input()
    {
        var schema = fixture.GetToolInputSchema(fixture.ResolveToolName("classified-guard-record", EntityEndpointOperationKind.Upsert));
        var properties = schema["properties"]!["model"]!["properties"]!.AsObject();

        properties.ContainsKey("title").Should().BeTrue();
        properties.ContainsKey("secret").Should().BeTrue("classified fields remain writable in input schemas when access allows");
        properties.ContainsKey("computedNote").Should().BeFalse("[IgnoreStorage] fields must not appear in MCP input schemas");
        properties.ContainsKey("transientFlag").Should().BeFalse("[NotMapped] fields must not appear in MCP input schemas");
    }

    [Theory]
    [InlineData(EntityEndpointOperationKind.Query)]
    [InlineData(EntityEndpointOperationKind.Collection)]
    public async Task Filter_over_classified_field_returns_InvalidPayload_and_leaks_nothing(EntityEndpointOperationKind operation)
    {
        var tool = fixture.ResolveToolName("classified-guard-record", operation);
        var call = await fixture.CallToolAsync(tool, new JsonObject
        {
            ["filter"] = new JsonObject { ["Secret"] = "top-secret" }.ToJsonString()
        });

        McpHarnessFixtureBase.IsError(call).Should().BeTrue(call.ToJsonString());
        call["_meta"]!["errorCode"]!.GetValue<string>().Should().Be(McpErrorCodes.InvalidPayload);
        call.ToJsonString().Should().NotContain("top-secret");
    }

    [Theory]
    [InlineData(EntityEndpointOperationKind.Query, "Secret")]
    [InlineData(EntityEndpointOperationKind.Collection, "-Secret")]
    [InlineData(EntityEndpointOperationKind.Query, "ComputedNote")]
    [InlineData(EntityEndpointOperationKind.Query, "TransientFlag")]
    public async Task Sort_over_classified_or_unpersisted_field_returns_InvalidPayload(EntityEndpointOperationKind operation, string sort)
    {
        var tool = fixture.ResolveToolName("classified-guard-record", operation);
        var call = await fixture.CallToolAsync(tool, new JsonObject { ["sort"] = sort });

        McpHarnessFixtureBase.IsError(call).Should().BeTrue(call.ToJsonString());
        call["_meta"]!["errorCode"]!.GetValue<string>().Should().Be(McpErrorCodes.InvalidPayload);
    }
}
