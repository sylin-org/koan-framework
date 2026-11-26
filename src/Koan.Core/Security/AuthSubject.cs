using System.Security.Claims;

namespace Koan.Core.Security;

/// <summary>
/// Canonical subject-identifier extraction for <see cref="ClaimsPrincipal"/> and <see cref="ClaimsIdentity"/>.
/// Evaluates <c>sub</c> before <see cref="ClaimTypes.NameIdentifier"/>, ignoring null or whitespace values.
/// </summary>
public static class AuthSubject
{
    public const string SubClaim = "sub";

    public static string? Id(ClaimsPrincipal? principal)
        => principal is null
            ? null
            : FirstNonEmpty(
                principal.FindFirst(SubClaim)?.Value,
                principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);

    public static string? Id(ClaimsIdentity? identity)
        => identity is null
            ? null
            : FirstNonEmpty(
                identity.FindFirst(SubClaim)?.Value,
                identity.FindFirst(ClaimTypes.NameIdentifier)?.Value);

    public static string? AuthenticatedId(ClaimsPrincipal? principal)
        => principal?.Identity?.IsAuthenticated == true ? Id(principal) : null;

    private static string? FirstNonEmpty(string? first, string? second)
        => !string.IsNullOrWhiteSpace(first) ? first
         : !string.IsNullOrWhiteSpace(second) ? second
         : null;
}
