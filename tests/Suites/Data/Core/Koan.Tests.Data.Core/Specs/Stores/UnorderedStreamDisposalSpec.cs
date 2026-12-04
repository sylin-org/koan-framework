using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Stores;

/// <summary>RS8 / D5: stopping a consumer after one row stops the primitive Scan and disposes it.</summary>
public sealed class UnorderedStreamDisposalSpec
{
    [Fact]
    public async Task Stopping_after_first_row_does_not_pull_again_and_disposes_scan()
    {
        var store = new ScanStore();
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Data:Sources:Default:Adapter", ScanFactory.ProviderKey)
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IDataStoreFactory>(new ScanFactory(store));
            })
            .Start(TestContext.Current.CancellationToken);
        using var scope = host.Enter();

        var seen = new List<ScanRow>();
        await foreach (var row in Data<ScanRow, string>.UnorderedStream(
                           QueryDefinition.All, TestContext.Current.CancellationToken))
        {
            seen.Add(row);
            break;
        }

        seen.Select(row => row.Id).Should().Equal("first");
        store.MoveNextCalls.Should().Be(1);
        store.Disposed.Should().BeTrue();
    }

    private sealed class ScanRow : Entity;

    private sealed class ScanFactory(ScanStore store) : IDataStoreFactory
    {
        public const string ProviderKey = "scan-disposal-spec";
        public string Provider => ProviderKey;
        public StoreProfile Profile { get; } = new(singleWriterProcess: true);
        public string ProviderId => ProviderKey;
        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => (IDataStore<TEntity, TKey>)(object)store;
    }

    private sealed class ScanStore : IDataStore<ScanRow, string>
    {
        public int MoveNextCalls { get; private set; }
        public bool Disposed { get; private set; }

        public Task<StoredRecord<ScanRow>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct)
            => Task.FromResult<StoredRecord<ScanRow>?>(null);
        public Task Write(RecordKey<string> key, StoredRecord<ScanRow> record, ContainerName container, CancellationToken ct)
            => Task.CompletedTask;
        public Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(false);
        public Task<long?> Clear(ContainerName container, CancellationToken ct) => Task.FromResult<long?>(0);

        public async IAsyncEnumerable<StoredRecord<ScanRow>> Scan(
            ScanRequest request,
            ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            ct.ThrowIfCancellationRequested();
            try
            {
                MoveNextCalls++;
                yield return new StoredRecord<ScanRow>(new ScanRow { Id = "first" });
                MoveNextCalls++;
                yield return new StoredRecord<ScanRow>(new ScanRow { Id = "second" });
            }
            finally
            {
                Disposed = true;
            }
        }
    }
}
