using System.Security.Claims;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Web.Authorization;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>
/// O17: one transition has one answer on every surface. The same user on the same row is admitted or refused alike by the
/// HTTP route, the MCP tool and <c>Entity.Transition(user)</c>, with the entity's write ladder, server-side agent grants
/// (SEC-0005), the <c>EntityAccess</c> update constraint and the declared <c>[Access]</c> deciding each.
/// </summary>
public sealed class OneTransitionAnswerSpec(StateTransitionMcpFixture forum) : IClassFixture<StateTransitionMcpFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_agent_denied_by_its_token_transitions_directly_exactly_when_its_server_side_grant_lets_HTTP_and_MCP()
    {
        var agent = $"agent-{Guid.CreateVersion7():n}";

        (await Answers(agent, agent)).Should().Equal(Outcome.Forbidden, Outcome.Forbidden, Outcome.Forbidden);
        (await AllowsApprove(agent, agent)).Should().BeFalse("the token holds no approver role, so no surface lists approve");

        using (forum.App())
            await new AgentGrant { Subject = agent, Capability = "is:approver", Resource = nameof(GovernedCase) }.Save(Ct);

        (await Answers(agent, agent)).Should().Equal(Outcome.Allowed, Outcome.Allowed, Outcome.Allowed);
        (await AllowsApprove(agent, agent)).Should().BeTrue("the grant the endpoint honours admits the direct transition too");
    }

    [Fact]
    public async Task A_row_the_access_constraint_excludes_is_refused_directly_as_it_is_over_HTTP_and_MCP()
    {
        var owner = $"owner-{Guid.CreateVersion7():n}";
        var stranger = $"stranger-{Guid.CreateVersion7():n};role=approver";

        (await Answers(owner, stranger)).Should().Equal(Outcome.Absent, Outcome.Absent, Outcome.Absent);
        (await AllowsApprove(owner, stranger)).Should().BeFalse();
    }

    [Theory]
    [InlineData("self", "self;role=approver")]
    [InlineData("self", "self")]
    [InlineData("self", "other;role=approver")]
    [InlineData("self", "other")]
    public async Task The_three_surfaces_agree_for_the_same_user_and_row(string ownerTag, string userTag)
    {
        var run = Guid.CreateVersion7().ToString("n");
        var owner = $"{ownerTag}-{run}";
        var user = $"{userTag.Split(';')[0]}-{run}{(userTag.Contains(';') ? ";" + userTag.Split(';', 2)[1] : "")}";

        var answers = await Answers(owner, user);
        answers.Distinct().Should().ContainSingle($"HTTP, MCP and Entity.Transition answered {string.Join(", ", answers)}");
        (await AllowsApprove(owner, user)).Should().Be(answers[0] == Outcome.Allowed, "States.AllowedFor lists what the gate admits");
    }

    private enum Outcome { Allowed, Forbidden, Absent, Other }

    /// <summary>Approves three identical rows <paramref name="owner"/> holds, one through each surface, as <paramref name="user"/>.</summary>
    private async Task<Outcome[]> Answers(string owner, string user)
    {
        var (http, mcp, direct) = (await InReview(owner), await InReview(owner), await InReview(owner));

        var overHttp = await forum.Route(HttpMethod.Post, $"/api/governed-cases/{http}/approve", new JsonObject(), user);
        var overMcp = await forum.Tool("governed_case_approve", new JsonObject { ["id"] = mcp }, user);
        return [Of(overHttp), Of(overMcp), await Directly(direct, user)];
    }

    private async Task<bool> AllowsApprove(string owner, string user)
    {
        var id = await InReview(owner);
        using var _ = forum.App();
        var row = (await GovernedCase.Get(id, Ct))!;
        return (await GovernedCase.States.AllowedFor(row, Principal(user), Ct)).Any(t => t.Verb == "approve");
    }

    private async Task<Outcome> Directly(string id, string user)
    {
        using var _ = forum.App();
        try
        {
            var approved = await GovernedCase.Transition(id, "approve", Principal(user), ct: Ct);
            return approved.Status == GovernedCaseStatus.Approved ? Outcome.Allowed : Outcome.Other;
        }
        catch (Refusal refusal)
        {
            return refusal.Reason.Kind switch
            {
                ReasonKind.Gated => Outcome.Forbidden,
                ReasonKind.Absent => Outcome.Absent,
                _ => Outcome.Other,
            };
        }
    }

    private static Outcome Of(Answer answer) => answer switch
    {
        { Failed: false } => Outcome.Allowed,
        { Status: 403 } => Outcome.Forbidden,
        { Status: 404 } => Outcome.Absent,
        _ => Outcome.Other,
    };

    private async Task<string> InReview(string owner)
    {
        using var _ = forum.App();
        var row = await new GovernedCase { OwnerId = owner, Title = "One answer", DecisionNote = "Reviewed" }.Save(Ct);
        return (await row.Transition("submit", ct: Ct)).Id;
    }

    /// <summary>The principal <see cref="TestAuth"/> makes of the same credential.</summary>
    private static ClaimsPrincipal Principal(string user)
    {
        var parts = user.Split(';');
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, parts[0]), new("sub", parts[0]) };
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=', 2);
            claims.Add(pair[0] == "role" ? new Claim(ClaimTypes.Role, pair[1]) : new Claim(pair[0], pair[1]));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, TestAuth.Name));
    }
}
