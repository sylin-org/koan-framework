using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Security;

namespace Koan.Web.Auth.Infrastructure;

/// <summary>
/// PKCE (RFC 7636) for every protocol that issues or redeems a code: the authorization server and a provider simulator
/// verify a verifier here (SEC-0006 D4). S256 is the only method; <c>plain</c> is refused. A verifier is 43–128
/// characters, and <c>challenge = BASE64URL(SHA256(ASCII(verifier)))</c>, compared in fixed time through
/// <see cref="Secret"/>.
/// </summary>
public static class Pkce
{
    /// <summary>The one accepted method.</summary>
    public const string MethodS256 = "S256";

    /// <summary>A challenge is present and uses S256.</summary>
    public static bool IsValidChallenge(string? challenge, string? method)
        => !string.IsNullOrWhiteSpace(challenge) && string.Equals(method, MethodS256, StringComparison.Ordinal);

    /// <summary>The S256 challenge of <paramref name="verifier"/>.</summary>
    public static string Challenge(string verifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(verifier);
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    /// <summary>Whether <paramref name="verifier"/> answers the stored S256 <paramref name="challenge"/>, compared in fixed time.</summary>
    public static bool Verify(string? verifier, string? challenge)
        => verifier is { Length: >= 43 and <= 128 } && Ascii.IsValid(verifier) && !string.IsNullOrEmpty(challenge)
           && new Secret(Challenge(verifier)) == new Secret(challenge);
}
