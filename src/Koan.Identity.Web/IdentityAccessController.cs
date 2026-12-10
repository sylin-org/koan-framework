using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Koan.Identity.Access;
using Koan.Identity.Impersonation;
using Koan.Identity.Management;
using Koan.Identity.Roles;

namespace Koan.Identity.Web;

/// <summary>
/// SEC-0007 Layer 2 — the operator access API: the effective-access view ("X can do A,B,C"), the bidirectional
/// explainer (forward "can X do Y on Z?" via the real engine; reverse "why does X have access to Z?" → the exact
/// contributing rows), and global role grant/revoke.
/// </summary>
[ApiController]
[Authorize(Roles = IdentityRoles.Operator)]
[ServiceFilter(typeof(RoleManagementExceptionFilter))]
[Route("api/identity/admin/identities/{id}/access")]
public sealed class IdentityAccessController : ControllerBase
{
    private readonly EffectiveAccessResolver _resolver;
    private readonly AccessExplainer _explainer;
    private readonly RoleAdministration _roles;

    public IdentityAccessController(EffectiveAccessResolver resolver, AccessExplainer explainer, RoleAdministration roles)
    {
        _resolver = resolver;
        _explainer = explainer;
        _roles = roles;
    }

    [HttpGet]
    public async Task<ActionResult<EffectiveAccess>> Effective([FromRoute] string id, CancellationToken ct)
        => Ok(await _resolver.Resolve(id, ct));

    [HttpGet("why")]
    public async Task<ActionResult<IReadOnlyList<AccessFact>>> Why([FromRoute] string id, [FromQuery] string resource, CancellationToken ct)
        => Ok(await _explainer.Why(id, resource, ct));

    [HttpGet("can")]
    public async Task<ActionResult<AccessDecision>> Can([FromRoute] string id, [FromQuery] string action, [FromQuery] string? resource, CancellationToken ct)
        => Ok(await _explainer.Can(id, action, resource, ct));

    public sealed record GrantRequest(string RoleKey);

    [HttpPost("roles")]
    public async Task<ActionResult<RoleMember>> Grant([FromRoute] string id, [FromBody] GrantRequest req, CancellationToken ct)
    {
        if (ImpersonationGuard.IsBlocked(User, "role.grant")) return StatusCode(403, new { error = "granting roles is blocked while impersonating" });
        try { return Ok(await _roles.Add(User, req.RoleKey, id, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (RoleBoundException bound) { return Conflict(new { error = bound.Message }); }
    }

    [HttpDelete("roles/{roleKey}")]
    public async Task<IActionResult> Revoke([FromRoute] string id, [FromRoute] string roleKey, CancellationToken ct)
    {
        if (ImpersonationGuard.IsBlocked(User, ImpersonationGuard.RoleManage)) return StatusCode(403, new { error = "changing roles is blocked while impersonating" });
        return await _roles.Remove(User, roleKey, id, ct) ? NoContent() : NotFound();
    }
}
