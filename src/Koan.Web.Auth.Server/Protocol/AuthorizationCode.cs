using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Web.Auth.Server.Protocol;

/// <summary>
/// SEC-0006 D4 — an authorization code. The row id is the hash of the opaque, single-use code (<see cref="OAuthGrants.HashToken"/>; the raw code is never stored). It is bound at issue-time
/// (on consent approval) to <c>(client_id, redirect_uri, code_challenge, scope, subject, resource)</c>, and every
/// field is re-verified at <c>/oauth/token</c>; PKCE-S256 is mandatory. Single-use is enforced atomically — the
/// row is <b>deleted</b> on redemption (delete-by-id is atomic, so exactly one of any concurrent redemptions
/// wins; the loser sees the row gone). It carries the consented subject identity, since <c>/oauth/token</c> has
/// no browser session to read.
/// </summary>
[FrameworkEntity]
public sealed class AuthorizationCode : Entity, IAmbientExempt
{
    public string ClientId { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string CodeChallenge { get; set; } = "";
    public string Resource { get; set; } = "";

    // The consented subject identity, captured at approval (no session at the token endpoint).
    public string Subject { get; set; } = "";
    public string? SubjectName { get; set; }
    public string? SubjectEmail { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<string> GrantedScopes { get; set; } = new();

    /// <summary>True when remembered consent minted this code without the consent page, so its redemption is an approval
    /// that does not itself remember consent (SEC-0005).</summary>
    public bool Remembered { get; set; }


    /// <summary>The ambient (tenant, say) this was approved in, as the host's context carriers captured it. A redemption
    /// must run in the same one (SEC-0033); null when no carrier contributed.</summary>
    public Dictionary<string, string>? Ambient { get; set; }

    public DateTimeOffset ExpiresUtc { get; set; }

    public bool IsExpired(DateTimeOffset now) => ExpiresUtc <= now;
}
