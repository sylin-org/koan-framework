using System.Collections.Immutable;
using Koan.Core.Concurrency;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;

namespace Koan.Data.Core.Naming;

/// <summary>
/// The storage variants of one Entity on one store and source (data 3), for both planes: a record source binding holds
/// one with no source particle; each vector repository holds one with its routed source. A variant's
/// <see cref="ContainerName"/> is issued once, on first use, under the store's capability and grammar; every later
/// operation on the same variant reads it. Holds at most <c>capacity</c> variants besides its default, least recently
/// used first. Nothing it holds is disposable.
/// </summary>
internal sealed class StorageVariants
{
    private readonly INamingProvider _store;
    private readonly IServiceProvider _services;
    private readonly BoundedMemo<VariantKey, StorageVariant> _variants;
    private StorageNamingCapability? _naming;
    private StorageVariant? _default;

    internal StorageVariants(
        Type entity,
        INamingProvider store,
        NameGrammar names,
        string? source,
        int capacity,
        IServiceProvider services)
    {
        Entity = entity ?? throw new ArgumentNullException(nameof(entity));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Names = names ?? throw new ArgumentNullException(nameof(names));
        Source = StorageNameGenerator.NormalizeSource(source);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _variants = new BoundedMemo<VariantKey, StorageVariant>(capacity);
    }

    public Type Entity { get; }

    public string Provider => _store.Provider;

    /// <summary>The routed source folded into every name, or null (the record plane, or the default source).</summary>
    public string? Source { get; }

    /// <summary>The issued base container without partition or container-name particles.</summary>
    public ContainerName BaseContainer
    {
        get
        {
            var current = Volatile.Read(ref _default);
            if (current is not null) return current.Container;
            var issued = Issue(null, "", []);
            return (Interlocked.CompareExchange(ref _default, issued, null) ?? issued).Container;
        }
    }

    /// <summary>The store's name grammar every variant is issued under.</summary>
    public NameGrammar Names { get; }

    /// <summary>Whether these variants answer the store <paramref name="provider"/>'s name for <paramref name="entityType"/> on <paramref name="source"/>.</summary>
    public bool Serves(Type entityType, string provider, string? source)
        => Entity == entityType &&
           string.Equals(Provider, provider, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(Source, StorageNameGenerator.NormalizeSource(source), StringComparison.Ordinal);

    /// <summary>
    /// The variant for <paramref name="partition"/> under the container-name particles: those an operation bound at its
    /// entry (<paramref name="bound"/>, so no scope dimension is read again), else the ambient ones.
    /// </summary>
    public StorageVariant Variant(string? partition, ImmutableArray<(string Id, string Value)>? bound = null)
    {
        var extras = bound is { } values
            ? StorageNameParticleRegistry.Gather(Entity, values, _services)
            : StorageNameParticleRegistry.Gather(Entity, _services);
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

    private StorageVariant Issue(string? partition, string axis, Particle[] extras)
    {
        var naming = Volatile.Read(ref _naming);
        if (naming is null)
        {
            naming = _store.GetNamingCapability(_services);
            Volatile.Write(ref _naming, naming);
        }

        return new StorageVariant(partition, axis, StorageNameGenerator.Compose(Entity, partition, Source, extras, naming, Names));
    }

    private readonly record struct VariantKey(string? Partition, string Axis);
}

/// <summary>
/// One physical place an Entity's records live: a partition and a container-name axis signature, the
/// <see cref="ContainerName"/> issued for them once, and its variant node / family slots (R68).
/// </summary>
internal sealed record StorageVariant(string? Partition, string Axis, ContainerName Container)
{
    private AdapterNode? _node;
    private IndexPlan? _indexPlan;

    /// <summary>The variant's child node in the host's graph once attached by the binding.</summary>
    public AdapterNode? Node => Volatile.Read(ref _node);

    /// <summary>State a family layer attaches to this variant's node (R68).</summary>
    public T Slot<T>(Func<AdapterNode, T> create) where T : class
    {
        var node = Volatile.Read(ref _node)
            ?? throw new InvalidOperationException($"Variant '{Container.Value}' has no attached node.");
        return node.Slot(create);
    }

    /// <summary>Builds and memoizes this variant's framework <see cref="IndexPlan"/> once (data §6).</summary>
    public IndexPlan GetIndexPlan(Model.EntityDescriptor entity, NameGrammar names, IServiceProvider? services = null)
    {
        var current = Volatile.Read(ref _indexPlan);
        if (current is not null) return current;
        var built = IndexPlanBuilder.Build(entity, Container, names, services, partitioned: !string.IsNullOrEmpty(Partition));
        return Interlocked.CompareExchange(ref _indexPlan, built, null) ?? built;
    }

    internal void AttachNode(AdapterNode node) => Interlocked.CompareExchange(ref _node, node, null);
}
