namespace Koan.Web.Authorization;

/// <summary>
/// Marks an action whose typed body is an intake: an arrival the server places, which only ever creates. There is no
/// stored value to send back, so the body binds no server-owned member (SEC-0044): one it names is refused while it is
/// bound, with a problem naming the member. With <see cref="ServerAssignsIdentity"/>, the body's identity is refused
/// too, because the server resolves it (for instance by match keys).
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class IntakeAttribute : Attribute
{
    /// <summary>The server resolves the arrival's identity, so the body may not name one.</summary>
    public bool ServerAssignsIdentity { get; init; }
}
