using System.Collections.Concurrent;
using System.Collections.Immutable;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Stores;
using Microsoft.Extensions.DependencyInjection;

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
internal sealed class SourceBinding : IDataStoreBinding, IBindingContext
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Type, object> _slots = new();
    private readonly DataSourceNodes _nodes;
    private readonly string _bindingKey;
    private readonly NameGrammar? _names;
    private readonly Func<AdapterNode>? _createNode;
    private AdapterNode? _node;
    private AdapterNode? _bindingNode;
    private IDataTargetLifecycle? _lifecycle;
    private object? _repository;
    private object? _path;
    private bool _activated;
    private readonly IServiceProvider _services;

    internal SourceBinding(
        EntityDescriptor entity,
        RouteStamp stamp,
        DataSourceNodes nodes,
        MappingPlan? mapping,
        int variantEntries,
        IServiceProvider services)
    {
        _services = services;
        _nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
        Entity = entity;
        Factory = stamp.Factory;
        Source = stamp.Source;
        Receipt = stamp.Receipt;
        Route = stamp.Bind();
        Mapping = mapping;
        _bindingKey = $"binding:{entity.RootType.FullName ?? entity.EntityType.Name}";
        Variants = new StorageVariants(entity.EntityType, stamp.Factory, Names, source: null, variantEntries, services);
    }

    internal SourceBinding(
        EntityDescriptor entity,
        string source,
        INamingProvider namingProvider,
        NameGrammar names,
        DataSourcePlan plan,
        DataSourceNodes nodes,
        Func<AdapterNode> createNode,
        int variantEntries,
        IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
        _createNode = createNode ?? throw new ArgumentNullException(nameof(createNode));
        _names = names ?? NameGrammar.Unbounded;
        Entity = entity ?? throw new ArgumentNullException(nameof(entity));
        Factory = null!;
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Receipt = null!;
        Route = new DataRouteBinding(plan ?? throw new ArgumentNullException(nameof(plan)), DataRouteOrigin.ExplicitSource, 0, 0);
        _bindingKey = $"binding:{entity.RootType.FullName ?? entity.EntityType.Name}";
        Variants = new StorageVariants(entity.EntityType, namingProvider, Names, source, variantEntries, services);
    }

    public EntityDescriptor Entity { get; }

    public IRecordStoreFactory Factory { get; }

    public string Source { get; }

    public ContainerName BaseContainer => Variants.BaseContainer;

    public Koan.Core.Providers.ProviderSelectionReceipt Receipt { get; }

    public DataRouteBinding Route { get; }

    /// <summary>The source's node; declared lazily on activation or first node use so pure diagnostics do not touch it.</summary>
    public AdapterNode Node => Volatile.Read(ref _node) ?? EnsureNode();

    private AdapterNode EnsureNode()
    {
        var node = _createNode is not null ? _createNode() : _nodes.Source(Route.Plan);
        return Interlocked.CompareExchange(ref _node, node, null) ?? node;
    }

    AdapterNode IDataStoreBinding.SourceNode => Node;

    AdapterNode IDataStoreBinding.BindingNode => BindingNode;

    AdapterNode IDataStoreBinding.VariantNode(ContainerName container)
    {
        var lifecycle = Volatile.Read(ref _lifecycle);
        return _nodes.Child(
            BindingNode,
            $"variant:{container.Value}",
            Route.Plan,
            lifecycle?.VariantLifecycle(container),
            lifecycle?.ProvisionConsent ?? false);
    }

    DataSourcePlan IDataStoreBinding.Plan => Route.Plan;

    /// <summary>This Entity binding's child node under <see cref="Node"/>, carrying binding status and family slots.</summary>
    internal AdapterNode BindingNode
    {
        get
        {
            if (Volatile.Read(ref _bindingNode) is { } existing) return existing;
            lock (_gate)
            {
                if (_bindingNode is { } locked) return locked;
                var lifecycle = _lifecycle;
                var node = _nodes.Child(
                    Node,
                    _bindingKey,
                    Route.Plan,
                    lifecycle?.BindingLifecycle,
                    lifecycle?.ProvisionConsent ?? false);
                Volatile.Write(ref _bindingNode, node);
                return node;
            }
        }
    }

    /// <summary>Family state slot attached to this binding without activating or declaring its source node.</summary>
    public object Slot(Type type, Func<object> create)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(create);
        return _slots.GetOrAdd(type, static (_, factory) => factory(), create);
    }

    /// <summary>Family state slot attached to this binding's node (R68).</summary>
    public T Slot<T>(Func<AdapterNode, T> create) where T : class => BindingNode.Slot(create);

    internal void AttachLifecycle(IDataTargetLifecycle? lifecycle)
    {
        if (lifecycle is null) return;
        lock (_gate)
        {
            _lifecycle = lifecycle;
            if (_bindingNode is { Status.State: NodeState.Pending } pending &&
                lifecycle.BindingLifecycle is not null &&
                pending.Declaration.Steps.Count == 0)
            {
                Node.Forget(_bindingKey);
                Volatile.Write(ref _bindingNode, null);
            }
        }
    }

    internal AdapterNode VariantNode(StorageVariant variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        var lifecycle = Volatile.Read(ref _lifecycle);
        var child = _nodes.Child(
            BindingNode,
            $"variant:{variant.Container.Value}",
            Route.Plan,
            lifecycle?.VariantLifecycle(variant.Container),
            lifecycle?.ProvisionConsent ?? false);
        variant.AttachNode(child);
        return child;
    }

    /// <summary>The Entity's mapping plan on this source, read once; null when it has none.</summary>
    public MappingPlan? Mapping { get; }

    /// <summary>The store's name grammar, as the source's node declares it.</summary>
    public NameGrammar Names => Volatile.Read(ref _node)?.Declaration.Profile.Names ?? _names ?? Factory?.Names ?? NameGrammar.Unbounded;

    /// <summary>
    /// The storage variants this binding has issued names for, under <see cref="Names"/> and with no source particle: a
    /// variant's name is issued once, on first use, and every later operation on the same variant reads it.
    /// </summary>
    public StorageVariants Variants { get; }

    bool IBindingContext.IgnoreAmbientPartition => Entity.Policy.IgnoreAmbientPartition;

    StorageLocation IBindingContext.ResolveVariant(
        string? partition,
        ImmutableArray<(string Id, string Value)> containerParticles)
    {
        var variant = Variants.Variant(partition, containerParticles);
        return new StorageLocation(variant.Container, variant.Node);
    }

    void IBindingContext.AttachLifecycle(IDataTargetLifecycle lifecycle) => AttachLifecycle(lifecycle);

    IDataOperationContext IBindingContext.Capture(
        string operation,
        bool schemaOnly,
        DataSubjectScope scope,
        TimeProvider? clock,
        CancellationToken ct) =>
        DataOperationContext.Capture(scope, operation, schemaOnly, Variants, clock, ct);

    /// <summary>Returns the physical store path, before Entity decorators, for this route generation.</summary>
    internal IStorePath<TEntity, TKey> Path<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (Volatile.Read(ref _path) is IStorePath<TEntity, TKey> existing) return existing;
        lock (_gate)
        {
            if (_path is IStorePath<TEntity, TKey> created) return created;
            IStorePath<TEntity, TKey> path = Factory switch
            {
                IDataStoreFactory primitive => new PrimitivePath<TEntity, TKey>(
                    this, primitive.Create<TEntity, TKey>(_services, this), primitive.Profile),
                IDataAdapterFactory legacy => new LegacyPath<TEntity, TKey>(legacy.Create<TEntity, TKey>(_services, Source)),
                _ => throw new InvalidOperationException($"Record factory '{Factory.Provider}' does not create a store.")
            };
            Volatile.Write(ref _path, path);
            return path;
        }
    }

    internal IStorePath<TEntity, TKey> Decorate<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var path = Path<TEntity, TKey>();
        var context = new DataRepositoryDecorationContext(Route.Plan.Source, Route.Plan.Adapter, Route.Namespace);
        foreach (var decorator in _services.GetServices<IStorePathDecorator>())
            path = decorator.TryDecorate(path, context, _services) ?? path;
        return path;
    }

    internal void Activate()
    {
        if (Volatile.Read(ref _activated)) return;
        lock (_gate)
        {
            if (_activated) return;
            _ = Node;
            if (_services.GetService<DataDiagnostics>() is { } diagnostics)
            {
                diagnostics.ObserveSourcePlan(Route.Plan, DataClaimSet.Describe(Factory, Source));
                diagnostics.ObserveParticipation(Factory.Provider, Source, Route.IsDefaultDerived
                    ? DataAdapterParticipationRole.DefaultDerived
                    : DataAdapterParticipationRole.Explicit);
            }
            Volatile.Write(ref _activated, true);
        }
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
}
