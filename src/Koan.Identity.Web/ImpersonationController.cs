using System.Security.Claims;
using Koan.Core.Security;
using Koan.Data.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Koan.Identity.Impersonation;
using Koan.Identity.Management;
using Koan.Identity.Roles;

namespace Koan.Identity.Web;

/// <summary>
/// SEC-0007 D8 / Layer 3 — the operator impersonation API: request (reason+ticket) → approve (a DIFFERENT
/// approver, time-boxed) → revoke, plus the "who can act as <c>{target}</c>" view. The structural safety (no
/// God-mode) lives in <see cref="ImpersonationGuard"/> + the actor-claim model, not here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/identity/admin/impersonation")]
public sealed class ImpersonationController : ControllerBase
{
    private readonly ImpersonationService _impersonation;
    private readonly RoleCollection? _roles;
    private readonly SessionService? _sessions;

    public ImpersonationController(
        ImpersonationService impersonation,
        RoleCollection? roles = null,
        SessionService? sessions = null)
    {
        _impersonation = impersonation;
        _roles = roles;
        _sessions = sessions;
    }

    private string? Actor => AuthSubject.Id(User);

    public sealed record RequestBody(string Target, string Reason, string? Ticket);

    [HttpPost("request")]
    [Authorize(Roles = IdentityRoles.Operator)]
    public async Task<ActionResult<ImpersonationGrant>> RequestImpersonation([FromBody] RequestBody body, CancellationToken ct)
    {
        if (Actor is null) return Unauthorized();
        if (ImpersonationGuard.IsBlocked(User, "impersonate.start")) return StatusCode(403, new { error = "nested impersonation is blocked" });
        try { return Ok(await _impersonation.Request(Actor, body.Target, body.Reason, body.Ticket, ct)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return BadRequest(new { error = ex.Message }); }
    }

    public sealed record ApproveBody(int TtlMinutes);

    [HttpPost("{grantId}/approve")]
    [Authorize(Roles = IdentityRoles.Operator)]
    public async Task<ActionResult<ImpersonationGrant>> Approve([FromRoute] string grantId, [FromBody] ApproveBody body, CancellationToken ct)
    {
        if (Actor is null) return Unauthorized();
        if (ImpersonationGuard.IsBlocked(User, "impersonate.approve")) return StatusCode(403, new { error = "approving an impersonation grant while impersonating is blocked" });
        var ttl = TimeSpan.FromMinutes(Math.Clamp(body.TtlMinutes, 1, 480));
        try
        {
            var grant = await _impersonation.Approve(grantId, Actor, ttl, ct);
            return grant is null ? NotFound() : Ok(grant);
        }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); } // no self-approval
    }

    [HttpDelete("{grantId}")]
    [Authorize(Roles = IdentityRoles.Operator)]
    public async Task<IActionResult> Revoke([FromRoute] string grantId, CancellationToken ct)
        => await _impersonation.Revoke(grantId, ct) ? NoContent() : NotFound();

    [HttpGet("for/{target}")]
    [Authorize(Roles = IdentityRoles.Operator)]
    public async Task<ActionResult<IReadOnlyList<ImpersonationGrant>>> ForTarget([FromRoute] string target, CancellationToken ct)
        => Ok(await _impersonation.ForTarget(target, ct));

    /// <summary>Start an impersonation session — issues a cookie with sub=target + the actor claim (fail-closed on no active grant).</summary>
    [HttpPost("{grantId}/start")]
    [Authorize(Roles = IdentityRoles.Operator)]
    public async Task<IActionResult> Start([FromRoute] string grantId, CancellationToken ct)
    {
        if (ImpersonationGuard.IsBlocked(User, "impersonate.start"))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Nested impersonation is forbidden." });
        if (Actor is null) return Unauthorized();
        var grant = await ImpersonationGrant.Get(grantId, ct);
        if (grant is null || grant.Actor != Actor) return NotFound();

        var principal = await _impersonation.BuildSession(Actor, grant.Target, ct);
        if (principal is null) return StatusCode(403, new { error = "no active approved grant to impersonate this target" });

        await HttpContext.SignInAsync(principal); // the impersonated cookie carries sub=target + koan_actor=operator
        return Ok(new { impersonating = grant.Target });
    }

    /// <summary>Stop impersonating — restores the operator's own session.</summary>
    [HttpPost("stop")]
    [Authorize]
    public async Task<IActionResult> Stop(CancellationToken ct = default)
    {
        var actor = ImpersonationClaims.ActorOf(User);
        if (string.IsNullOrWhiteSpace(actor))
            return Forbid();

        var actorIdentity = await Identity.Get(actor, ct).ConfigureAwait(false);
        if (actorIdentity is null || !actorIdentity.IsActive)
        {
            await RevokeCurrentSession(ct).ConfigureAwait(false);
            await HttpContext.SignOutAsync().ConfigureAwait(false);
            return Forbid();
        }

        if (_roles is not null)
        {
            var bag = await _roles.Bag(actor, authenticated: true, ct).ConfigureAwait(false);
            if (!bag.InRole(IdentityRoles.Operator))
            {
                await RevokeCurrentSession(ct).ConfigureAwait(false);
                await HttpContext.SignOutAsync().ConfigureAwait(false);
                return Forbid();
            }
        }

        await RevokeCurrentSession(ct).ConfigureAwait(false);

        var identity = new ClaimsIdentity("cookie");
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, actor));
        identity.AddClaim(new Claim(AuthSubject.SubClaim, actor));
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity)).ConfigureAwait(false);
        return Ok(new { stopped = true });
    }

    private async Task RevokeCurrentSession(CancellationToken ct)
    {
        var sid = User.FindFirst(SessionGuard.SessionClaim)?.Value;
        if (!string.IsNullOrEmpty(sid) && _sessions is not null)
            await _sessions.Revoke(sid, ct).ConfigureAwait(false);
    }
}
