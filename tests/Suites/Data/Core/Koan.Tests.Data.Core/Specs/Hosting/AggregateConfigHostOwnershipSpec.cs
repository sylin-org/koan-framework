using System.Collections.Concurrent;
using Koan.Core;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Koan.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Hosting;

[Collection(nameof(AggregateConfigHostOwnershipSpec))]
[CollectionDefinition(nameof(AggregateConfigHostOwnershipSpec), DisableParallelization = true)]
public sealed class AggregateConfigHostOwnershipSpec
{
    [Fact]
    public async Task Sequential_hosts_resolve_their_own_aggregate_config_and_repository_without_reset()
    {
        var firstFactory = new RecordingAdapterFactory();
        AggregateConfig<AggregateOwnershipEntity, string> firstConfig;
        IDataRepository<AggregateOwnershipEntity, string> firstRepository;

        await using (var first = await StartHost(firstFactory))
        {
            firstConfig = AggregateConfigs.Get<AggregateOwnershipEntity, string>(first.Services);
            firstRepository = firstConfig.Repository;

            firstFactory.CreateCalls.Should().Be(1);
            firstFactory.LastServices!.GetRequiredService<IDataService>()
                .Should().BeSameAs(first.Services.GetRequiredService<IDataService>());
        }

        var secondFactory = new RecordingAdapterFactory();
        await using var second = await StartHost(secondFactory);

        var secondConfig = AggregateConfigs.Get<AggregateOwnershipEntity, string>(second.Services);
        var secondRepository = secondConfig.Repository;

        secondConfig.Should().NotBeSameAs(firstConfig);
        secondRepository.Should().NotBeSameAs(firstRepository);
        secondFactory.CreateCalls.Should().Be(1);
        secondFactory.LastServices!.GetRequiredService<IDataService>()
            .Should().BeSameAs(second.Services.GetRequiredService<IDataService>());
    }

    [Fact]
    public async Task Parallel_hosts_keep_aggregate_configs_and_repositories_isolated()
    {
        var firstFactory = new RecordingAdapterFactory();
        var secondFactory = new RecordingAdapterFactory();
        await using var first = await StartHost(firstFactory);
        await using var second = await StartHost(secondFactory);

        var firstResolution = Task.Run(() =>
        {
            var config = AggregateConfigs.Get<AggregateOwnershipEntity, string>(first.Services);
            return (Config: config, Repository: config.Repository);
        });
        var secondResolution = Task.Run(() =>
        {
            var config = AggregateConfigs.Get<AggregateOwnershipEntity, string>(second.Services);
            return (Config: config, Repository: config.Repository);
        });

        var resolutions = await Task.WhenAll(firstResolution, secondResolution);

        resolutions[0].Config.Should().NotBeSameAs(resolutions[1].Config);
        resolutions[0].Repository.Should().NotBeSameAs(resolutions[1].Repository);
        firstFactory.CreateCalls.Should().Be(1);
        secondFactory.CreateCalls.Should().Be(1);
        firstFactory.LastServices!.GetRequiredService<IDataService>()
            .Should().BeSameAs(first.Services.GetRequiredService<IDataService>());
        secondFactory.LastServices!.GetRequiredService<IDataService>()
            .Should().BeSameAs(second.Services.GetRequiredService<IDataService>());
    }

    [Fact]
    public async Task One_host_memoizes_its_aggregate_config_and_repository()
    {
        var factory = new RecordingAdapterFactory();
        await using var host = await StartHost(factory);

        var first = AggregateConfigs.Get<AggregateOwnershipEntity, string>(host.Services);
        var second = AggregateConfigs.Get<AggregateOwnershipEntity, string>(host.Services);

        second.Should().BeSameAs(first);
        second.Repository.Should().BeSameAs(first.Repository);
        factory.CreateCalls.Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_first_use_publishes_one_repository_and_failed_creation_is_retryable()
    {
        var factory = new RecordingAdapterFactory { Delay = TimeSpan.FromMilliseconds(40) };
        await using var host = await StartHost(factory);
        var data = host.Services.GetRequiredService<IDataService>();

        var repositories = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(() =>
            data.GetRepository<AggregateOwnershipEntity, string>())));

        foreach (var repository in repositories) repository.Should().BeSameAs(repositories[0]);
        factory.CreateCalls.Should().Be(1);

