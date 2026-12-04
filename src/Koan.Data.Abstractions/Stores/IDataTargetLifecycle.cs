using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// Optional lifecycle contract implemented by a primitive <see cref="IDataStore{TEntity, TKey}"/> to contribute
/// Validate, Provision, and Verify steps to its binding and storage-variant child nodes (data §8, D9).
/// </summary>
public interface IDataTargetLifecycle
{
    /// <summary>Lifecycle steps attached to the entity's binding node under the source node, or null.</summary>
    DataLifecycleSteps? BindingLifecycle => null;

    /// <summary>Lifecycle steps attached to each concrete container variant child node, or null.</summary>
    DataLifecycleSteps? VariantLifecycle(ContainerName container) => null;

    /// <summary>Target-level consent for automatic provisioning in Production.</summary>
    bool ProvisionConsent => false;
}
