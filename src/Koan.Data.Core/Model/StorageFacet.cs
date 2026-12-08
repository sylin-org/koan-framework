using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Optimization;

namespace Koan.Data.Core.Model;

/// <summary>
/// The storage and mapping view of one Entity (ARCH-0152 M2b): its declared storage binding and the key
/// optimization derived from the entity policy.
/// </summary>
public sealed class StorageFacet : IEntityFacet
{
    public EntityStorageBinding? Storage { get; private set; }

    public StorageOptimizationInfo StorageOptimization { get; private set; } = StorageOptimizationInfo.None;

    public void Compile(EntityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Storage = FoldStorage(descriptor);
        StorageOptimization = Optimize(
            descriptor.EntityType,
            descriptor.KeyType,
            descriptor.Facet<PolicyFacet>().Policy);
    }

    // [Storage] (inherited), whose Name wins over [StorageName], and [StorageNaming]. Two different names are an
    // invalid declaration that still works: composition warns once naming the one used, and the Entity serves.
    private static EntityStorageBinding? FoldStorage(EntityDescriptor descriptor)
    {
        var storage = EntityDescriptor.Declaration<StorageAttribute>(descriptor.Declarations);
        var storageName = EntityDescriptor.Declaration<StorageNameAttribute>(descriptor.Declarations);
        var naming = EntityDescriptor.Declaration<StorageNamingAttribute>(descriptor.Declarations);
        if (storage is null && storageName is null && naming is null) return null;

        var declared = string.IsNullOrWhiteSpace(storage?.Name) ? null : storage.Name.Trim();
        var shortcut = string.IsNullOrWhiteSpace(storageName?.Name) ? null : storageName.Name.Trim();
        if (declared is not null && shortcut is not null && !string.Equals(declared, shortcut, StringComparison.Ordinal))
            descriptor.Warn($"Entity '{descriptor.EntityType.Name}' declares the storage name '{declared}' with [Storage(Name)] and " +
                            $"'{shortcut}' with [StorageName]; '{declared}' is used. Declare one name.");
        return new EntityStorageBinding(declared ?? shortcut, storage?.Namespace, naming?.Style);
    }

    private static StorageOptimizationInfo Optimize(Type entityType, Type keyType, EntityPolicy policy)
    {
        if (keyType != typeof(string)) return StorageOptimizationInfo.None;
        if (policy.Optimization is { } declared)
            return new StorageOptimizationInfo { OptimizationType = declared, Reason = policy.OptimizationReason ?? "" };
        if (typeof(Entity).IsAssignableFrom(entityType))
            return new StorageOptimizationInfo
            {
                OptimizationType = StorageOptimizationType.Guid,
                Reason = "Automatic GUID optimization for Entity base class (implicit auto-GUID string key)"
            };
        return new StorageOptimizationInfo
        {
            OptimizationType = StorageOptimizationType.None,
            Reason = typeof(Entity<string>).IsAssignableFrom(entityType)
                ? "No optimization for Entity<string> base class (explicit string key choice)"
                : "No optimization for direct IEntity<string> implementation (explicit string choice)"
        };
    }
}
