using System.Collections.Immutable;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Transactions;

namespace Koan.Data.Core.Routing;

/// <summary>One family's contribution to a binding: how it is named, where it lives, and the state it attaches.</summary>
/// <param name="Source">The logical source the family resolved.</param>
/// <param name="NamingProvider">The elected adapter's naming provider.</param>
/// <param name="Names">The elected adapter's name grammar.</param>
/// <param name="Plan">The resolved source plan.</param>
/// <param name="CreateNode">Creates the family source node on first use, or null for the default declaration.</param>
/// <param name="Slot">The family state attached to the binding.</param>
/// <param name="Release">Released when the binding ages out after its last lease, or null.</param>
public sealed record FamilyBinding(
    string Source,
    INamingProvider NamingProvider,
    NameGrammar Names,
    DataSourcePlan Plan,
    Func<AdapterNode>? CreateNode,
    object Slot,
    Func<ValueTask>? Release);

/// <summary>The kernel's binding host, as a family sees it.</summary>
public interface IBindingSource
{
    /// <summary>Rents (or creates) the binding for one Entity and route, keeping family state alive while leased.</summary>
    ValueTask<IBindingLease> RentFamily(
        string family,
        Type entityType,
        string routeKey,
        Func<EntityDescriptor, DataSourceNodes, int, FamilyBinding> create,
        CancellationToken ct = default);
}

/// <summary>An active claim on one binding. Disposing it returns the lease; the family state lives until the last one returns.</summary>
public interface IBindingLease : IAsyncDisposable
{
    IBindingContext Binding { get; }
}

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

    /// <summary>Attaches the family's variant lifecycle before its node is declared.</summary>
    void AttachLifecycle(IDataTargetLifecycle lifecycle);

    /// <summary>Captures this binding's operation context once, at the operation entry.</summary>
    IDataOperationContext Capture(
        string operation,
        bool schemaOnly,
        DataSubjectScope scope,
        TimeProvider? clock,
        CancellationToken ct);
}

/// <summary>
/// The immutable inputs of one data operation, captured once at its entry. Everything below the entry reads this,
/// never an ambient static.
/// </summary>
public interface IDataOperationContext
{
    /// <summary>The operation's name, for diagnostics.</summary>
    string Operation { get; }

    /// <summary>Every scope grade, bound once at entry.</summary>
    DataScopeBinding Bound { get; }

    /// <summary>The partition the operation runs in, or null.</summary>
    string? Partition { get; }

    /// <summary>The scope read input for <paramref name="entity"/>.</summary>
    ReadScopeInput ReadScope(EntityDescriptor entity);

    /// <summary>The transaction coordinator in force, or null.</summary>
    ITransactionCoordinator? UnitOfWork { get; }
}
