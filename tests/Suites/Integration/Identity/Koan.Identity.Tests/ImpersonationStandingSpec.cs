using System.Security.Claims;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Identity.Impersonation;
using Koan.Identity.Management;
using Koan.Identity.Roles;
using Koan.Web.Auth.Flow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Identity.Tests;

/// <summary>
/// An impersonated session is stamped to the target, so the operator's own standing must be read on each request:
/// it ends when the operator is suspended or loses the operator role. Grants name an existing active target, bound
/// their free text, and die with the operator's standing; a Deactivated person is not reactivated by a plain verb.
/// </summary>
[Collection("identity")]
public sealed class ImpersonationStandingSpec
{
    private readonly IdentityHostFixture _fx;
    public ImpersonationStandingSpec(IdentityHostFixture fx) => _fx = fx;

    private ImpersonationService Impersonation => _fx.Services.GetRequiredService<ImpersonationService>();
    private IdentityLifecycleService Lifecycle => _fx.Services.GetRequiredService<IdentityLifecycleService>();

    private async Task<(string Actor, string Target, ClaimsPrincipal Session)> StartSession(string suffix)
    {
        var actor = $"standing-actor:{suffix}";
        var target = $"standing-target:{suffix}";
        await new Identity { Id = actor, DisplayName = "Actor" }.Save();
        await new Identity { Id = target, DisplayName = "Target" }.Save();
        await new IdentityRoleTestClient(_fx.Services.GetRequiredService<RoleCollection>()).Grant(actor, IdentityRoles.Operator);
        var grant = await Impersonation.Request(actor, target, "standing", null);
        await Impersonation.Approve(grant.Id, $"standing-approver:{suffix}", TimeSpan.FromMinutes(10));
        var session = await Impersonation.BuildSession(actor, target);
        return (actor, target, session.Should().NotBeNull().And.Subject.As<ClaimsPrincipal>());
    }

    private async Task<bool> Survives(ClaimsPrincipal cookie)
    {
        using var scope = _fx.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = new AuthenticationScheme("test", null, typeof(CookieAuthenticationHandler));
        var inner = new CookieValidatePrincipalContext(http, scheme, new CookieAuthenticationOptions(), new AuthenticationTicket(cookie, "test"));
        await scope.ServiceProvider.GetRequiredService<AuthFlowDispatcher>().DispatchValidatePrincipal(
            new AuthValidatePrincipalContext { Inner = inner, Services = scope.ServiceProvider }, default);
        return inner.Principal is not null;
    }

    [Fact]
    public async Task An_impersonated_session_ends_when_the_operator_is_suspended()
    {
        var (actor, _, session) = await StartSession(Guid.NewGuid().ToString("N"));
        (await Survives(session)).Should().BeTrue("the operator is active and holds the operator role");

        var person = await Identity.Get(actor);
        person!.Status = IdentityStatus.Suspended;
        await person.Save();

        (await Survives(session)).Should().BeFalse("the session acts as the target but is the operator's, so their standing governs it");
    }

    [Fact]
    public async Task An_impersonated_session_ends_when_the_operator_loses_the_operator_role()
    {
        var (actor, _, session) = await StartSession(Guid.NewGuid().ToString("N"));
        (await Survives(session)).Should().BeTrue();

        await new IdentityRoleTestClient(_fx.Services.GetRequiredService<RoleCollection>()).Revoke(actor, IdentityRoles.Operator);

        (await Survives(session)).Should().BeFalse("the operator no longer holds the role that authorized the grant to be used");
    }

    [Fact]
    public async Task Suspending_the_operator_revokes_the_grants_they_hold()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var (actor, target, _) = await StartSession(suffix);

        (await Lifecycle.Suspend([actor])).Succeeded.Should().Contain(actor);

        (await Impersonation.IsActive(actor, target)).Should().BeFalse("a person without standing holds no live grant");
    }

    [Fact]
    public async Task A_request_names_an_existing_active_target_and_bounds_its_free_text()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var actor = $"bound-actor:{suffix}";
        var target = $"bound-target:{suffix}";
        await new Identity { Id = actor }.Save();

        var unknown = async () => await Impersonation.Request(actor, target, "reason", null);
        await unknown.Should().ThrowAsync<InvalidOperationException>("a person that does not exist cannot be impersonated");

        await new Identity { Id = target, Status = IdentityStatus.Suspended }.Save();
        var suspended = async () => await Impersonation.Request(actor, target, "reason", null);
        await suspended.Should().ThrowAsync<InvalidOperationException>("a suspended person cannot be impersonated");

        var person = await Identity.Get(target);
        person!.Status = IdentityStatus.Active;
        await person.Save();

        var longReason = async () => await Impersonation.Request(actor, target, new string('r', ImpersonationGrant.MaxReasonLength + 1), null);
        await longReason.Should().ThrowAsync<ArgumentException>();
        var longTicket = async () => await Impersonation.Request(actor, target, "reason", new string('t', ImpersonationGrant.MaxTicketLength + 1));
        await longTicket.Should().ThrowAsync<ArgumentException>();

        (await Impersonation.Request(actor, target, "reason", "T-1")).IsApproved.Should().BeFalse();
    }

    [Fact]
    public async Task A_session_is_not_built_for_a_target_that_does_not_exist()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var actor = $"ghost-actor:{suffix}";
        var target = $"ghost-target:{suffix}";
        await new ImpersonationGrant
        {
            Actor = actor, Target = target, Reason = "ghost", ApprovedBy = "approver", ApprovedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
        }.Save();

        (await Impersonation.BuildSession(actor, target)).Should().BeNull("sign-in would otherwise create the target person");
        (await Identity.Get(target)).Should().BeNull();
    }

    [Fact]
    public async Task A_plain_reactivate_does_not_undo_a_deactivation()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var deactivated = $"reactivate-deactivated:{suffix}";
        var suspended = $"reactivate-suspended:{suffix}";
        await new Identity { Id = deactivated, Status = IdentityStatus.Deactivated }.Save();
        await new Identity { Id = suspended, Status = IdentityStatus.Suspended }.Save();

        var result = await Lifecycle.Reactivate([deactivated, suspended]);

        result.Failed.Should().Equal(deactivated);
        result.Succeeded.Should().Equal(suspended);
        (await Identity.Get(deactivated))!.Status.Should().Be(IdentityStatus.Deactivated);
        (await Identity.Get(suspended))!.Status.Should().Be(IdentityStatus.Active);
    }
}
