using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Provenance;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Mcp.Operations.IntegrationTests;

[Storage(Name = "mcp_ops_schema_probes", ReadOnly = true)]
public sealed class SchemaProbeItem : Entity
{
    public string Label { get; set; } = "";
}

public sealed class SchemaOpsEnabledFixture : McpHarnessFixtureBase
{
    protected override void ConfigureAppConfiguration(IConfigurationBuilder configuration)
        => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:Mcp:Operations:Schema"] = "true"
        });
}

public sealed class SchemaOpsDisabledFixture : McpHarnessFixtureBase
{
}

/// <summary>
/// DATA-0183 (05 section 6, 07): the <c>schema</c> operational toolset (<c>koan_schema_investigate</c>) — flag-off
/// absence, <c>@ops:schema</c> grant enforcement for ungranted/anonymous/STDIO callers, read-only tool annotation,
/// catalog-only report and <c>entity-unknown</c> responses, and <c>McpOperationsModule</c> provenance reporting.
/// </summary>
public sealed class SchemaToolsetEnabledSpec(SchemaOpsEnabledFixture fx) : IClassFixture<SchemaOpsEnabledFixture>
{
    private const string ToolName = "koan_schema_investigate";

    private static ClaimsPrincipal Agent(string subject)
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "Test"));

    [Fact]
    public async Task Tool_is_listed_with_read_only_hint_and_module_report_lists_schema()
    {
        var tools = await fx.ListToolsAsync();
        var tool = tools.OfType<JsonObject>().SingleOrDefault(static t => t["name"]?.GetValue<string>() == ToolName);
        tool.Should().NotBeNull();
        tool!["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();

        var opsDescriptions = fx.Services.GetRequiredService<IProvenanceRegistry>()
            .CurrentSnapshot.Pillars
            .SelectMany(static pillar => pillar.Modules)
            .Select(static module => module.Description)
            .Where(static desc => desc is not null && desc.Contains("mcp.ops:", StringComparison.Ordinal))
            .ToArray();

        opsDescriptions.Should().ContainSingle().Which
            .Should().Contain("available jobs,cache,schema")
            .And.Contain("enabled schema");
    }

    [Fact]
    public async Task Ungranted_anonymous_and_stdio_callers_are_refused()
    {
        var args = new JsonObject { ["entity"] = typeof(SchemaProbeItem).FullName };

        var ungranted = await fx.CallToolAsAsync(ToolName, args, Agent("no-schema-grant"));
        McpHarnessFixtureBase.IsError(ungranted).Should().BeTrue();
        McpHarnessFixtureBase.ContentText(ungranted).Should().Contain("@ops:schema");
        ungranted["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("gated");
        ungranted["_meta"]?["status"]?.GetValue<int>().Should().Be(403);

        var anonymous = await fx.CallToolAsAsync(ToolName, args, new ClaimsPrincipal());
        McpHarnessFixtureBase.IsError(anonymous).Should().BeTrue();
        McpHarnessFixtureBase.ContentText(anonymous).Should().Contain("@ops:schema");
        anonymous["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("gated");
        anonymous["_meta"]?["status"]?.GetValue<int>().Should().Be(401);

        var stdio = await fx.CallToolAsync(ToolName, args);
        McpHarnessFixtureBase.IsError(stdio).Should().BeTrue();
        McpHarnessFixtureBase.ContentText(stdio).Should().Contain("@ops:schema");
        stdio["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("gated");
        stdio["_meta"]?["status"]?.GetValue<int>().Should().Be(401);
    }

    [Fact]
    public async Task Granted_caller_receives_investigation_report_and_entity_unknown_for_missing_type()
    {
        await new AgentGrant { Subject = "schema-agent", Resource = "@ops:schema" }.Save();
        var caller = Agent("schema-agent");

        var ok = await fx.CallToolAsAsync(
            ToolName,
            new JsonObject { ["entity"] = typeof(SchemaProbeItem).FullName },
            caller);

        McpHarnessFixtureBase.IsError(ok).Should().BeFalse(McpHarnessFixtureBase.ContentText(ok));
        var reportJson = JsonNode.Parse(McpHarnessFixtureBase.ContentText(ok)!)!.AsObject();
        reportJson["entity"]!.GetValue<string>().Should().Be(typeof(SchemaProbeItem).FullName);
        reportJson["source"]!.GetValue<string>().Should().Be("Default");
        reportJson["provider"]!.GetValue<string>().Should().BeEquivalentTo("inmemory");
        reportJson["paradigm"]!.GetValue<string>().Should().Be(nameof(SchemaParadigm.Unknown));
        reportJson["readOnly"]!.GetValue<bool>().Should().BeTrue();
        reportJson["readOnlyReason"]!.GetValue<string>().Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        reportJson["findings"]!.AsArray()
            .Select(static f => f!["code"]!.GetValue<string>())
            .Should().Contain(SchemaInvestigationCodes.InvestigationUnsupported);

        var shortName = await fx.CallToolAsAsync(
            ToolName,
            new JsonObject { ["entity"] = nameof(SchemaProbeItem) },
            caller);
        McpHarnessFixtureBase.IsError(shortName).Should().BeFalse(McpHarnessFixtureBase.ContentText(shortName));
        JsonNode.Parse(McpHarnessFixtureBase.ContentText(shortName)!)!["entity"]!.GetValue<string>()
            .Should().Be(typeof(SchemaProbeItem).FullName);

        var unknown = await fx.CallToolAsAsync(
            ToolName,
            new JsonObject { ["entity"] = "NoSuchSchemaEntity" },
            caller);
        McpHarnessFixtureBase.IsError(unknown).Should().BeFalse(McpHarnessFixtureBase.ContentText(unknown));
        var unknownJson = JsonNode.Parse(McpHarnessFixtureBase.ContentText(unknown)!)!.AsObject();
        unknownJson["error"]!.GetValue<string>().Should().Be(SchemaInvestigationCodes.EntityUnknown);
        unknownJson["entity"]!.GetValue<string>().Should().Be("NoSuchSchemaEntity");
    }
}

public sealed class SchemaToolsetDisabledSpec(SchemaOpsDisabledFixture fx) : IClassFixture<SchemaOpsDisabledFixture>
{
    private const string ToolName = "koan_schema_investigate";

    [Fact]
    public async Task Schema_tool_is_absent_when_flag_is_off()
    {
        var tools = await fx.ListToolsAsync();
        tools.Select(static t => t!["name"]?.GetValue<string>())
            .Should().NotContain(ToolName);

        await new AgentGrant { Subject = "schema-disabled-agent", Resource = "@ops:schema" }.Save();
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "schema-disabled-agent")], "Test"));
        var call = await fx.CallToolAsAsync(
            ToolName,
            new JsonObject { ["entity"] = typeof(SchemaProbeItem).FullName },
            caller);

        McpHarnessFixtureBase.IsError(call).Should().BeTrue();
        call["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("absent");
        call["_meta"]?["status"]?.GetValue<int>().Should().Be(404);
    }
}
