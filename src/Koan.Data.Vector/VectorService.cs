using System.Diagnostics.CodeAnalysis;
using Koan.Core.Providers;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Routing;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Model;
using Koan.Data.Vector.Pipeline;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector;

internal sealed class VectorService : IVectorService, IVectorRuntime
{
    private const string VectorFamily = "vector";
    private const string VectorPillar = "Vector";

    private readonly IServiceProvider _services;
    private readonly IVectorAdapterParticipation _participation;
    private readonly VectorSpaceDeclarationCatalog _spaces;
    private readonly DataSourceRegistry _sources;
    private readonly VectorProviderCatalog _providers;
    private readonly IBindingSource _bindings;
    private readonly VectorMetadataMaterializer _metadata;
    private readonly ProviderElections _elections;
    private readonly string? _defaultProvider;
    private int _electionsRun;

    public VectorService(
        IServiceProvider services,
        IVectorAdapterParticipation participation,
        VectorSpaceDeclarationCatalog spaces,
        DataSourceRegistry sources,
        VectorProviderCatalog providers,
        IBindingSource bindings,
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
    }

    internal int ElectionCount => Volatile.Read(ref _electionsRun);

    public IVectorSearchRepository<TEntity, TKey>? TryGetRepository<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var (execution, _) = TryRentAsync<TEntity, TKey>(
                DataOperationEffect.Read,
                "vector repository resolution",
                CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        if (execution is null) return null;
        using (execution) return execution.Repository;
    }

    public VectorExecution<TEntity, TKey> Resolve<TEntity, TKey>(DataOperationEffect effect, string operation)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        RentAsync<TEntity, TKey>(effect, operation, CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();

    public async ValueTask<VectorExecution<TEntity, TKey>> RentAsync<TEntity, TKey>(
        DataOperationEffect effect,
        string operation,
        CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var (execution, unavailableReason) = await TryRentAsync<TEntity, TKey>(effect, operation, ct).ConfigureAwait(false);
        return execution ?? throw new InvalidOperationException(unavailableReason);
    }

    private async ValueTask<(VectorExecution<TEntity, TKey>? Execution, string? UnavailableReason)> TryRentAsync<TEntity, TKey>(
        DataOperationEffect effect,
        string operation,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var route = RoutedSource.Resolve<TEntity>(_services);
        var routeKey = VectorRouteKey(route);
        IBindingLease lease;
        try
        {
            lease = await _bindings.RentFamily(
                VectorFamily,
                typeof(TEntity),
                routeKey,
                (desc, nodes, variantEntries) =>
                {
                    var space = _spaces.Resolve(typeof(TEntity), route, _services);
                    var elected = ElectFactory<TEntity>(desc, space.Source, out var reason)
                        ?? throw new VectorAdapterUnavailableException(reason!);
                    var sourcePlan = _sources.GetPlan(space.Source, elected.Provider);
                    var nodeDescriptor = elected is IDataSourceNodeFactory nodeFactory
                        ? nodeFactory.DeclareSource(_services, sourcePlan)
                        : null;
                    var slot = new VectorBindingSlot(elected, space, sourcePlan);
                    return new FamilyBinding(
                        space.Source,
                        elected,
                        elected.Names,
                        sourcePlan,
                        () => nodes.FamilySource("Vector", "vector", sourcePlan, elected.Names, elected.Aliases, nodeDescriptor),
                        slot,
                        slot.DisposeAsync);
                },
                ct).ConfigureAwait(false);
        }
        catch (VectorAdapterUnavailableException unavailable)
        {
            return (null, unavailable.Message);
        }

        try
        {
            var binding = lease.Binding;
            var slot = binding.Slot(typeof(VectorBindingSlot),
                    static () => throw new InvalidOperationException("Vector binding slot missing.")) as VectorBindingSlot
                ?? throw new InvalidOperationException("Vector binding slot missing.");
            slot.Source.Demand(effect, operation);

            var repository = slot.GetOrCreateRepository<TEntity, TKey>(
                () => Create<TEntity, TKey>(binding, slot.Factory, slot.Space));
            return (new VectorExecution<TEntity, TKey>(slot.Space, slot.Source, repository, _metadata, lease), null);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private IVectorSearchRepository<TEntity, TKey> Create<TEntity, TKey>(
        IBindingContext binding,
        IVectorAdapterFactory factory,
        VectorSpacePlan space)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        _participation.Observe(factory.Provider, space.Source);
        if (factory is not IVectorStoreFactory storeFactory)
            throw new InvalidOperationException(
                $"Vector adapter '{factory.Provider}' does not implement IVectorStoreFactory. " +
                "The legacy vector repository path is closed; rebuild the adapter on IVectorStore<TKey>.");

        var store = storeFactory.CreateStore<TEntity, TKey>(_services, binding, space);
        return new VectorPipeline<TEntity, TKey>(
            binding,
            store,
            storeFactory.StoreProfile,
            storeFactory.VectorProfile,
            space,
            _services);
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
        var vectorAdapter = descriptor.Facet<VectorFacet>().Adapter;
        var required = !string.IsNullOrWhiteSpace(vectorAdapter)
            ? vectorAdapter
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

    internal sealed class VectorBindingSlot(
        IVectorAdapterFactory factory,
        VectorSpacePlan space,
        DataSourcePlan source)
    {
        private readonly object _gate = new();
        private object? _repository;
        private int _disposed;

        public IVectorAdapterFactory Factory { get; } = factory;
        public VectorSpacePlan Space { get; } = space;
        public DataSourcePlan Source { get; } = source;

        internal IVectorSearchRepository<TEntity, TKey> GetOrCreateRepository<TEntity, TKey>(
            Func<IVectorSearchRepository<TEntity, TKey>> create)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            if (Volatile.Read(ref _repository) is IVectorSearchRepository<TEntity, TKey> existing)
                return existing;

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_repository is IVectorSearchRepository<TEntity, TKey> created)
                    return created;
                if (_repository is not null)
                    throw new InvalidOperationException(
                        $"Vector binding for '{typeof(TEntity).Name}' already holds a repository of another key shape.");

                var repository = create();
                Volatile.Write(ref _repository, repository);
                return repository;
            }
        }

        internal ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return default;
            object? repository;
            lock (_gate)
            {
                repository = _repository;
                _repository = null;
            }

            return repository switch
            {
                IAsyncDisposable asyncDisposable => asyncDisposable.DisposeAsync(),
                IDisposable disposable => DisposeSync(disposable),
                _ => default
            };

            static ValueTask DisposeSync(IDisposable disposable)
            {
                disposable.Dispose();
                return default;
            }
        }
    }

    private sealed class VectorAdapterUnavailableException(string message) : Exception(message);
}
