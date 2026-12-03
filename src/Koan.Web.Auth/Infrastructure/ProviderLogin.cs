using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Koan.Web.Auth.Domain;

namespace Koan.Web.Auth.Infrastructure;

/// <summary>
/// The login a provider vouches for, in the shape every protocol signs in with: the subject as the person's
/// identifier, a name and an avatar when the provider gives them, and the <see cref="ExternalIdentity"/> that links the
/// login to a person (SEC-0040). The protocol supplies the subject (an OIDC <c>sub</c>, an OAuth user id, an AT DID);
/// nothing here reads a provider's payload.
/// </summary>
public static class ProviderLogin
{
    /// <summary>The claim type the avatar travels in.</summary>
    public const string AvatarClaim = "avatar";

    /// <summary>
    /// Adds the login's identifier, name and avatar to <paramref name="identity"/>, keeping any of the three the handler
    /// already set.
    /// </summary>
    public static void Claim(ClaimsIdentity identity, string subject, string? name, string? avatar)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (!identity.HasClaim(c => c.Type == ClaimTypes.NameIdentifier))
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, subject));
        if (!string.IsNullOrWhiteSpace(name) && !identity.HasClaim(c => c.Type == ClaimTypes.Name))
            identity.AddClaim(new Claim(ClaimTypes.Name, name));
        if (!string.IsNullOrWhiteSpace(avatar) && !identity.HasClaim(c => c.Type == AvatarClaim))
            identity.AddClaim(new Claim(AvatarClaim, avatar));
    }

    /// <summary>The external identity <paramref name="provider"/>'s login of <paramref name="subject"/> links.</summary>
    /// <param name="provider">The provider id.</param>
    /// <param name="subject">The subject the provider vouches for.</param>
    /// <param name="claimsJson">What the provider said about the login, kept as it was received.</param>
    public static ExternalIdentity Identity(string provider, string subject, string claimsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return new ExternalIdentity
        {
            Subject = subject,
            Provider = provider,
            ProviderKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject))),
            ClaimsJson = claimsJson
        };
    }
}
