using Koan.Core.Concurrency;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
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
internal sealed class SourceBindings
{
    private readonly IServiceProvider _services;
    private readonly BoundedMemo<BindingKey, SourceBinding> _bindings;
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
        _bindings = new BoundedMemo<BindingKey, SourceBinding>(options.Value.RepositoryEntries);
        _variantEntries = options.Value.StorageVariantEntries;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_variantEntries, nameof(DataRuntimeOptions.StorageVariantEntries));
    }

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
                entity.EntityType,
                stamp.Plan.RouteIdentity,
                stamp.ContentGeneration,
                stamp.IsDefaultDerived,
                stamp.IsDefaultDerived ? stamp.AuthorityRevision : 0),
            _ => Create(entity, stamp));

    /// <summary>
    /// The binding that answers the store <paramref name="provider"/>'s name for <paramref name="entityType"/>: the
    /// current operation's when it serves them (the D3b bridge), else the one the ambient context routes to.
    /// </summary>
    internal static SourceBinding? Find(Type entityType, string provider, IServiceProvider services)
    {
        if (CurrentSourceBinding.Value is { } current && current.Serves(entityType, provider)) return current;
        if (!EntityDescriptor.TryFor(entityType, out _)) return null;
        if (services.GetService(typeof(SourceBindings)) is not SourceBindings bindings) return null;
        var binding = bindings.For(entityType);
        return binding.Serves(entityType, provider) ? binding : null;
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
            nodes.Source(stamp.Plan),
            _mappings?.Find(stamp.Source, entity.EntityType),
            _variantEntries,
            _services);
    }

    private readonly record struct BindingKey(
        Type Entity,
        string RouteIdentity,
        long ContentGeneration,
        bool DefaultDerived,
        long AuthorityRevision);
}

/// <summary>
/// The D3b bridge: the source binding of the operation in flight, so a store's existing naming call
/// (<c>factory.ResolveStorage(type, partition, services)</c>) answers from its binding's variant without resolving the
/// route again. Set and restored only where the Data-owned pipeline activates an operation's guard; read only by the
/// <c>ResolveStorage</c> extension. D4 absorbs it into the operation context; D5 hands stores their binding in
/// <c>Create</c> and deletes it.
/// </summary>
internal static class CurrentSourceBinding
{
    private static readonly AsyncLocal<SourceBinding?> Current = new();

    internal static SourceBinding? Value => Current.Value;

    /// <summary>Makes <paramref name="binding"/> current and returns the one it replaces, for <see cref="Restore"/>.</summary>
    internal static SourceBinding? Enter(SourceBinding binding)
    {
        var outer = Current.Value;
        Current.Value = binding;
        return outer;
    }

    internal static void Restore(SourceBinding? outer) => Current.Value = outer;
}
