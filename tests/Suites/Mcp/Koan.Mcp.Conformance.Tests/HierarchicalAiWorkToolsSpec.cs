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
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

[Mcp("Hierarchy order")]
[Access(read: Access.Anyone, write: Access.Anyone)]
public sealed class HierarchyOrder : Entity
{
    public string OrderNumber { get; set; } = "";
    public string CatalogItemId { get; set; } = "";

    [Pii]
    public string BuyerEmail { get; set; } = "";
}

[Mcp("Hierarchy catalog item")]
[Access(read: Access.Anyone)]
public sealed class HierarchyCatalogItem : Entity
{
    public string Sku { get; set; } = "";
    public string Title { get; set; } = "";
}

[Route("api/hierarchy-catalog-items")]
public sealed class HierarchyCatalogItemsController : EntityReadController<HierarchyCatalogItem>;

public sealed record EnrichedOrderReport(string OrderNumber, string Tier);

[Mcp("Enrich hierarchy order")]
[Access(read: Access.Anyone)]
public sealed class HierarchyOrderPlaybook : AiPlaybook<HierarchyOrder, EnrichedOrderReport>
{
    public static Task<EnrichedOrderReport> Run(HierarchyOrder order, CancellationToken ct = default)
        => Ai.Understand<EnrichedOrderReport>($"Order {order.OrderNumber}", ct: ct);
}

[Prompt("Look up catalog items by id using tools.")]
[Tools<HierarchyCatalogItem>]
public sealed class HierarchyCatalogSubAgent : AiAgent;

[Prompt("Coordinate order enrichment using entity, playbook, and sub-agent tools.")]
[Tools<HierarchyOrder, HierarchyOrderPlaybook, HierarchyCatalogSubAgent>]
public sealed class HierarchyCoordinatorAgent : AiAgent;

public sealed class HierarchicalAiWorkToolsFixture : McpHarnessFixtureBase
{
    public readonly List<string> ObservedCoordinatorTools = [];
    public readonly List<string> ObservedToolResults = [];

    protected override void ConfigureMcp(McpServerOptions options)
    {
        options.AllowedEntities.Add(nameof(HierarchyOrder));
        options.AllowedEntities.Add(nameof(HierarchyCatalogItem));
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddKoanControllersFrom<HierarchyCatalogItemsController>();
        services.AddInMemoryAi(ai => ai.StubChatResponse(req =>
        {
            if (string.Equals(req.Options?.ResponseSchemaName, nameof(EnrichedOrderReport), StringComparison.OrdinalIgnoreCase))
            {
                return new AiChatResponse
                {
                    Text = """{"orderNumber":"ORD-HIER-1","tier":"Express"}""",
                    Finish = AiFinishReason.Stop
                };
            }

            var isCoordinator = req.Tools?.Any(t => t.Name == "hierarchy_order_playbook") == true;
            if (isCoordinator)
            {
                ObservedCoordinatorTools.Clear();
                ObservedCoordinatorTools.AddRange(req.Tools!.Select(static t => t.Name));

                var toolResults = req.Messages.Where(m => string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase)).ToList();
                if (toolResults.Count == 0)
                {
                    return new AiChatResponse
                    {
                        Text = "",
                        Finish = AiFinishReason.ToolCalls,
                        ToolCalls =
                        [
                            new AiToolCall
                            {
                                Id = "coord-pb-1",
                                Name = "hierarchy_order_playbook",
                                ArgumentsJson = """{"id":"hier-ord-1"}"""
                            },
                            new AiToolCall
                            {
                                Id = "coord-sub-1",
                                Name = "hierarchy_catalog_sub_agent",
                                ArgumentsJson = """{"prompt":"Lookup item hier-cat-1"}"""
                            }
                        ]
                    };
                }

                ObservedToolResults.AddRange(toolResults.Select(static m => m.Content));
                return new AiChatResponse
                {
                    Text = $"Coordinated: {string.Join(" | ", toolResults.Select(static m => m.Content))}",
                    Finish = AiFinishReason.Stop
                };
            }

            var isSubAgent = req.Tools?.Any(t => t.Name.Contains("hierarchy_catalog_item", StringComparison.OrdinalIgnoreCase)) == true;
            if (isSubAgent)
            {
                var subToolMsg = req.Messages.LastOrDefault(m => string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase));
                if (subToolMsg is null)
                {
                    return new AiChatResponse
                    {
                        Text = "",
                        Finish = AiFinishReason.ToolCalls,
                        ToolCalls =
                        [
                            new AiToolCall
                            {
                                Id = "sub-cat-1",
                                Name = "hierarchy_catalog_item_get_by_id",
                                ArgumentsJson = """{"id":"hier-cat-1"}"""
                            }
                        ]
                    };
                }

                return new AiChatResponse
                {
                    Text = $"CatalogSubResult: {subToolMsg.Content}",
                    Finish = AiFinishReason.Stop
                };
            }

            return new AiChatResponse { Text = "Unexpected request", Finish = AiFinishReason.Stop };
        }));
    }
}