        var retryFactory = new RecordingAdapterFactory { FailNextCreate = true };
        await using var retryHost = await StartHost(retryFactory);
        var retryData = retryHost.Services.GetRequiredService<IDataService>();
        FluentActions.Invoking(() => retryData.GetRepository<AggregateOwnershipEntity, string>())
            .Should().Throw<InvalidOperationException>().WithMessage("*injected creation failure*");
        retryData.GetRepository<AggregateOwnershipEntity, string>().Should().NotBeNull();
        retryFactory.CreateCalls.Should().Be(2);
    }

    [Fact]
    public async Task Repository_capacity_evicts_the_least_recently_used_route()
    {
        var factory = new RecordingAdapterFactory();
        await using var host = await StartHost(factory, repositoryEntries: 1);
        var data = host.Services.GetRequiredService<IDataService>();

        // Counted per Entity: a background worker of the host (the outbox) also takes a repository and shares the bound.
        data.GetRepository<AggregateOwnershipEntity, string>().Should().NotBeNull();
        data.GetRepository<SecondAggregateOwnershipEntity, string>().Should().NotBeNull();
        data.GetRepository<AggregateOwnershipEntity, string>().Should().NotBeNull();

        factory.CreateCallsOf<AggregateOwnershipEntity>().Should().Be(2,
            "the first route was evicted to admit the second and is created again");
        factory.CreateCallsOf<SecondAggregateOwnershipEntity>().Should().Be(1);
    }

    [Fact]
    public async Task Diagnostics_report_the_configs_observed_by_the_current_host()
    {
        var factory = new RecordingAdapterFactory();
        await using var host = await StartHost(factory);
        var diagnostics = host.Services.GetRequiredService<IDataDiagnostics>();

        // Only this entity's rows are this spec's: whatever else the process's Entity statics touched through this host
        // while it was the ambient one is not.
        diagnostics.GetEntityConfigsSnapshot().Should().NotContain(info =>
            info.EntityType == typeof(AggregateOwnershipEntity).FullName);

        _ = AggregateConfigs.Get<AggregateOwnershipEntity, string>(host.Services);

        diagnostics.GetEntityConfigsSnapshot().Should().ContainSingle(info =>
            info.EntityType == typeof(AggregateOwnershipEntity).FullName
            && info.KeyType == typeof(string).FullName
            && info.Provider == RecordingAdapterFactory.ProviderId
            && info.IdProperty == nameof(AggregateOwnershipEntity.Id));

        diagnostics.GetAdapterParticipationsSnapshot().Should().NotContain(
            info => info.Provider == RecordingAdapterFactory.ProviderId,
            "describing aggregate configuration must not activate a backing adapter");

        _ = AggregateConfigs.Get<AggregateOwnershipEntity, string>(host.Services).Repository;

        diagnostics.GetAdapterParticipationsSnapshot().Should().ContainSingle(info =>
            info.Provider == RecordingAdapterFactory.ProviderId
            && info.Source == "Default");
    }

    private static Task<IntegrationHost> StartHost(
        RecordingAdapterFactory factory,
        int? repositoryEntries = null)
        => KoanIntegrationHost.Configure()
            // A cache this small holds what its spec names: a default route that holds would fill it with the tables it makes at start (ARCH-0142),
            // and background workers/probes (Jobs/Embedding/TtlPurge/StartupProbe) must not claim the capacity slot before the spec resolves its entities.
            .WithSetting("Koan:Data:Sources:Default:Adapter", repositoryEntries is null ? null : RecordingAdapterFactory.ProviderId)
            .WithSetting("Koan:Data:AI:EmbeddingWorker:Enabled", "false")
            .WithSetting("Koan:Data:TtlPurge:Enabled", "false")
            .WithSetting("Koan:Health:Aggregator:Enabled", "false")
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.Configure<Koan.Jobs.JobsOptions>(options => options.EnableWorker = false);
                services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory>(factory);
                if (repositoryEntries is not null)
                    services.Configure<DataRuntimeOptions>(options =>
                        options.RepositoryEntries = repositoryEntries.Value);
            })
            .Start();

    [DataAdapter(RecordingAdapterFactory.ProviderId)]
    private sealed class AggregateOwnershipEntity : Koan.Data.Core.Model.Entity;

    [DataAdapter(RecordingAdapterFactory.ProviderId)]
    private sealed class SecondAggregateOwnershipEntity : Koan.Data.Core.Model.Entity;

    private sealed class RecordingAdapterFactory : IDataStoreFactory
    {
        public const string ProviderId = "aggregate-owner";

        private readonly NonIsolatingFakeAdapterFactory _inner = new();
        private IServiceProvider? _lastServices;
        private int _createCalls;
        private readonly ConcurrentDictionary<Type, int> _createCallsByEntity = new();

        public string Provider => ProviderId;

        public int CreateCalls => Volatile.Read(ref _createCalls);

        public int CreateCallsOf<TEntity>() => _createCallsByEntity.GetValueOrDefault(typeof(TEntity));

        public IServiceProvider? LastServices => Volatile.Read(ref _lastServices);

        public TimeSpan Delay { get; init; }

        public bool FailNextCreate { get; set; }

        public Koan.Data.Abstractions.Stores.StoreProfile Profile => _inner.Profile;

        public Koan.Data.Abstractions.Stores.IDataStore<TEntity, TKey> Create<TEntity, TKey>(
            IServiceProvider services,
            Koan.Data.Abstractions.Stores.IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            Volatile.Write(ref _lastServices, services);
            Interlocked.Increment(ref _createCalls);
            _createCallsByEntity.AddOrUpdate(typeof(TEntity), 1, static (_, count) => count + 1);
            if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
            if (FailNextCreate)
            {
                FailNextCreate = false;
                throw new InvalidOperationException("injected creation failure");
            }
            return _inner.Create<TEntity, TKey>(services, binding);
        }

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => _inner.GetNamingCapability(services);
    }
}
