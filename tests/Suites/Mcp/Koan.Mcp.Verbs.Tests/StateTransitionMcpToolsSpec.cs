using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

public sealed class StateTransitionMcpFixture : ForumFixture
{
    protected override void Compose(IServiceCollection services)
        => services.TryAddScoped<EntityAccess<GovernedCase>, GovernedCaseAccess>();
}

public sealed class StateTransitionMcpToolsSpec(StateTransitionMcpFixture forum)
    : IClassFixture<StateTransitionMcpFixture>
{
    private const string Mara = "mara";
    private const string MaraApprover = "mara;role=approver";
    private const string Sam = "sam";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tools_list_projects_state_transitions_and_hides_gated_verbs_from_unprivileged_callers()
    {
        var regularTools = await forum.Tools(Mara);
        var regularNames = regularTools.Select(static t => t["name"]!.GetValue<string>()).ToArray();
        regularNames.Should().Contain("governed_case_submit");
        regularNames.Should().NotContain("governed_case_approve",
            "approve requires role:approver and must be hidden from callers lacking that role");

        var approverTools = await forum.Tools(MaraApprover);
        var approverNames = approverTools.Select(static t => t["name"]!.GetValue<string>()).ToArray();
        approverNames.Should().Contain("governed_case_submit");
        approverNames.Should().Contain("governed_case_approve");

        var approveTool = approverTools.Single(static t => t["name"]!.GetValue<string>() == "governed_case_approve");
        var props = approveTool["inputSchema"]!["properties"]!.AsObject();
        props.Should().ContainKey("id");
        props.Should().ContainKey("decisionNote");
        props.Should().ContainKey("expectedVersion");
        props.Should().ContainKey("set");
        props.Should().NotContainKey("internalSecret",
            "[Privileged] members must never be advertised in transition input schemas");
    }

    [Fact]
    public async Task Tools_call_executes_transitions_with_EntityAccess_Privileged_redaction_and_409_refusal()
    {
        GovernedCase maraCase;
        using (forum.App())
        {
            maraCase = await new GovernedCase
            {
                OwnerId = Mara,
                Title = "Escalation",
                InternalSecret = "classified-token"
            }.Save(Ct);
        }

        // Non-owner cannot submit Mara's case (EntityAccess<GovernedCase> Constrain(Update) -> 404)
        var nonOwnerSubmit = await forum.Tool(
            "governed_case_submit",
            new JsonObject { ["id"] = maraCase.Id },
            Sam);
        nonOwnerSubmit.Failed.Should().BeTrue(nonOwnerSubmit.ToString());
        nonOwnerSubmit.Status.Should().Be(404);
        nonOwnerSubmit.Kind.Should().Be("not_found");

        // Owner submits -> 200 OK, status transitions to InReview, [Privileged] field is redacted
        var ownerSubmit = await forum.Tool(
            "governed_case_submit",
            new JsonObject { ["id"] = maraCase.Id },
            Mara);
        ownerSubmit.Failed.Should().BeFalse(ownerSubmit.ToString());
        var submittedJson = JsonNode.Parse(ownerSubmit.Text)!.AsObject();
        submittedJson["status"]!.GetValue<string>().Should().Be("InReview");
        submittedJson.ContainsKey("internalSecret").Should().BeFalse(
            "[Privileged] fields must be scrubbed from transition tool outputs");

        // Submitting again from InReview -> 409 Conflict (word: "transition")
        var duplicateSubmit = await forum.Tool(
            "governed_case_submit",
            new JsonObject { ["id"] = maraCase.Id },
            Mara);
        duplicateSubmit.Failed.Should().BeTrue(duplicateSubmit.ToString());
        duplicateSubmit.Status.Should().Be(409);
        duplicateSubmit.Word.Should().Be("transition");

        // Approver approves with decisionNote -> 200 OK, status transitions to Approved, [Privileged] still absent
        var approved = await forum.Tool(
            "governed_case_approve",
            new JsonObject { ["id"] = maraCase.Id, ["decisionNote"] = "Verified and approved" },
            MaraApprover);
        approved.Failed.Should().BeFalse(approved.ToString());
        var approvedJson = JsonNode.Parse(approved.Text)!.AsObject();
        approvedJson["status"]!.GetValue<string>().Should().Be("Approved");
        approvedJson["decisionNote"]!.GetValue<string>().Should().Be("Verified and approved");
        approvedJson.ContainsKey("internalSecret").Should().BeFalse();
    }
}

public enum GovernedCaseStatus
{
    Draft,
    InReview,
    Approved
}

[Mcp("Governed case")]
[Access(all: Access.Authenticated)]
[StorageName("governed_cases")]
public sealed class GovernedCase : Entity, IConfiguredEntity
{
    public string OwnerId { get; set; } = "";
    public string Title { get; set; } = "";
    public GovernedCaseStatus Status { get; set; } = GovernedCaseStatus.Draft;
    public string? DecisionNote { get; set; }

    [Privileged]
    public string? InternalSecret { get; set; }

    public static void Configure() => GovernedCase.Lifecycle.States(c => c.Status, s => s
        .Initial(GovernedCaseStatus.Draft)
        .On("submit", from: GovernedCaseStatus.Draft, to: GovernedCaseStatus.InReview)
        .On("approve", from: GovernedCaseStatus.InReview, to: GovernedCaseStatus.Approved,
            access: "role:approver",
            guard: c => !string.IsNullOrWhiteSpace(c.DecisionNote)));
}

public sealed class GovernedCaseAccess : EntityAccess<GovernedCase>
{
    public override IAccessFilter<GovernedCase> Constrain(IAccessFilter<GovernedCase> q, AccessAction action)
        => q.Where(c => c.OwnerId == CurrentUserId);
}

[Route("api/governed-cases")]
public sealed class GovernedCasesController : EntityController<GovernedCase>;
