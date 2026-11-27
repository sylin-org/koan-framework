using System.Security.Claims;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

[Mcp("Work order")]
[Access(read: Access.Anyone, write: Access.Anyone)]
public sealed class WorkOrder : Entity
{
    public string Title { get; set; } = "";

    public string Status { get; set; } = "open";

    [Pii]
    public string RequesterEmail { get; set; } = "";

    [Classified("internal")]
    public string InternalNotes { get; set; } = "";

    [Version]
    public long RowVersion { get; set; }

    [Mcp("Approve an open work order.")]
    public async Task<WorkOrder> Approve(string note, CancellationToken ct = default)
    {
        if (string.Equals(Status, "approved", StringComparison.OrdinalIgnoreCase))
        {
            throw new Refusal(Reason.Conflict("already-approved", "Work order is already approved."));
        }

        Status = "approved";
        Title = $"{Title} [{note}]";
        return await this.Save(ct);
    }
}

[Route("api/work-orders")]
public sealed class WorkOrdersController : EntityController<WorkOrder>;

[Prompt("Approve work orders using the available tools.")]
[Tools<WorkOrder>]
public sealed class WorkOrderApprovalAgent : AiAgent;

public sealed class DomainVerbToolsFixture : McpHarnessFixtureBase
{
    public readonly List<string> ObservedToolMessages = [];
    public IReadOnlyList<AiToolDefinition>? ObservedTools;

    protected override void ConfigureMcp(McpServerOptions options)
    {
        options.AllowedEntities.Add(nameof(WorkOrder));
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddKoanControllersFrom<WorkOrdersController>();
        services.AddInMemoryAi(ai => ai.StubChatResponse(req =>
        {
            ObservedTools = req.Tools;
            var toolMsg = req.Messages.LastOrDefault(m => string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase));
            if (toolMsg is null)
            {
                var approveTool = req.Tools?.FirstOrDefault(t =>
                    t.Name.Equals("work_order_approve", StringComparison.OrdinalIgnoreCase));
                return new AiChatResponse
                {
                    Text = "",
                    FinishReason = "tool_calls",
                    ToolCalls =
                    [
                        new AiToolCall
                        {
                            Id = "call-approve-1",
                            Name = approveTool?.Name ?? "work_order_approve",
                            ArgumentsJson = """{"id":"wo-agent-1","note":"agent-ok"}"""
                        }
                    ]
                };
            }

            ObservedToolMessages.Add(toolMsg.Content);
            return new AiChatResponse
            {
                Text = $"Approved result: {toolMsg.Content}",
                FinishReason = "stop"
            };
        }));
    }
}

public sealed class DomainVerbToolsSpec(DomainVerbToolsFixture fixture) : IClassFixture<DomainVerbToolsFixture>
{
    [Fact]
    public async Task Tools_list_exposes_domain_verb_schema_with_id_expectedVersion_and_method_parameters()
    {
        var tool = await fixture.GetWireToolAsync("work_order_approve", TestContext.Current.CancellationToken);
        tool.Should().NotBeNull("domain verb [Mcp] methods on [Mcp] entities must appear in tools/list");

        var props = tool!["inputSchema"]?["properties"]?.AsObject();
        props.Should().NotBeNull();
        props!.ContainsKey("id").Should().BeTrue();
        props.ContainsKey("expectedVersion").Should().BeTrue("[Version] entity should project expectedVersion");
        props.ContainsKey("note").Should().BeTrue();

        var required = tool["inputSchema"]?["required"]?.AsArray().Select(n => n?.GetValue<string>()).ToArray();
        required.Should().Contain(["id", "note"]);
    }

    [Fact]
    public async Task Domain_verb_loads_entity_enforces_expectedVersion_translates_Refusal_to_Problem_and_redacts_Classified_and_Pii()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var seeded = await WorkOrder.Upsert(new WorkOrder
            {
                Id = "wo-1",
                Title = "Replace valve",
                Status = "open",
                RequesterEmail = "requester.secret@example.com",
                InternalNotes = "top-secret-vendor-cost"
            });

