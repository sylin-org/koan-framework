using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>
/// SEC-0045 §3: an MCP tool result asks the agent egress question of every member it serializes, nested ones included.
/// A member that may not leave to an agent is absent from the result; the rest of the Entity is there.
/// </summary>
/// <remarks>
/// The fixture declares <c>[Privileged]</c>, which answers the agent question exactly as <c>[Pii]</c> does. A
/// <c>[Pii]</c> Entity here would refuse this assembly's hosts: they do not reference Koan.Classification, and SEC-0045 §1
/// refuses an encrypt-at-rest declaration with no realization.
/// </remarks>
public sealed class AgentEgressMcpSpec(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string Sam = "sam";

    private string GetTool => forum.Services.GetRequiredService<McpEntityRegistry>().Registrations
        .Single(static registration => registration.EntityType == typeof(AgentEgressCard))
        .Tools.Single(static tool => tool.Operation == EntityEndpointOperationKind.GetById && !tool.IsSemanticSearch && !tool.IsSearch
            && tool.DomainMethod is null && tool.ControllerAction is null)
        .Name;

    [Fact]
    public async Task An_mcp_tool_result_carries_neither_a_member_withheld_from_agents_nor_one_nested_in_an_owned_object()
    {
        var ct = TestContext.Current.CancellationToken;
        AgentEgressCard card;
        using (forum.App())
        {
            card = await new AgentEgressCard
            {
                Title = "visible-title",
                Note = "hidden-note-7731",
                Owner = new AgentEgressOwner { Name = "visible-owner", Phone = "hidden-phone-5521" },
            }.Save(ct);
        }

        var answer = await forum.Tool(GetTool, new JsonObject { ["id"] = card.Id }, Sam);

        answer.Failed.Should().BeFalse(answer.ToString());
        answer.Text.Should().Contain("visible-title").And.Contain("visible-owner");
        answer.Text.Should().NotContain("hidden-note-7731", "a member withheld from agents is not in a tool result");
        answer.Text.Should().NotContain("hidden-phone-5521", "a nested member withheld from agents is not in a tool result");
    }
}

[Mcp(Name = "agent_egress_card", Description = "A card with members withheld from agents")]
public sealed class AgentEgressCard : Entity
{
    public string Title { get; set; } = "";

    [Privileged] public string Note { get; set; } = "";

    public AgentEgressOwner Owner { get; set; } = new();
}

public sealed class AgentEgressOwner
{
    public string Name { get; set; } = "";

    [Privileged] public string Phone { get; set; } = "";
}
