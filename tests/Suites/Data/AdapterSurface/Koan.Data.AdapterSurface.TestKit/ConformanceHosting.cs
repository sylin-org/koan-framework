using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>A reflective Koan host whose flow scope isolates <see cref="AppHost.Current"/> per async test.</summary>
public class DataBoundHost : IAsyncDisposable
{
    private readonly IntegrationHost _host;
    private readonly IDisposable _scope;

    internal DataBoundHost(IntegrationHost host)
    {
        _host = host;
        _scope = host.Enter();
    }

    public IServiceProvider Services => _host.Services;

    public async ValueTask DisposeAsync()
    {
        _scope.Dispose();
        await _host.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Boots the real Koan host a data spec runs in; the conformance and saturation bases share it.</summary>
internal static class ConformanceHosting
{
    /// <summary>Bound capabilities for <typeparamref name="TEntity"/> from the repository <see cref="IDataService"/> resolves.</summary>
    public static DataCapabilities ResolveCapabilities<TEntity, TKey>(IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var repo = services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();
        return DataCapabilities.For(repo, repo.GetType().Name);
    }

    public static async Task<IntegrationHost> Start(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action? declare,
        Action<IServiceCollection>? configure,
        CancellationToken ct)
        => await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                if (declare is null) services.AddKoan();
                else services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(ct)
            .ConfigureAwait(false);

    public static async Task<IntegrationHost> StartTyped(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action<KoanApplicationBuilder> declare,
        Action<IServiceCollection>? configure,
        CancellationToken ct)
        => await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(ct)
            .ConfigureAwait(false);
}

/// <summary>Hides a store's optional capabilities so the framework's fallback paths run.</summary>
public static class OptionalCapabilityHiding
{
    /// <summary>
    /// Wraps every registered <see cref="IDataStoreFactory"/> in <paramref name="services"/> so created stores expose
    /// ONLY the five <see cref="IDataStore{TEntity, TKey}"/> primitives, forcing the framework fallback paths.
    /// </summary>
    public static void Apply(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var descriptors = services.Where(static d => d.ServiceType == typeof(IDataStoreFactory)).ToList();
        foreach (var descriptor in descriptors)
        {
            services.Remove(descriptor);
            if (descriptor.ImplementationInstance is IDataStoreFactory instance)
            {
                services.AddSingleton<IDataStoreFactory>(new BareDataStoreFactory(instance));
            }
            else if (descriptor.ImplementationFactory is { } factory)
            {
                services.AddSingleton<IDataStoreFactory>(sp =>
                    new BareDataStoreFactory((IDataStoreFactory)factory(sp)));
            }
            else if (descriptor.ImplementationType is { } implType)
            {
                services.TryAddSingleton(implType);
                services.AddSingleton<IDataStoreFactory>(sp =>
                    new BareDataStoreFactory((IDataStoreFactory)sp.GetRequiredService(implType)));
            }
        }
    }

    private sealed class BareDataStoreFactory(IDataStoreFactory inner) : IDataStoreFactory, IDataSourceNodeFactory
    {
        public string Provider => inner.Provider;
        public IReadOnlyCollection<string> Aliases => inner.Aliases;
        public IReadOnlyCollection<string> ReferenceIdentities => inner.ReferenceIdentities;
        public bool IsAutomaticFloor => inner.IsAutomaticFloor;
        public StoreProfile Profile => inner.Profile;
        public NameGrammar Names => ((INamingProvider)inner).Names;

        public void DescribeClaims(IDataClaims claims) => inner.DescribeClaims(claims);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => inner.GetNamingCapability(services);

        public string? ResolveStoreIdentity(IServiceProvider services, string source)
            => inner.ResolveStoreIdentity(services, source);

        public ValueTask<bool> ProveDistinctStores(
            IServiceProvider services, string source, string other, CancellationToken ct = default)
            => inner.ProveDistinctStores(services, source, other, ct);

        public ValueTask<string?> ReadStoreMarker(
            IServiceProvider services, string source, bool create, CancellationToken ct = default)
            => inner.ReadStoreMarker(services, source, create, ct);

        public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
            => inner is IDataSourceNodeFactory nodeFactory
                ? nodeFactory.DeclareSource(services, plan)
                : new DataSourceNodeDescriptor { Profile = new AdapterProfile { Names = Names } };

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new BareDataStore<TEntity, TKey>(inner.Create<TEntity, TKey>(services, binding));
    }

    private sealed class BareDataStore<TEntity, TKey>(IDataStore<TEntity, TKey> inner)
        : IDataStore<TEntity, TKey>, IDataTargetLifecycle
        where TEntity : class
        where TKey : notnull
    {
        public DataLifecycleSteps? BindingLifecycle => (inner as IDataTargetLifecycle)?.BindingLifecycle;

        public DataLifecycleSteps? VariantLifecycle(ContainerName container)
            => (inner as IDataTargetLifecycle)?.VariantLifecycle(container);

        public bool ProvisionConsent => (inner as IDataTargetLifecycle)?.ProvisionConsent ?? false;
        public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => inner.Read(key, container, ct);

        public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
            => inner.Write(key, record, container, ct);

        public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => inner.Remove(key, container, ct);

        public IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container, CancellationToken ct)
            => inner.Scan(request, container, ct);

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
            => inner.Clear(container, ct);
    }
}
