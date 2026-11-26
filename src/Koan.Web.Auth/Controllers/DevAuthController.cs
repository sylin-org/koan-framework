using System.Security.Claims;
using Koan.Core;
using Koan.Core.Security;
using Koan.Web.Auth.Extensions;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Auth.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Controllers;

/// <summary>
/// Zero-config development persona authentication floor (<c>/auth/dev</c>).
/// Strictly gated: always returns <c>404 NotFound</c> in <c>Production</c> (even when
/// <see cref="DevAuthOptions.Enabled"/> is <see langword="true"/>), and defaults to enabled
/// only in <c>Development</c>.
/// </summary>
[ApiController]
[Route("auth/dev")]
public sealed class DevAuthController(IHostEnvironment hostEnvironment, IOptions<AuthOptions> authOptions) : ControllerBase
{
    private static readonly DevPersona[] StarterPersonas =
    [
        new("admin", "Dev Admin", "admin@localhost", ["admin"]),
        new("alice", "Alice", "alice@localhost", ["user"]),
        new("bob", "Bob", "bob@localhost", ["user"]),
    ];

    [HttpGet]
    public IActionResult GetPersonas()
    {
        if (!IsEnabled())
            return NotFound();

        return Ok(new
        {
            currentSubject = AuthSubject.AuthenticatedId(User),
            personas = StarterPersonas,
        });
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DevSignInRequest? request = null)
    {
        if (!IsEnabled())
            return NotFound();

        var subject = string.IsNullOrWhiteSpace(request?.Subject) ? "dev-user" : request.Subject.Trim();
        var displayName = string.IsNullOrWhiteSpace(request?.Name) ? subject : request.Name.Trim();
        var email = string.IsNullOrWhiteSpace(request?.Email) ? null : request.Email.Trim();
        var roles = request?.Roles?
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var tenantId = string.IsNullOrWhiteSpace(request?.TenantId) ? null : request.TenantId.Trim();

        var claims = new List<Claim>
        {
            new(AuthSubject.SubClaim, subject),
            new(ClaimTypes.NameIdentifier, subject),
            new(ClaimTypes.Name, displayName),
        };
        if (email is not null)
            claims.Add(new Claim(ClaimTypes.Email, email));
        foreach (var role in roles)
            claims.Add(new Claim(ClaimTypes.Role, role));
        if (tenantId is not null)
        {
            claims.Add(new Claim("tenant_id", tenantId));
            claims.Add(new Claim("tid", tenantId));
        }

        var identity = new ClaimsIdentity(claims, AuthenticationExtensions.CookieScheme);
        var props = new AuthenticationProperties
        {
            Items = { [AuthConstants.Items.Provider] = "dev" }
        };

        await HttpContext.SignInAsync(
            AuthenticationExtensions.CookieScheme,
            new ClaimsPrincipal(identity),
            props);

        return Ok(new
        {
            subject,
            name = displayName,
            email,
            roles,
            tenantId,
        });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (!IsEnabled())
            return NotFound();

        await HttpContext.SignOutAsync(AuthenticationExtensions.CookieScheme);
        return NoContent();
    }

    private bool IsEnabled()
    {
        if (hostEnvironment.IsEnvironment(Environments.Production))
            return false;

        return authOptions.Value.Dev.Enabled ?? KoanEnv.Gate.DevelopmentOnly(hostEnvironment);
    }

    public sealed record DevSignInRequest(
        string Subject = "dev-user",
        string? Name = null,
        string? Email = null,
        string[]? Roles = null,
        string? TenantId = null);

    public sealed record DevPersona(
        string Subject,
        string Name,
        string Email,
        string[] Roles);
}
