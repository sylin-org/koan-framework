namespace Koan.Core.Security;

/// <summary>What a missing credential means to an adapter (ARCH-0151, core layer 5.6), declared by its
/// <see cref="CredentialResolver"/>.</summary>
public enum CredentialNeed
{
    /// <summary>The adapter cannot serve without one: compose fails with a correction naming the sources.</summary>
    Required,

    /// <summary>One is used when a source supplies it; none found is not a failure.</summary>
    Optional,

    /// <summary>The adapter takes no credential.</summary>
    None
}
