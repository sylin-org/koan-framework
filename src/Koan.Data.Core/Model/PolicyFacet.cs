using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Optimization;

namespace Koan.Data.Core.Model;

/// <summary>
/// The storage-classification view of one Entity (ARCH-0152 M2b): the entity policy folded once from
/// <c>[Storage]</c>, <c>[FrameworkEntity]</c>, <c>[OptimizeStorage]</c> and <c>[RowConverter]</c>.
/// </summary>
public sealed class PolicyFacet : IEntityFacet
{
    public EntityPolicy Policy { get; private set; } = EntityPolicy.Default;

    public void Compile(EntityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Policy = Fold(descriptor);
    }

    private static EntityPolicy Fold(EntityDescriptor descriptor)
    {
        var storage = EntityDescriptor.Declaration<StorageAttribute>(descriptor.OwnDeclarations);
        var optimize = EntityDescriptor.Declaration<OptimizeStorageAttribute>(descriptor.Declarations);
        var rowConverter = EntityDescriptor.Declaration<RowConverterAttribute>(descriptor.OwnDeclarations);
        var policy = new EntityPolicy(
            storage?.Layout ?? StorageLayout.Document,
            storage?.ReadOnly ?? false,
            storage?.IgnoreAmbientPartition ?? false,
            EntityDescriptor.Declaration<FrameworkEntityAttribute>(descriptor.OwnDeclarations) is not null,
            optimize?.OptimizationType,
            optimize?.Reason)
        {
            RowConverter = rowConverter
        };
        return policy == EntityPolicy.Default ? EntityPolicy.Default : policy;
    }
}
