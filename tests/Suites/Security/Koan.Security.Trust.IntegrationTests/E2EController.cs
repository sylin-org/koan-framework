using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Koan.Security.Trust.Inbound;

namespace Koan.Security.Trust.IntegrationTests;

/// <summary>
/// SEC-0001/SEC-0002 end-to-end surface: open, identity echo, bearer-protected, and bare-[Authorize] endpoints,
/// exercised over the real HTTP pipeline (auth schemes, dev identity, authorization).
/// </summary>
[ApiController]
public sealed class E2EController : ControllerBase
{
    [HttpGet("/e2e/open")]
    public IActionResult Open() => Ok(new { ok = true });

    [HttpGet("/e2e/whoami")]
    public IActionResult WhoAmI() => Ok(new
    {
        authenticated = WorkloadIdentity.Current.IsAuthenticated,
        id = WorkloadIdentity.Current.Id,
        roles = WorkloadIdentity.Current.Roles,
    });

    // Opt-in bearer scheme: requires a valid KSVID; the dev identity does not satisfy it.
    [Authorize(AuthenticationSchemes = KoanBearerDefaults.AuthenticationScheme)]
    [HttpGet("/e2e/bearer")]
    public IActionResult BearerProtected() => Ok(new { sub = User.FindFirst("sub")?.Value });

    // Bare [Authorize]: cookie/default scheme — satisfied by the zero-config dev identity in Development.
    [Authorize]
    [HttpGet("/e2e/cookie")]
    public IActionResult CookieProtected() => Ok(new { id = WorkloadIdentity.Current.Id });

    // Role gate (ASP.NET RBAC over the dev-identity roles).
    [Authorize(Roles = "admin")]
    [HttpGet("/e2e/admin")]
    public IActionResult AdminOnly() => Ok(new { ok = true });
}
