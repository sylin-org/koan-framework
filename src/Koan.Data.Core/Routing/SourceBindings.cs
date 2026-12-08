using Koan.Core.Concurrency;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Readiness;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Routing;

/// <summary>
/// The host's source bindings (data 3): one per Entity and route generation, bounded by
/// <see cref="DataRuntimeOptions.RepositoryEntries"/>, least recently used first. A lookup resolves the route once, as
/// the key, and finds its binding; a binding whose route has moved on is never asked for again and ages out. Each holds
/// at most <see cref="DataRuntimeOptions.StorageVariantEntries"/> variants besides its default, so the names a host
/// holds are bounded by the product. Nothing a binding holds is disposable, so eviction disposes nothing.
/// </summary>
internal sealed class SourceBindings : IBindingSource, IAsyncDisposable, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly BoundedMemo<BindingKey, BindingEntry> _bindings;
    private readonly int _variantEntries;
    private DataSourceRegistry? _sources;
    private DataSourceNodes? _nodes;
    private IDataMappingPlans? _mappings;
    private bool _mappingsRead;

    public SourceBindings(IServiceProvider services, IOptions<DataRuntimeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        _services = services;
        _bindings = new BoundedMemo<BindingKey, BindingEntry>(options.Value.RepositoryEntries);
        _variantEntries = options.Value.StorageVariantEntries;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_variantEntries, nameof(DataRuntimeOptions.StorageVariantEntries));
    }

    public ValueTask DisposeAsync() => _bindings.DisposeAsync();

    public void Dispose() => _bindings.DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>The binding the ambient context routes <paramref name="entityType"/> to: one route resolution.</summary>
    public SourceBinding For(Type entityType)
    {
        var sources = _sources ??= _services.GetRequiredService<DataSourceRegistry>();
        return For(EntityDescriptor.For(entityType), AdapterResolver.ResolveStamp(entityType, _services, sources));
    }

    /// <summary>The binding <paramref name="stamp"/> names for <paramref name="entity"/>, created on first use.</summary>
    public SourceBinding For(EntityDescriptor entity, RouteStamp stamp)
        => _bindings.Get(
            new BindingKey(
                "record",
                entity.EntityType,
                stamp.Plan.RouteIdentity,
                stamp.ContentGeneration,
                stamp.IsDefaultDerived,
                stamp.IsDefaultDerived ? stamp.AuthorityRevision : 0),
            _ => new BindingEntry(Create(entity, stamp), onDispose: null)).Binding;

    /// <summary>
    /// Rents a family binding (such as vector) for <paramref name="entityType"/> and <paramref name="routeKey"/>,
    /// keeping any owned resources alive until all active leases return after eviction or host shutdown. The family
    /// names its adapter, plan and slot; this host creates and owns the binding.
    /// </summary>
    internal async ValueTask<Lease> RentFamily(
        string plane,
        Type entityType,
        string routeKey,
        Func<EntityDescriptor, DataSourceNodes, int, FamilyBinding> create,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plane);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(routeKey);
        ArgumentNullException.ThrowIfNull(create);
        var inner = await _bindings.Rent(
            new BindingKey(plane, entityType, routeKey, 0, false, 0),
            (_, _) =>
            {
                var nodes = _nodes ??= _services.GetRequiredService<DataSourceNodes>();
                var entity = EntityDescriptor.For(entityType);
                var family = create(entity, nodes, _variantEntries);
                var binding = new SourceBinding(
                    entity,
                    family.Source,
                    family.NamingProvider,
                    family.Names,
                    family.Plan,
                    nodes,
                    family.CreateNode,
                    _variantEntries,
                    _services);
                _ = binding.Slot(family.Slot.GetType(), () => family.Slot);
                return ValueTask.FromResult(new BindingEntry(binding, family.Release));
            },
            ct).ConfigureAwait(false);
        return new Lease(inner.Value.Binding, inner);
    }

    async ValueTask<IBindingLease> IBindingSource.RentFamily(
        string family,
        Type entityType,
        string routeKey,
        Func<EntityDescriptor, DataSourceNodes, int, FamilyBinding> create,
        CancellationToken ct) =>
        await RentFamily(family, entityType, routeKey, create, ct).ConfigureAwait(false);

    internal sealed class Lease : IBindingLease, IAsyncDisposable, IDisposable
    {
        private readonly IAsyncDisposable _inner;

        internal Lease(SourceBinding binding, IAsyncDisposable inner)
        {
            Binding = binding;
            _inner = inner;
        }

        public SourceBinding Binding { get; }

        IBindingContext IBindingLease.Binding => Binding;

        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public void Dispose() => _inner.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed class BindingEntry : IAsyncDisposable
    {
        private Func<ValueTask>? _onDispose;
        private int _disposed;

        internal BindingEntry(SourceBinding binding, Func<ValueTask>? onDispose)
        {
            Binding = binding;
            _onDispose = onDispose;
        }

        internal SourceBinding Binding { get; }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return default;
            return Interlocked.Exchange(ref _onDispose, null)?.Invoke() ?? default;
        }
    }

    /// <summary>
    /// The store <paramref name="provider"/>'s record name for <paramref name="entityType"/> under
    /// <paramref name="partition"/>, issued by storage variants: the current operation's when they serve them (the D3b
    /// bridge), under the container particles it bound at entry; else those of the binding the ambient context routes
    /// to, when it is on that store. Null when no variants serve the name.
    /// </summary>
    internal static ContainerName? Find(Type entityType, string provider, string? partition, IServiceProvider services)
    {
        if (CurrentDataOperation.Value is { Variants: { } current } operation && current.Serves(entityType, provider, null))
            return current.Variant(partition, operation.Bound.ContainerParticles).Container;
        if (!EntityDescriptor.TryFor(entityType, out _)) return null;
        if (services.GetService(typeof(SourceBindings)) is not SourceBindings bindings) return null;
        var variants = bindings.For(entityType).Variants;
        return variants.Serves(entityType, provider, null) ? variants.Variant(partition).Container : null;
    }

    private SourceBinding Create(EntityDescriptor entity, RouteStamp stamp)
    {
        var nodes = _nodes ??= _services.GetRequiredService<DataSourceNodes>();
        if (!_mappingsRead)
        {
            _mappings = _services.GetService<IDataMappingPlans>();
            _mappingsRead = true;
        }

        return new SourceBinding(
            entity,
            stamp,
            nodes,
            _mappings?.Find(stamp.Source, entity.EntityType),
            _variantEntries,
            _services);
    }

    private readonly record struct BindingKey(
        string Plane,
        Type Entity,
        string RouteIdentity,
        long ContentGeneration,
        bool DefaultDerived,
        long AuthorityRevision);
}
