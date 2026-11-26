namespace Koan.Web.Auth.Options;

/// <summary>
/// Controls the zero-config development persona auth floor (<c>/auth/dev</c>).
/// In <c>Production</c>, <c>/auth/dev</c> is always disabled regardless of <see cref="Enabled"/>.
/// </summary>
public sealed class DevAuthOptions
{
    public bool? Enabled { get; init; }
}
