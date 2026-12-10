using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Security;
using Koan.Data.Core;
using Koan.Identity.Impersonation;
using Koan.Identity.Infrastructure;
using Koan.Identity.Management;
using Koan.Identity.Roles;
using Koan.Web.Auth.Contributors;
using Koan.Web.Auth.Domain;
using Koan.Web.Auth.Flow;

namespace Koan.Identity.Reconciliation;

/// <summary>
/// SEC-0007 P0/P1 — the wired sign-in trigger. The cookie pipeline (OnSigningIn → AuthFlowDispatcher) drives every
/// discovered <see cref="IKoanAuthFlowHandler"/>; this one runs late (after identity-mapping) and (P0) upserts the
/// durable <see cref="Identity"/> the sign-in's login is bound to, making the cookie's subject that person's id, then (P1)
/// records a device <see cref="Session"/> and
/// stamps its id on the cookie so revocation is enforceable. <c>OnValidatePrincipal</c> rejects a principal whose
/// session was revoked or whose person is no longer active, and projects the roles the person holds now from their
/// compiled bag onto the request's principal. The cookie carries none of them, so a role removed stops authorizing
/// the next request and a role granted starts. <c>OnSignOut</c> revokes the session.
/// </summary>
public sealed class IdentityAuthFlowHandler : IKoanAuthFlowHandler
{
    // Reconciliation observes the resolved subject, so it must run after any identity-mapping handler (int.MinValue).
    public int Priority => 1000;

