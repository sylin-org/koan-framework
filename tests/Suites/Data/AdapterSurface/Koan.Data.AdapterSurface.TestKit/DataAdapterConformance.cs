using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
using Koan.Testing;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Data's single conformance class (data §9, ARCH-0151). Derives core's <see cref="AdapterConformance"/> and holds every
/// mandate spec, AODB isolation spec, and capability spec as test methods. Every record store's test project derives
/// this class once and supplies only its backend fixture hooks: no capability flags, no separate base classes, and no
/// skips for missing capabilities.
/// </summary>
public abstract partial class DataAdapterConformance<TFixture> : AdapterConformance
    where TFixture : KoanContainerFixture
{
    private const string DefaultSourceNodeId = "data:default";

    protected TFixture Fixture { get; }
    protected ITestOutputHelper Output { get; }

    protected DataAdapterConformance(TFixture fixture, ITestOutputHelper output)
    {
        Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
        Output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <inheritdoc />
    protected sealed override string Node => DefaultSourceNodeId;

    /// <summary>
    /// Follows <c>data:default</c> to the elected physical source node (<c>data:&lt;adapter&gt;:Default:&lt;hash&gt;</c>)
    /// so core's <see cref="AdapterConformance.ProbeContract"/>, <see cref="AdapterConformance.SecretRedaction"/>, and
    /// <see cref="AdapterConformance.HostClock"/> inspect the live adapter source node.
    /// </summary>
    protected override AdapterNode? ResolveNode(AdapterGraph graph)
    {
        if (!graph.TryGetNode(DefaultSourceNodeId, out var anchor)) return null;
        foreach (var dep in anchor.Declaration.Dependencies)
        {
            if (dep.NodeId is { } id && graph.TryGetNode(id, out var physical)) return physical;
        }
        return anchor;
    }

    /// <summary>
    /// Adapter-specific configuration mapping <see cref="SourceA"/> and <see cref="SourceB"/> to distinct physical
    /// stores on the fixture's backend (same engine, different database/file/keyspace/index). Keys are under
    /// <c>Koan:Data:Sources:{conformance_a|conformance_b}:*</c>.
    /// </summary>
    protected abstract IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings();

    /// <summary>
    /// Points the adapter under test at <paramref name="port"/> on loopback with <paramref name="credential"/> for core
    /// probe, secret-redaction, host-clock, and failure-classification specs. File or memory stores without a network
    /// endpoint configure an isolated location from <see cref="KoanContainerFixture.SettingsForBoot"/>.
    /// </summary>
    protected abstract void Point(KoanIntegrationHost.Builder host, int port, string credential);

    /// <summary>
    /// Points the adapter at an unreachable target for <see cref="AdapterConformance.ProbeContract"/>,
    /// <see cref="AdapterConformance.SecretRedaction"/>, and <see cref="FailureClassification_classifies_conflicts_and_unreachable_store"/>.
    /// Defaults to <see cref="Point"/> for network stores; local-path stores override this to configure an inaccessible path.
    /// </summary>
    protected virtual void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <summary>
    /// Drops a legacy global unique index reported during migration when <see cref="IIndexStore"/> is tested on stores
    /// that enforce unique constraints. Default is a no-op for stores without native unique indexes.
    /// </summary>
    protected virtual Task DropReportedIndex(IReadOnlyDictionary<string, object?> report) => Task.CompletedTask;

    /// <inheritdoc />
    protected sealed override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <inheritdoc />
    protected sealed override void ConfigureUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => PointUnreachable(host, port, credential);

    /// <summary>Fail when fixture setup did not produce a usable backing store.</summary>
    protected void RequireBackingStore()
    {
        if (!Fixture.IsAvailable)
        {
            throw new InvalidOperationException(
                Fixture.Reason ?? $"{Fixture.Engine} backing store unavailable. Ensure fixture setup completed successfully.");
        }
    }

    /// <summary>A fresh, unique partition name for this spec (engine-prefixed, GUID v7) for data isolation.</summary>
    protected string NewPartition(string? label = null)
    {
        var suffix = label is null ? string.Empty : $"-{label}";
        return $"{Fixture.Engine}-{Guid.CreateVersion7():n}{suffix}";
    }

    /// <summary>Lease a partition as the ambient scope so the static <c>Entity&lt;T&gt;</c> API targets it.</summary>
    protected static IDisposable Lease(string partition) => EntityContext.Partition(partition);

    /// <summary>
    /// Returns the fixture's shared default <see cref="IntegrationHost"/> without booting a fresh host.
    /// Callers must push <see cref="IntegrationHost.Enter"/> synchronously inside their own async frame
    /// so <see cref="AppHost.Current"/> flows into every awaited data call.
    /// </summary>
    protected Task<IntegrationHost> SharedHost()
        => Fixture.GetOrStartDefaultHost(TestContext.Current.CancellationToken);

    /// <summary>Boots a real Koan host over the fixture's settings.</summary>
    protected Task<BoundHost> Boot() => BootCore(Fixture.SettingsForBoot(), null, null);

    /// <summary>Boots a real Koan host running <paramref name="declare"/> inside <c>AddKoan(...)</c> composition.</summary>
    protected Task<BoundHost> Boot(Action declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootCore(Fixture.SettingsForBoot(), declare, null);
    }

    /// <summary>Boots a real Koan host and applies <paramref name="configure"/> after <c>AddKoan()</c>.</summary>
    protected Task<BoundHost> Boot(Action<IServiceCollection>? configure)
        => BootCore(Fixture.SettingsForBoot(), null, configure);

    /// <summary>Boots a real Koan host whose composition runs <paramref name="declare"/> via the typed builder.</summary>
    protected Task<BoundHost> Boot(Action<KoanApplicationBuilder> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootTyped(Fixture.SettingsForBoot(), declare, null);
    }

    /// <summary>Boots with both composition-owned declarations and post-composition services.</summary>
    protected Task<BoundHost> Boot(Action declare, Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(declare);
        ArgumentNullException.ThrowIfNull(configure);
        return BootCore(Fixture.SettingsForBoot(), declare, configure);
    }

    /// <summary>Boots with extra settings merged over the fixture's settings (later keys win).</summary>
    protected Task<BoundHost> Boot(
        IEnumerable<KeyValuePair<string, string?>> extraSettings,
        Action<IServiceCollection>? configure = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in Fixture.SettingsForBoot()) settings[kv.Key] = kv.Value;
        foreach (var kv in extraSettings) settings[kv.Key] = kv.Value;

        return BootCore(settings, null, configure);
    }

    private async Task<BoundHost> BootTyped(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action<KoanApplicationBuilder> declare,
        Action<IServiceCollection>? configure)
    {
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        return new BoundHost(host);
    }

    private async Task<BoundHost> BootCore(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action? declare,
        Action<IServiceCollection>? configure)
    {
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                if (declare is null) services.AddKoan();
                else services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        return new BoundHost(host);
    }

    /// <summary>
    /// Resolves bound capabilities for <typeparamref name="TEntity"/> from the repository resolved by
    /// <see cref="IDataService"/> in <paramref name="services"/>.
    /// </summary>
    protected static DataCapabilities ResolveCapabilities<TEntity, TKey>(IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var repo = services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();
        return DataCapabilities.For(repo, repo.GetType().Name);
    }

    /// <summary>
    /// Wraps every registered <see cref="IDataStoreFactory"/> in <paramref name="services"/> so created stores expose
    /// ONLY the five <see cref="IDataStore{TEntity, TKey}"/> primitives, forcing the framework fallback paths.
    /// </summary>
    protected static void HideOptionalStoreCapabilities(IServiceCollection services)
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

    /// <summary>A reflective Koan host whose flow scope isolates <see cref="AppHost.Current"/> per async test.</summary>
    protected sealed class BoundHost : IAsyncDisposable
    {
        private readonly IntegrationHost _host;
        private readonly IDisposable _scope;

        internal BoundHost(IntegrationHost host)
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
