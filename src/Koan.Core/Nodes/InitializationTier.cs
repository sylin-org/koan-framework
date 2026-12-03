namespace Koan.Core.Nodes;

/// <summary>
/// The tiers a node's initialization runs in, in this order (ARCH-0151 §11, core layer 5.3). Core runs
/// <see cref="Compose"/> and <see cref="Reach"/> itself; layers and families contribute the other three.
/// </summary>
public enum InitializationTier
{
    /// <summary>No I/O: the route, the credential's presence and source, the dependencies.</summary>
    Compose,

    /// <summary>The owner's probe.</summary>
    Reach,

    /// <summary>The store's shape, a model's presence: checks that change nothing.</summary>
    Validate,

    /// <summary>Creating what is missing; the step asks <see cref="ProvisioningGate"/> before it creates anything.</summary>
    Provision,

    /// <summary>Guarantees proved after provisioning.</summary>
    Verify
}
