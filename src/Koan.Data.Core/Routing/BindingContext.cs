using System.Collections.Immutable;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core.Routing;

/// <summary>
/// What a pillar may read from one bound family: the public store binding plus the variant it resolved and the
/// entity policy it must honour. The implementation stays internal to Core.
/// </summary>
public interface IBindingContext : IDataStoreBinding
{
    /// <summary>True when the entity's policy says an ambient partition does not apply.</summary>
    bool IgnoreAmbientPartition { get; }

    /// <summary>Resolves (and issues once) the storage variant for a partition and bound container particles.</summary>
    StorageLocation ResolveVariant(string? partition, ImmutableArray<(string Id, string Value)> containerParticles);
}

/// <summary>
/// The immutable inputs of one data operation, captured once at its entry. Everything below the entry reads this,
/// never an ambient static.
/// </summary>
public interface IDataOperationContext
{
    /// <summary>Every scope grade, bound once at entry.</summary>
    DataScopeBinding Bound { get; }

    /// <summary>The partition the operation runs in, or null.</summary>
    string? Partition { get; }

    /// <summary>The scope read input for <paramref name="entity"/>.</summary>
    ReadScopeInput ReadScope(EntityDescriptor entity);
}
