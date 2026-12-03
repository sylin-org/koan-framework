using System.ComponentModel;
using Koan.Core.Nodes;

namespace Koan.Web.Auth.Providers;

/// <summary>Read-only, credential-free projection of one host's compiled authentication provider decisions.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAuthProviderCatalog
{
    IReadOnlyList<AuthProviderInfo> Providers { get; }
    AuthProviderInfo? Default { get; }
    AuthProviderInfo? Find(string? id);
}

/// <summary>
/// Credential-free provider evidence shared with optional auth modules. <see cref="Eligible"/> is what configuration
/// decides once per host (the provider may be offered and elected); <see cref="Status"/> is what its node in the host's
/// graph (<c>auth:{id}</c>) says now: ready once its scheme is registered, inactive when disabled or not configured,
/// unavailable with a reason and a correction otherwise.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record AuthProviderInfo(
    string Id,
    string DisplayName,
    string Protocol,
    bool Eligible,
    bool Explicit,
    bool Automatic,
    int Priority,
    string? Icon,
    string[] Scopes,
    string? ChallengePath,
    AdapterNode Node)
{
    /// <summary>The provider's state, reason and correction: its node's status.</summary>
    public NodeStatus Status => Node.Status;
}
