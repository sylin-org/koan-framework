using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;

namespace Koan.Data.Core.Routing;

/// <summary>
/// One Entity bound to one route generation (data 3): the elected store, its source plan and route, the source's node
/// (whose profile carries the store's name grammar), the mapping plan, the Data-owned repository facade and the storage
/// variants it has issued names for. <see cref="SourceBindings"/> holds it under the Entity and the route's repository
/// identity, so a committed cutover or a new content generation is a new binding and the old one ages out.
/// </summary>
/// <remarks>
/// Nothing it holds is disposable: the repository facade and the store's repository own no connection (the factory and
/// the source's node do), and a variant is a name. An aged-out binding disposes nothing.
/// </remarks>
internal sealed class SourceBinding
{
    private readonly object _gate = new();
    private object? _repository;

    internal SourceBinding(
        EntityDescriptor entity,
        RouteStamp stamp,
        AdapterNode node,
        MappingPlan? mapping,
        int variantEntries,
        IServiceProvider services)
    {
        Entity = entity;
        Factory = stamp.Factory;
        Source = stamp.Source;
        Receipt = stamp.Receipt;
        Route = stamp.Bind();
        Node = node;
        Mapping = mapping;
        Variants = new StorageVariants(entity.EntityType, stamp.Factory, Names, source: null, variantEntries, services);
    }

    public EntityDescriptor Entity { get; }

    public IDataAdapterFactory Factory { get; }

    public string Source { get; }

    public Koan.Core.Providers.ProviderSelectionReceipt Receipt { get; }

    public DataRouteBinding Route { get; }

    /// <summary>The source's node; its <c>Profile.Names</c> is the grammar this binding issues names under.</summary>
    public AdapterNode Node { get; }

    /// <summary>The Entity's mapping plan on this source, read once; null when it has none.</summary>
    public MappingPlan? Mapping { get; }

    /// <summary>The store's name grammar, as the source's node declares it.</summary>
    public NameGrammar Names => Node.Declaration.Profile.Names ?? NameGrammar.Unbounded;

    /// <summary>
    /// The storage variants this binding has issued names for, under <see cref="Names"/> and with no source particle: a
    /// variant's name is issued once, on first use, and every later operation on the same variant reads it.
    /// </summary>
    public StorageVariants Variants { get; }

    /// <summary>The Data-owned repository facade for this binding, created once by <paramref name="create"/>.</summary>
    public IDataRepository<TEntity, TKey> Repository<TEntity, TKey>(Func<SourceBinding, IDataRepository<TEntity, TKey>> create)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (Volatile.Read(ref _repository) is IDataRepository<TEntity, TKey> existing) return existing;
        lock (_gate)
        {
            if (_repository is IDataRepository<TEntity, TKey> created) return created;
            var repository = create(this);
            Volatile.Write(ref _repository, repository);
            return repository;
        }
    }
}
