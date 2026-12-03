using Koan.Core.Concurrency;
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
    private readonly IServiceProvider _services;
    private readonly BoundedMemo<VariantKey, StorageVariant> _variants;
    private readonly object _gate = new();
    private StorageNamingCapability? _naming;
    private StorageVariant? _default;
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
        _services = services;
        _variants = new BoundedMemo<VariantKey, StorageVariant>(variantEntries);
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

    /// <summary>Whether this binding answers a name the store <paramref name="provider"/> asks for <paramref name="entityType"/>.</summary>
    public bool Serves(Type entityType, string provider)
        => Entity.EntityType == entityType && string.Equals(Factory.Provider, provider, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The storage variant for <paramref name="partition"/> under the ambient container-name particles: its name is
    /// issued once, on first use, and every later operation on the same variant reads it.
    /// </summary>
    public StorageVariant Variant(string? partition)
    {
        var extras = StorageNameParticleRegistry.Gather(Entity.EntityType, _services);
        var trimmed = string.IsNullOrWhiteSpace(partition) ? null : partition.Trim();
        if (trimmed is null && extras.Length == 0)
        {
            var current = Volatile.Read(ref _default);
            if (current is not null) return current;
            var issued = Issue(null, "", extras);
            return Interlocked.CompareExchange(ref _default, issued, null) ?? issued;
        }

        var axis = StorageNameGenerator.AxisKey(extras);
        return _variants.Get(new VariantKey(trimmed, axis), key => Issue(key.Partition, key.Axis, extras));
    }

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

    private StorageVariant Issue(string? partition, string axis, Koan.Core.Naming.Particle[] extras)
    {
        var naming = Volatile.Read(ref _naming);
        if (naming is null)
        {
            naming = Factory.GetNamingCapability(_services);
            Volatile.Write(ref _naming, naming);
        }

        return new StorageVariant(partition, axis, StorageNameGenerator.Compose(Entity.EntityType, partition, extras, naming, Names));
    }

    private readonly record struct VariantKey(string? Partition, string Axis);
}

/// <summary>
/// One physical place an Entity's records live under a binding: a partition and a container-name axis signature, and
/// the <see cref="ContainerName"/> issued for them once.
/// </summary>
internal sealed record StorageVariant(string? Partition, string Axis, ContainerName Container);
