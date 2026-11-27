using System.Security.Claims;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

[Mcp("Customer orders")]
[Access(read: Access.Anyone, write: "is:admin", remove: "is:admin")]
public sealed class AgentCustomerOrder : Entity
{
    public string OrderNumber { get; set; } = "";

    [Pii]
    public string CustomerEmail { get; set; } = "";

    public decimal Total { get; set; }
}

[Mcp("Read-only catalog item")]
[Access(read: Access.Anyone)]
public sealed class AgentCatalogItem : Entity
{
    public string Sku { get; set; } = "";
    public string Title { get; set; } = "";
}

[Route("api/agent-catalog-items")]
public sealed class AgentCatalogItemsController : EntityReadController<AgentCatalogItem>;

[Prompt("Answer questions about customer orders and catalog items using the available tools.")]
[Tools<AgentCustomerOrder, AgentCatalogItem>]
public sealed class CustomerSupportAgent : AiAgent;

public sealed class AiAgentMcpToolsFixture : McpHarnessFixtureBase
{
    public readonly List<string> ObservedToolMessages = [];
    public IReadOnlyList<AiToolDefinition>? ObservedTools;

    protected override void ConfigureMcp(McpServerOptions options)
    {
        options.AllowedEntities.Add(nameof(AgentCustomerOrder));
        options.AllowedEntities.Add(nameof(AgentCatalogItem));
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddKoanControllersFrom<AgentCatalogItemsController>();
        services.AddInMemoryAi(ai => ai.StubChatResponse(req =>
        {
            ObservedTools = req.Tools;
            var toolMsg = req.Messages.LastOrDefault(m => string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase));
            if (toolMsg is null)
            {
                var orderTool = req.Tools?.FirstOrDefault(t => t.Name.EndsWith("_get_by_id", StringComparison.OrdinalIgnoreCase)
                    && t.Name.Contains("agent_customer_order", StringComparison.OrdinalIgnoreCase));
                return new AiChatResponse
                {
                    Text = "",
                    FinishReason = "tool_calls",
                    ToolCalls =
                    [
                        new AiToolCall
                        {
                            Id = "call-1",
                            Name = orderTool?.Name ?? "agent_customer_order_get_by_id",
                            ArgumentsJson = """{"id":"ord-100"}"""
                        }
                    ]
                };
            }

            ObservedToolMessages.Add(toolMsg.Content);
            return new AiChatResponse
            {
                Text = $"Order verified: {toolMsg.Content}",
                FinishReason = "stop"
            };
        }));
    }
}

public sealed class AiAgentMcpToolsSpec(AiAgentMcpToolsFixture fixture) : IClassFixture<AiAgentMcpToolsFixture>
{
    [Fact]
    public async Task Tool_provider_respects_EntityReadController_Access_gates_and_redacts_Pii_from_schemas()
    {
        var provider = fixture.Services.GetRequiredService<IAiToolProvider>();

        var catalogTools = await provider.GetToolsAsync([typeof(AgentCatalogItem)], principal: null);
        catalogTools.Should().NotBeEmpty();
        catalogTools.Select(t => t.Name).Should().NotContain(n =>
            n.Contains("upsert", StringComparison.OrdinalIgnoreCase)
            || n.Contains("patch", StringComparison.OrdinalIgnoreCase)
            || n.Contains("delete", StringComparison.OrdinalIgnoreCase),
            "EntityReadController<T> must not expose write tools");

        var anonOrderTools = await provider.GetToolsAsync([typeof(AgentCustomerOrder)], principal: null);
        anonOrderTools.Select(t => t.Name).Should().NotContain(n =>
            n.Contains("upsert", StringComparison.OrdinalIgnoreCase)
            || n.Contains("patch", StringComparison.OrdinalIgnoreCase)
            || n.Contains("delete", StringComparison.OrdinalIgnoreCase),
            "anonymous caller cannot see [Access(write: \"is:admin\")] tools");

        var admin = McpHarnessFixtureBase.Principal("admin-1", "admin");
        var adminOrderTools = await provider.GetToolsAsync([typeof(AgentCustomerOrder)], admin);
        var upsertTool = adminOrderTools.Should().ContainSingle(t => t.Name.EndsWith("_upsert", StringComparison.OrdinalIgnoreCase)).Which;

        var schema = JsonNode.Parse(upsertTool.ParametersSchema!)!.AsObject();
        var modelProps = schema["properties"]!["model"]!["properties"]!.AsObject();
        modelProps.ContainsKey("orderNumber").Should().BeTrue();
        modelProps.ContainsKey("customerEmail").Should().BeFalse("[Pii] properties must be redacted from MCP schemas");
    }

    [Fact]
    public async Task AiAgent_executes_governed_Mcp_tools_end_to_end_and_redacts_Pii_in_tool_responses()
    {
        await AgentCustomerOrder.Upsert(new AgentCustomerOrder
        {
            Id = "ord-100",
            OrderNumber = "SO-2026-100",
            CustomerEmail = "alice.private@example.com",
            Total = 149.50m
        });

        fixture.ObservedToolMessages.Clear();
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var answer = await CustomerSupportAgent.Ask("Check order ord-100", user: new ClaimsPrincipal());

            answer.Should().Contain("SO-2026-100");
            answer.Should().NotContain("alice.private@example.com", "[Pii] must be redacted from tool responses");
            answer.Should().NotContain("customerEmail");

            fixture.ObservedTools.Should().NotBeNull();
            fixture.ObservedTools!.Select(t => t.Name).Should().Contain(n => n.Contains("agent_customer_order", StringComparison.OrdinalIgnoreCase));
            fixture.ObservedTools.Select(t => t.Name).Should().Contain(n => n.Contains("agent_catalog_item", StringComparison.OrdinalIgnoreCase));
            fixture.ObservedToolMessages.Should().ContainSingle();
            fixture.ObservedToolMessages[0].Should().Contain("SO-2026-100").And.NotContain("alice.private@example.com");
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }
}