            // 1. Mismatched expectedVersion fails with 412 concurrency Problem
            var staleCall = await fixture.CallToolAsync("work_order_approve", new JsonObject
            {
                ["id"] = "wo-1",
                ["expectedVersion"] = seeded.RowVersion + 99,
                ["note"] = "should-fail"
            }, TestContext.Current.CancellationToken);

            McpHarnessFixtureBase.IsError(staleCall).Should().BeTrue();
            McpHarnessFixtureBase.IsShortCircuited(staleCall).Should().BeTrue();
            staleCall["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("rejected");
            staleCall["_meta"]?["shortCircuit"]?["status"]?.GetValue<int>().Should().Be(412);
            staleCall["_meta"]?["shortCircuit"]?["word"]?.GetValue<string>().Should().Be("concurrency");

            // 2. Matching expectedVersion executes verb, persists state, and redacts [Pii] and [Classified]
            var okCall = await fixture.CallToolAsync("work_order_approve", new JsonObject
            {
                ["id"] = "wo-1",
                ["expectedVersion"] = seeded.RowVersion,
                ["note"] = "verified"
            }, TestContext.Current.CancellationToken);

            McpHarnessFixtureBase.IsError(okCall).Should().BeFalse();
            var okText = McpHarnessFixtureBase.ContentText(okCall)!;
            okText.Should().Contain("Replace valve [verified]");
            okText.Should().Contain("approved");
            okText.Should().NotContain("requester.secret@example.com", "[Pii] property must be redacted from domain verb response");
            okText.Should().NotContain("top-secret-vendor-cost", "[Classified] property must be redacted from domain verb response");
            okText.Should().NotContain("requesterEmail");
            okText.Should().NotContain("internalNotes");

            // 3. Re-invoking throws Refusal -> translated to MCP Problem with conflict word
            var refusedCall = await fixture.CallToolAsync("work_order_approve", new JsonObject
            {
                ["id"] = "wo-1",
                ["note"] = "second-time"
            }, TestContext.Current.CancellationToken);

            McpHarnessFixtureBase.IsError(refusedCall).Should().BeTrue();
            McpHarnessFixtureBase.IsShortCircuited(refusedCall).Should().BeTrue();
            refusedCall["_meta"]?["errorCode"]?.GetValue<string>().Should().Be("rejected");
            refusedCall["_meta"]?["shortCircuit"]?["word"]?.GetValue<string>().Should().Be("already-approved");
            refusedCall["_meta"]?["shortCircuit"]?["detail"]?.GetValue<string>().Should().Contain("already approved");
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }

    [Fact]
    public async Task AiAgent_invokes_domain_verb_tool_via_Tools_attribute_and_observes_redacted_result()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            await WorkOrder.Upsert(new WorkOrder
            {
                Id = "wo-agent-1",
                Title = "Inspect pump",
                Status = "open",
                RequesterEmail = "private.agent@example.com",
                InternalNotes = "classified-budget-code"
            });

            fixture.ObservedToolMessages.Clear();
            var answer = await WorkOrderApprovalAgent.Ask(
                "Please approve work order wo-agent-1.",
                user: new ClaimsPrincipal(),
                ct: TestContext.Current.CancellationToken);

            answer.Should().Contain("Inspect pump [agent-ok]");
            answer.Should().NotContain("private.agent@example.com");
            answer.Should().NotContain("classified-budget-code");

            fixture.ObservedTools.Should().NotBeNull();
            fixture.ObservedTools!.Select(t => t.Name).Should().Contain("work_order_approve");
            fixture.ObservedToolMessages.Should().ContainSingle();
            fixture.ObservedToolMessages[0].Should().Contain("Inspect pump [agent-ok]");
            fixture.ObservedToolMessages[0].Should().NotContain("private.agent@example.com");
            fixture.ObservedToolMessages[0].Should().NotContain("classified-budget-code");

            var updated = await WorkOrder.Get("wo-agent-1", TestContext.Current.CancellationToken);
            updated.Should().NotBeNull();
            updated!.Status.Should().Be("approved");
            updated.Title.Should().Be("Inspect pump [agent-ok]");
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }
}
