using System.Diagnostics.CodeAnalysis;
using Koan.Core.Providers;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Routing;
using Koan.Data.Vector.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector;

internal sealed class VectorService : IVectorService, IVectorRuntime, IDisposable, IAsyncDisposable
{
    private const string VectorFamily = "vector";
    private const string VectorPillar = "Vector";

    private readonly IServiceProvider _services;
    private readonly IVectorAdapterParticipation _participation;
    private readonly VectorSpaceDeclarationCatalog _spaces;
    private readonly DataSourceRegistry _sources;
    private readonly VectorProviderCatalog _providers;
    private readonly SourceBindings _bindings;
    private readonly VectorMetadataMaterializer _metadata;
    private readonly ProviderElections _elections;
    private readonly string? _defaultProvider;
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<CacheKey, Lazy<object>> _repositories = new();
    private int _electionsRun;
    private int _disposed;

    public VectorService(
        IServiceProvider services,
        IVectorAdapterParticipation participation,
        VectorSpaceDeclarationCatalog spaces,
        DataSourceRegistry sources,
        VectorProviderCatalog providers,
        SourceBindings bindings,
        VectorMetadataMaterializer metadata,
        IOptions<VectorDefaultsOptions> options)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _participation = participation ?? throw new ArgumentNullException(nameof(participation));
        _spaces = spaces ?? throw new ArgumentNullException(nameof(spaces));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        ArgumentNullException.ThrowIfNull(options);
        _defaultProvider = options.Value.DefaultProvider;
        _elections = services.GetService<ProviderElections>()
            ?? new ProviderElections(services.GetService<IConfiguration>());
        _capacity = options.Value.RepositoryEntries > 0
            ? options.Value.RepositoryEntries
            : throw new InvalidOperationException("VectorDefaults:RepositoryEntries must be greater than zero.");
    }

    internal int ElectionCount => Volatile.Read(ref _electionsRun);

    public IVectorSearchRepository<TEntity, TKey>? TryGetRepository<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        TryResolve<TEntity, TKey>(DataOperationEffect.Read, "vector repository resolution", out var execution, out _)
            ? execution.Repository
            : null;

    public VectorExecution<TEntity, TKey> Resolve<TEntity, TKey>(DataOperationEffect effect, string operation)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        TryResolve<TEntity, TKey>(effect, operation, out var execution, out var unavailableReason)
            ? execution
            : throw new InvalidOperationException(unavailableReason);

    private bool TryResolve<TEntity, TKey>(
        DataOperationEffect effect,
        string operation,
        [NotNullWhen(true)] out VectorExecution<TEntity, TKey>? execution,
        [NotNullWhen(false)] out string? unavailableReason)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var bindingResult = TryBind<TEntity>();
        if (!bindingResult.IsBound)
        {
            execution = null;
            unavailableReason = bindingResult.UnavailableReason!;
            return false;
        }

        var binding = bindingResult.Binding!;
        var slot = bindingResult.Slot!;
        slot.Source.Demand(effect, operation);

        var space = slot.Space;
        var factory = slot.Factory;
        var key = new CacheKey(
            typeof(TEntity),
            typeof(TKey),
            factory.Provider,
            space.Source,
            space.Name,
            space.Dimensions,
            space.Metric,
            space.Visibility,
            space.Model);
        Lazy<object> lazy;
        lock (_gate)
        {
            if (!_repositories.TryGetValue(key, out lazy!))
            {
                if (_repositories.Count >= _capacity)
                    throw new InvalidOperationException(
                        $"The host Vector repository cache reached its configured limit of {_capacity}. " +
                        "Reduce declared source/entity spaces or increase VectorDefaults:RepositoryEntries.");
                lazy = new Lazy<object>(
                    () => Create<TEntity, TKey>(factory, space, binding.Variants),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _repositories.Add(key, lazy);
            }
        }

        try
        {
            execution = new VectorExecution<TEntity, TKey>(
                space,
                slot.Source,
                (IVectorSearchRepository<TEntity, TKey>)lazy.Value,
                _metadata);
            unavailableReason = null;
            return true;
        }
        catch
        {
            lock (_gate)
                if (_repositories.TryGetValue(key, out var current) && ReferenceEquals(current, lazy))
                    _repositories.Remove(key);
            throw;
        }
    }

    private VectorBindingResult TryBind<TEntity>()
        where TEntity : class
    {
        var route = RoutedSource.Resolve<TEntity>(_services);
        var routeKey = VectorRouteKey(route);
        if (_bindings.TryGetFamily(VectorFamily, typeof(TEntity), routeKey, out var existing))
        {
            return new VectorBindingResult(
                existing,
                existing.Slot<VectorBindingSlot>(static () => throw new InvalidOperationException("Vector binding slot missing.")),
                null);
        }

        var descriptor = EntityDescriptor.For(typeof(TEntity));
        var space = _spaces.Resolve(typeof(TEntity), route, _services);
        var elected = ElectFactory<TEntity>(descriptor, space.Source, out var unavailableReason);
        if (elected is null)
            return new VectorBindingResult(null, null, unavailableReason!);

        var sourcePlan = _sources.GetPlan(space.Source, elected.Provider);
        var binding = _bindings.ForFamily(
            VectorFamily,
            typeof(TEntity),
            routeKey,
            (desc, nodes, variantEntries) =>
            {
                var created = new SourceBinding(
                    desc,
                    space.Source,
                    elected,
                    elected.Names,
                    sourcePlan,
                    nodes,
                    () => nodes.VectorSource(sourcePlan, elected.Names, elected.Aliases),
                    variantEntries,
                    _services);
                _ = created.Slot(() => new VectorBindingSlot(elected, space, sourcePlan));
                return created;
            });

        return new VectorBindingResult(
            binding,
            binding.Slot<VectorBindingSlot>(static () => throw new InvalidOperationException("Vector binding slot missing.")),
            null);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var repository in CreatedRepositories())
            if (repository is IDisposable disposable) disposable.Dispose();
            else if (repository is IAsyncDisposable asyncDisposable)
                asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        lock (_gate) _repositories.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var repository in CreatedRepositories())
            if (repository is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            else if (repository is IDisposable disposable) disposable.Dispose();
        lock (_gate) _repositories.Clear();
    }

    private object Create<TEntity, TKey>(
        IVectorAdapterFactory factory,
        VectorSpacePlan space,
        StorageVariants names)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        _participation.Observe(factory.Provider, space.Source);
        var inner = factory.Create<TEntity, TKey>(_services, space);
        return new ScopedVectorRepository<TEntity, TKey>(inner, names, _services);
    }

    private IVectorAdapterFactory? ElectFactory<TEntity>(
        EntityDescriptor descriptor,
        string source,
        out string? unavailableReason)
        where TEntity : class
    {
        Interlocked.Increment(ref _electionsRun);
        if (_providers.Candidates.Count == 0)
        {
            unavailableReason = $"No vector adapter is available for '{typeof(TEntity).Name}'. Reference one Vector connector.";
            return null;
        }

        var providerPreference = _elections.Get(VectorPillar);
        var sourceAdapter = _sources.GetSource(source)?.Adapter;
        var required = !string.IsNullOrWhiteSpace(descriptor.VectorAdapter)
            ? descriptor.VectorAdapter
            : !string.IsNullOrWhiteSpace(_defaultProvider)
                ? _defaultProvider
                : !string.IsNullOrWhiteSpace(providerPreference)
                    ? providerPreference
                    : !string.IsNullOrWhiteSpace(sourceAdapter) && _providers.Find(sourceAdapter) is not null
                        ? sourceAdapter
                        : null;

        if (required is not null)
        {
            unavailableReason = null;
            return _providers.Find(required) ?? throw RequiredProviderUnavailable<TEntity>(required, _providers);
        }

        var preferred = descriptor.Adapter;
        var selected = !string.IsNullOrWhiteSpace(preferred) ? _providers.Find(preferred) : null;
        selected ??= _providers.SelectAutomatic();
        if (selected is null)
        {
            unavailableReason = $"No vector adapter could be elected for '{typeof(TEntity).Name}'. " +
                                "Reference one connector or configure VectorDefaults:DefaultProvider.";
            return null;
        }

        unavailableReason = null;
        return selected;
    }

    private object[] CreatedRepositories()
    {
        lock (_gate)
            return _repositories.Values
                .Where(static value => value.IsValueCreated)
                .Select(static value => value.Value)
                .Distinct(ReferenceEqualityComparer.Instance)
                .ToArray();
    }

    private static string VectorRouteKey(RoutedSource route) =>
        $"{(int)route.Kind}:{(route.Source ?? string.Empty).Trim().ToUpperInvariant()}";

    private static InvalidOperationException RequiredProviderUnavailable<TEntity>(
        string requested,
        VectorProviderCatalog providers)
    {
        var choices = providers.Candidates.Count == 0
            ? "none"
            : string.Join(", ", providers.Candidates.Select(static candidate => candidate.Id));
        return new InvalidOperationException(
            $"Entity '{typeof(TEntity).Name}' requires vector provider '{requested}', but it is unavailable. " +
            $"Referenced vector providers: {choices}. Correct the VectorAdapter/default provider or reference the intended connector; Koan will not substitute an unrelated provider.");
    }

    internal sealed record VectorBindingSlot(
        IVectorAdapterFactory Factory,
        VectorSpacePlan Space,
        DataSourcePlan Source);

    private readonly record struct VectorBindingResult(
        SourceBinding? Binding,
        VectorBindingSlot? Slot,
        string? UnavailableReason)
    {
        public bool IsBound => Binding is not null && Slot is not null;
    }

    private readonly record struct CacheKey(
        Type Entity,
        Type Key,
        string Provider,
        string Source,
        string Space,
        int Dimensions,
        VectorMetric Metric,
        VectorVisibility Visibility,
        string? Model);
}
