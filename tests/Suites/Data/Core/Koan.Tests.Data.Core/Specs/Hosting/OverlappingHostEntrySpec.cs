using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Abstractions.Stores;
using Koan.Testing.Integration;
using Koan.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Hosting;

/// <summary>
/// One process serves one host unless a flow says otherwise: hosts that overlap each enter their own, and an Entity static
/// then runs that host's Lifecycle hooks and no other's, in parallel flows.
/// </summary>
[Collection(nameof(AggregateConfigHostOwnershipSpec))]
public sealed class OverlappingHostEntrySpec
{
    [Fact]
    public async Task Each_flow_runs_the_hooks_of_the_host_it_entered()
    {
        var firstSeen = new List<string>();
        var secondSeen = new List<string>();
        await using var first = await StartHost(firstSeen);
        await using var second = await StartHost(secondSeen);

        await Task.WhenAll(Run(first, "first"), Run(second, "second"));

        firstSeen.Should().Equal("first");
        secondSeen.Should().Equal("second");

        static Task Run(IntegrationHost host, string id) => Task.Run(async () =>
        {
            using var entered = host.Enter();
            await new OverlapNote { Id = id }.Save();
        });
    }

    private static Task<IntegrationHost> StartHost(List<string> seen) =>
        KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddKoan(() => OverlapNote.Lifecycle.BeforeUpsert(context =>
                {
                    lock (seen) seen.Add(context.Current.Id);
                    return context.Proceed();
                }));
                services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory>(new OverlapAdapterFactory());
            })
            .Start();

    [DataAdapter(OverlapAdapterFactory.ProviderId)]
    private sealed class OverlapNote : Entity;

    private sealed class OverlapAdapterFactory : IDataStoreFactory
    {
        public const string ProviderId = "overlap-owner";
        private readonly NonIsolatingFakeAdapterFactory _inner = new();
        public string Provider => ProviderId;
        public Koan.Data.Abstractions.Stores.StoreProfile Profile => _inner.Profile;
        public Koan.Data.Abstractions.Stores.IDataStore<TEntity, TKey> Create<TEntity, TKey>(
            IServiceProvider services,
            Koan.Data.Abstractions.Stores.IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull => _inner.Create<TEntity, TKey>(services, binding);
        public Koan.Data.Abstractions.Naming.StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => _inner.GetNamingCapability(services);
    }
}