public sealed class HierarchicalAiWorkToolsSpec(HierarchicalAiWorkToolsFixture fixture)
    : IClassFixture<HierarchicalAiWorkToolsFixture>
{
    [Fact]
    public async Task Mcp_exposes_decorated_AiPlaybook_and_invokes_it_by_entity_id()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var playbookTool = await fixture.GetWireTool("hierarchy_order_playbook", TestContext.Current.CancellationToken);
            playbookTool.Should().NotBeNull("AiPlaybook decorated with [Mcp] must be exposed on MCP tools/list");

            var schemaProps = playbookTool!["inputSchema"]?["properties"]?.AsObject();
            schemaProps.Should().NotBeNull();
            schemaProps!.ContainsKey("id").Should().BeTrue();

            // Sub-agent and coordinator without [Mcp] must NOT leak onto top-level MCP tools/list.
            (await fixture.GetWireTool("hierarchy_catalog_sub_agent", TestContext.Current.CancellationToken)).Should().BeNull();
            (await fixture.GetWireTool("hierarchy_coordinator_agent", TestContext.Current.CancellationToken)).Should().BeNull();

            await HierarchyOrder.Upsert(new HierarchyOrder
            {
                Id = "hier-ord-pb",
                OrderNumber = "ORD-HIER-1",
                CatalogItemId = "hier-cat-1",
                BuyerEmail = "buyer.hidden@example.com"
            }, TestContext.Current.CancellationToken);

            var result = await fixture.CallTool(
                "hierarchy_order_playbook",
                new JsonObject { ["id"] = "hier-ord-pb" },
                TestContext.Current.CancellationToken);

            McpHarnessFixtureBase.IsError(result).Should().BeFalse();
            var text = McpHarnessFixtureBase.ContentText(result)!;
            text.Should().Contain("ORD-HIER-1");
            text.Should().Contain("Express");
            text.Should().NotContain("buyer.hidden@example.com");
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }

    [Fact]
    public async Task Coordinator_agent_with_Tools_TEntity_TPlaybook_TSubAgent_invokes_hierarchical_tools()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            await HierarchyOrder.Upsert(new HierarchyOrder
            {
                Id = "hier-ord-1",
                OrderNumber = "ORD-HIER-1",
                CatalogItemId = "hier-cat-1",
                BuyerEmail = "secret.buyer@example.com"
            }, TestContext.Current.CancellationToken);

            await HierarchyCatalogItem.Upsert(new HierarchyCatalogItem
            {
                Id = "hier-cat-1",
                Sku = "SKU-404-PRO",
                Title = "Precision Hydroponic Sensor"
            }, TestContext.Current.CancellationToken);

            fixture.ObservedCoordinatorTools.Clear();
            fixture.ObservedToolResults.Clear();

            var answer = await HierarchyCoordinatorAgent.Ask(
                "Enrich order hier-ord-1 and inspect catalog item hier-cat-1.",
                user: new ClaimsPrincipal(),
                ct: TestContext.Current.CancellationToken);

            fixture.ObservedCoordinatorTools.Should().Contain("hierarchy_order_get_by_id");
            fixture.ObservedCoordinatorTools.Should().Contain("hierarchy_order_playbook");
            fixture.ObservedCoordinatorTools.Should().Contain("hierarchy_catalog_sub_agent");
            fixture.ObservedCoordinatorTools.Should().NotContain("hierarchy_catalog_item_get_by_id",
                "only the sub-agent holds [Tools<HierarchyCatalogItem>], not the coordinator");

            answer.Should().Contain("ORD-HIER-1");
            answer.Should().Contain("Express");
            answer.Should().Contain("SKU-404-PRO");
            answer.Should().Contain("Precision Hydroponic Sensor");
            answer.Should().NotContain("secret.buyer@example.com");
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }
}