    public async Task OnSignIn(AuthSignInContext ctx, CancellationToken ct)
    {
        var subject = ctx.UserId;
        if (string.IsNullOrWhiteSpace(subject)) return; // fail-closed: no id → no person (mirrors AuthSchemeSeeder)

        string? reconciledPersonId = null;
        if (ctx.HttpContext.Items.TryGetValue(IdentityExternalIdentityStore.ReconciledItemKey, out var raw)
            && raw is IdentityExternalIdentityStore.ReconciledExternalLogin cached
            && !string.IsNullOrWhiteSpace(cached.PersonId)
            && (string.IsNullOrWhiteSpace(ctx.Provider)
                || string.Equals(cached.Provider, ctx.Provider, StringComparison.OrdinalIgnoreCase)))
        {
            reconciledPersonId = cached.PersonId;
        }
        else if (ctx.Services.GetService<IIdentityReconciler>() is { } reconciler)
        {
            var claims = ctx.Identity;
            var displayName = claims.FindFirst(ClaimTypes.Name)?.Value ?? claims.FindFirst("name")?.Value;
            var picture = claims.FindFirst("avatar")?.Value ?? claims.FindFirst("picture")?.Value;
            var email = claims.FindFirst(ClaimTypes.Email)?.Value ?? claims.FindFirst("email")?.Value;
            var emailVerified = string.Equals(claims.FindFirst(SignInProof.EmailVerifiedClaim)?.Value, "true", StringComparison.OrdinalIgnoreCase);
            var person = await reconciler.Reconcile(
                new IdentityClaims(subject, displayName, picture, email, emailVerified, ctx.Provider), ct).ConfigureAwait(false);
            reconciledPersonId = person.Id;
        }

        if (!string.IsNullOrWhiteSpace(reconciledPersonId))
        {
            // A provider's subject is not the person (SEC-0040): the cookie's subject becomes the person's own id, so
            // downstream (roles, session, Membership) all resolve to ONE identity. The login's own claims stay.
            if (!string.Equals(reconciledPersonId, subject, StringComparison.Ordinal))
            {
                if (ctx.Identity.FindFirst(ClaimTypes.NameIdentifier) is { } nameId) ctx.Identity.RemoveClaim(nameId);
                ctx.Identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, reconciledPersonId));
                // A token reads its subject from this claim first, so a provider's own would name no one here.
                if (ctx.Identity.FindFirst(AuthSubject.SubClaim) is { } sub)
                {
                    ctx.Identity.RemoveClaim(sub);
                    ctx.Identity.AddClaim(new Claim(AuthSubject.SubClaim, reconciledPersonId));
                }
                subject = reconciledPersonId;
            }
        }

        // Record a durable device session and stamp its id on the cookie so "sign out everywhere-else" can revoke
        // this specific session and OnValidatePrincipal can enforce it.
        var ua = ctx.HttpContext.Request.Headers.UserAgent.ToString();
        var session = new Session { IdentityId = subject, Browser = Truncate(ua, 256) };
        await session.Save(ct).ConfigureAwait(false);
        ctx.Identity.AddClaim(new Claim(SessionGuard.SessionClaim, session.Id));
    }

    public async Task OnValidatePrincipal(AuthValidatePrincipalContext ctx, CancellationToken ct)
    {
        if (ctx.Inner.Principal is not { } principal) return;

        if (await SessionGuard.ShouldReject(principal, ct).ConfigureAwait(false))
        {
            ctx.Inner.RejectPrincipal();
            return;
        }

        // Impersonation re-check: if acting-as, the grant must still be active — revoke/expiry ends the session on
        // the next request (the impersonated cookie stops working the moment the grant is gone).
        if (ImpersonationClaims.IsImpersonating(principal))
        {
            var actor = ImpersonationClaims.ActorOf(principal);
            var target = AuthSubject.Id(principal);
            var impersonation = ctx.Services.GetService<ImpersonationService>();
            if (actor is not null && target is not null && impersonation is not null
                && !await impersonation.IsActive(actor, target, ct).ConfigureAwait(false))
            {
                ctx.Inner.RejectPrincipal();
                return;
            }

            // The session is stamped to the target, so the operator's own standing is not read anywhere else: suspending
            // them or removing the operator role must end it on the next request, as it does for their own sessions.
            if (actor is not null && !await ActorHoldsStanding(ctx, actor, ct).ConfigureAwait(false))
            {
                ctx.Inner.RejectPrincipal();
                return;
            }
        }

        await ProjectRoles(ctx, principal, ct).ConfigureAwait(false);
    }

    private static async Task<bool> ActorHoldsStanding(AuthValidatePrincipalContext ctx, string actor, CancellationToken ct)
    {
        if (await Identity.Get(actor, ct).ConfigureAwait(false) is not { IsActive: true }) return false;
        if (ctx.Services.GetService<RoleCollection>() is not { } roles) return false;
        var bag = await roles.Bag(actor, true, ct).ConfigureAwait(false);
        return bag.InRole(IdentityRoles.Operator);
    }

    /// <summary>
    /// The roles the person holds now, on a carrier identity of this request's principal. The cookie handler refreshes a
    /// sliding cookie from the ticket it read, not from this principal, so nothing here reaches the cookie. A warm bag
    /// is a cache read with no lock.
    /// </summary>
    private static async Task ProjectRoles(AuthValidatePrincipalContext ctx, ClaimsPrincipal principal, CancellationToken ct)
    {
        var subject = AuthSubject.Id(principal);
        if (string.IsNullOrEmpty(subject) || ctx.Services.GetService<RoleCollection>() is not { } roles) return;

        var bag = await roles.Bag(subject, true, ct).ConfigureAwait(false);
        var held = bag.Roles
            .Where(role => role != RoleTokens.Everyone && role != RoleTokens.Authenticated && !principal.IsInRole(role))
            .Select(static role => new Claim(ClaimTypes.Role, role))
            .ToArray();
        if (held.Length == 0) return;

        var current = new ClaimsPrincipal(principal.Identities);
        current.AddIdentity(new ClaimsIdentity(held));
        ctx.Inner.ReplacePrincipal(current);
    }

    public async Task OnSignOut(AuthSignOutContext ctx, CancellationToken ct)
    {
        var sid = ctx.HttpContext.User?.FindFirst(SessionGuard.SessionClaim)?.Value;
        if (string.IsNullOrEmpty(sid)) return;
        var sessions = ctx.Services.GetService<SessionService>();
        if (sessions is not null) await sessions.Revoke(sid, ct).ConfigureAwait(false);
    }

    private static string? Truncate(string? value, int max)
        => string.IsNullOrEmpty(value) ? null : (value.Length > max ? value[..max] : value);
}
