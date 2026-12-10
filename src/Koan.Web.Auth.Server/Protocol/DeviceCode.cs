using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Web.Auth.Server.Protocol;

/// <summary>
/// SEC-0006 D8 — a pending Device Authorization Grant (RFC 8628). The row id is the hash of the ≥128-bit opaque
/// <c>device_code</c> (<see cref="OAuthGrants.HashToken"/>; the device polls with the raw value, which is <b>never stored or logged</b>); <see cref="UserCode"/> is the short
/// human-typed code (stored normalized, rate-limited verification). On a separate device the user enters the
/// code and approves, which captures the consented subject identity (the device-poll has no session to read).
/// </summary>
[FrameworkEntity]
public sealed class DeviceCode : Entity, IAmbientExempt
{
    /// <summary>The normalized (dash-less, upper-case) user code — the verification lookup key.</summary>
    [Index]
    public string UserCode { get; set; } = "";

    public string ClientId { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Resource { get; set; } = "";

    /// <summary>When the device made its request: the token endpoint's clock. The consent page shows it so the person
    /// can tell a request they just made from one they did not. Default for a row written before it was recorded.</summary>
    public DateTimeOffset? RequestedUtc { get; set; }

    /// <summary>The address the device request came from, as this host saw it (the connection's, which the host's
    /// forwarded-header handling replaces behind a proxy); null when unknown. Shown on the consent page.</summary>
    public string? RequesterAddress { get; set; }

    /// <summary>pending | approved | denied.</summary>
    public string Status { get; set; } = StatusPending;

    // Captured on approval (the device-poll endpoint has no browser session).
    public string? Subject { get; set; }
    public string? SubjectName { get; set; }
    public string? SubjectEmail { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<string> GrantedScopes { get; set; } = new();

    /// <summary>The ambient (tenant, say) this was approved in, as the host's context carriers captured it. A redemption
    /// must run in the same one (SEC-0033); null when no carrier contributed.</summary>
    public Dictionary<string, string>? Ambient { get; set; }

    public int IntervalSeconds { get; set; } = 5;
    public DateTimeOffset ExpiresUtc { get; set; }

    /// <summary>Last poll time — enforces the RFC 8628 minimum poll interval (slow_down).</summary>
    public DateTimeOffset? LastPolledUtc { get; set; }

    public const string StatusPending = "pending";
    public const string StatusApproved = "approved";
    public const string StatusDenied = "denied";

    public bool IsPending => Status == StatusPending;
    public bool IsExpired(DateTimeOffset now) => ExpiresUtc <= now;
}
