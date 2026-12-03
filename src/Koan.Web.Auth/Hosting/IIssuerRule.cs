using Koan.Web.Auth.Options;
using Microsoft.IdentityModel.Tokens;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// How one OIDC provider's token issuer (<c>iss</c>) is checked, when the provider needs more than the issuer its
/// discovery document names (Microsoft's multi-tenant authorities). The layer asks once, when it seeds the provider's
/// scheme, and installs the answer as the scheme's issuer validator; null keeps the standard check. A provider takes one
/// rule: a second fails the provider's node (<c>Misconfigured</c>).
/// </summary>
public interface IIssuerRule
{
    /// <summary>The provider the rule is for.</summary>
    string ProviderId { get; }

    /// <summary>The issuer validator for <paramref name="provider"/>'s effective options, or null for the standard check.</summary>
    IssuerValidator? For(ProviderOptions provider);
}
