using Koan.Core.Context;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Transactions;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// One data operation's inputs (data 3), captured once at its entry: the ambient entity context (partition, source, unit
/// of work), every scope grade bound once (logical values and their read filter, container particles, the physical
/// source), the clock, the cancellation token and the storage variants its names come from. Everything below the entry
/// reads it, never the ambient: a lifecycle hook, a nested operation or a store that changes the ambient changes nothing
/// this operation decided.
/// </summary>
internal sealed class DataOperationContext
{
    private DataOperationContext(
        string operation,
        DataScopeBinding bound,
        EntityContext.ContextState? ambient,
        ITransactionCoordinator? uncommitted,
        KoanContextFrame frame,
        TimeProvider clock,
        StorageVariants? variants,
        CancellationToken cancellation)
    {
        Operation = operation;
        Bound = bound;
        Ambient = ambient;
        Uncommitted = uncommitted;
        Frame = frame;
        Clock = clock;
        Variants = variants;
        Cancellation = cancellation;
    }

    /// <summary>
    /// Captures the operation's inputs. A schema operation (ensure ready, schema investigation) binds no shared-row
    /// dimension: a table is made, or its catalog read, with no subject in scope. Container and physical dimensions select
    /// distinct tables or sources, so they still bind.
    /// </summary>
    internal static DataOperationContext Capture(
        DataSubjectScope scope,
        string operation,
        bool schemaOnly,
        StorageVariants? variants,
        TimeProvider? hostClock,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var bound = schemaOnly && scope.ContainerDimensions.IsEmpty && scope.PhysicalDimensions.IsEmpty
            ? DataScopeBinding.Empty
            : scope.Bind(operation);
        return Capture(bound, operation, variants, hostClock, cancellation);
    }

    /// <summary>Captures the operation's inputs over a scope already bound at its entry.</summary>
    internal static DataOperationContext Capture(
        DataScopeBinding bound,
        string operation,
        StorageVariants? variants,
        TimeProvider? hostClock,
        CancellationToken cancellation)
    {
        var ambient = EntityContext.Current;
        var coordinator = ambient?.TransactionCoordinator;
        var uncommitted = TransactionCoordinator.AtomicDispatch ?? (coordinator is { IsCompleted: false } open ? open : null);
        var clock = coordinator is TransactionCoordinator held ? held.Clock : hostClock ?? TimeProvider.System;
        return new DataOperationContext(operation, bound, ambient, uncommitted, KoanContext.Capture(), clock, variants, cancellation);
    }

    /// <summary>The operation's name, as its refusals report it.</summary>
    public string Operation { get; }

    /// <summary>Every scope grade, bound once at entry.</summary>
    public DataScopeBinding Bound { get; }

    /// <summary>The entity context in force at entry: partition, source, adapter, unit of work, cache behaviour.</summary>
    public EntityContext.ContextState? Ambient { get; }

    /// <summary>The partition the operation runs in, or null.</summary>
    public string? Partition => Ambient?.Partition;

    /// <summary>The unit of work open at entry, or null.</summary>
    public ITransactionCoordinator? UnitOfWork => Ambient?.TransactionCoordinator;

    /// <summary>The open deferring scope the operation's writes join, or null.</summary>
    public ITransactionCoordinator? Deferring => Ambient?.Deferring;

    /// <summary>Whether a held transaction is open: nothing it writes is committed until the hold commits.</summary>
    public bool IsHeld => UnitOfWork is { IsHeld: true };

    /// <summary>
    /// The scope the operation's writes wait on: an open hold, an open deferring scope, or an atomic commit while it
    /// dispatches what it tracked. Null when the write stands once the store returns.
    /// </summary>
    public ITransactionCoordinator? Uncommitted { get; }

    /// <summary>
    /// The flow's <see cref="KoanContext"/> captured at entry: a module reads its own slot from it (soft delete's
    /// included types, a request's read filter), never the ambient.
    /// </summary>
    public KoanContextFrame Frame { get; }

    /// <summary>What a read-scope contributor may use for <paramref name="entity"/> in this operation.</summary>
    public ReadScopeInput ReadScope(EntityDescriptor entity) => new(entity, Bound.Values, Frame, Clock);

    /// <summary>The time the operation reads: the unit of work's clock inside one, else the host's.</summary>
    public TimeProvider Clock { get; }

    /// <summary>The storage variants the operation's names are issued from, or null.</summary>
    public StorageVariants? Variants { get; }

    public CancellationToken Cancellation { get; }

}

/// <summary>
/// The D3b bridge, widened in D4a: the data operation in flight, so a store's existing naming call
/// (<c>factory.ResolveStorage(type, partition, services)</c>, <c>VectorAdapterNaming.GetOrCompute</c>) answers from its
/// storage variants and bound container particles without resolving the route or reading a scope dimension again.
/// <para>Since D5b it is the operation slot of the one legacy store frame (<see cref="LegacyStoreAmbient"/>), which also
/// carries the managed-field write values (<see cref="ManagedFieldWriteScope"/>). The frame is set only by the record
/// pipeline's legacy store path (<see cref="Stores.LegacyPath{TEntity,TKey}"/>, entered by the pipeline's guard) and, for
/// its own plane, by the vector facade (<c>ScopedVectorRepository</c>). D5c gives primitive stores their operation and
/// write values explicitly; the remaining connector readers go with their phase-3 family rebuild, and it is deleted.</para>
/// </summary>
internal static class CurrentDataOperation
{
    internal static DataOperationContext? Value => LegacyStoreAmbient.Current?.Operation as DataOperationContext;

    /// <summary>Makes <paramref name="operation"/> current in a new frame with no write values until the returned scope is
    /// disposed, which restores the previous frame; null changes nothing.</summary>
    internal static Scope Enter(DataOperationContext? operation)
    {
        if (operation is null) return default;
        var outer = LegacyStoreAmbient.Swap(new LegacyStoreAmbient.Frame(operation, null, null));
        return new Scope(outer, entered: true);
    }

    internal readonly struct Scope(LegacyStoreAmbient.Frame? outer, bool entered) : IDisposable
    {
        public void Dispose()
        {
            if (entered) LegacyStoreAmbient.Restore(outer);
        }
    }
}
