using Koan.Cache.Abstractions.Policies;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// NK-040: a mass delete invalidates the entity's cached entries. Every entry an entity cache writes carries one
/// entity tag, and DeleteAll, RemoveAll and row-changing instructions flush it, so a deleted row is never served
/// from the cache afterwards.
/// </summary>
public sealed class EntityCacheMassDeleteSpec
{
    public static TheoryData<string> MassDeletes => ["DeleteAll", "RemoveAll.Safe", "RemoveAll.Optimized", "RemoveAll.Fast", "Clear"];

    [Theory]
    [MemberData(nameof(MassDeletes))]
    public async Task A_mass_delete_stops_serving_cached_rows(string verb)
    {
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan()).Start(TestContext.Current.CancellationToken);
        using var appScope = AppHost.PushScope(host.Services);
        using var route = EntityContext.With(adapter: "inmemory", partition: Guid.NewGuid().ToString("N"));

        var first = await new CachedNote { Title = "first" }.Save();
        var second = await new CachedNote { Title = "second" }.Save();
        (await CachedNote.Get(first.Id)).Should().NotBeNull();
        (await CachedNote.Get(second.Id)).Should().NotBeNull();

        switch (verb)
        {
            case "DeleteAll": await Data<CachedNote, string>.DeleteAll(); break;
            case "RemoveAll.Safe": await Data<CachedNote, string>.RemoveAll(RemoveStrategy.Safe); break;
            case "RemoveAll.Optimized": await Data<CachedNote, string>.RemoveAll(RemoveStrategy.Optimized); break;
            case "RemoveAll.Fast": await Data<CachedNote, string>.RemoveAll(RemoveStrategy.Fast); break;
            case "Clear": await Data<CachedNote, string>.Execute<int>(new Instruction(DataInstructions.Clear)); break;
        }

        using (EntityContext.NoCache()) (await CachedNote.Get(first.Id)).Should().BeNull("the store no longer holds the row");
        (await CachedNote.Get(first.Id)).Should().BeNull($"{verb} must invalidate the cached entry");
        (await CachedNote.Get(second.Id)).Should().BeNull($"{verb} must invalidate every cached entry of the entity");
    }

    [Fact]
    public async Task A_partial_failure_in_bulk_delete_invalidates_touched_cached_rows()
    {
        var store = new FailingBulkStore();
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IDataStoreFactory>(new FailingBulkFactory(store));
            }).Start(TestContext.Current.CancellationToken);
        using var appScope = AppHost.PushScope(host.Services);
        using var route = EntityContext.With(adapter: FailingBulkFactory.ProviderKey, partition: Guid.NewGuid().ToString("N"));

        var note = await new BulkCachedNote { Title = "cached" }.Save();
        (await BulkCachedNote.Get(note.Id)).Should().NotBeNull();
        store.ReadCount.Should().Be(0, "Save seeded the cache");

        store.ThrowOnBulkRemove = true;
        await FluentActions.Awaiting(() => Data<BulkCachedNote, string>.DeleteMany([note.Id]))
            .Should().ThrowAsync<InvalidOperationException>();

        (await BulkCachedNote.Get(note.Id)).Should().NotBeNull();
        store.ReadCount.Should().Be(1, "a failed bulk delete must invalidate the touched cache key so the next Get hits the store");
    }

    [Cacheable]
    public sealed class BulkCachedNote : Entity
    {
        public string Title { get; set; } = "";
    }

    private sealed class FailingBulkFactory(FailingBulkStore store) : IDataStoreFactory
    {
        public const string ProviderKey = "cache-failing-bulk";
        public string Provider => ProviderKey;
        public StoreProfile Profile { get; } = new(singleWriterProcess: true);
        public string ProviderId => ProviderKey;
        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => (IDataStore<TEntity, TKey>)(object)store;
    }

    private sealed class FailingBulkStore : IDataStore<BulkCachedNote, string>, IBulkRemove<string>
    {
        private readonly Dictionary<string, StoredRecord<BulkCachedNote>> _rows = new(StringComparer.Ordinal);
        public int ReadCount { get; private set; }
        public bool ThrowOnBulkRemove { get; set; }
        public int? MaxItems => null;

        public Task<StoredRecord<BulkCachedNote>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct)
        {
            ReadCount++;
            return Task.FromResult(_rows.GetValueOrDefault(key.Text));
        }

        public Task Write(RecordKey<string> key, StoredRecord<BulkCachedNote> record, ContainerName container, CancellationToken ct)
        {
            _rows[key.Text] = record;
            return Task.CompletedTask;
        }

        public Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(_rows.Remove(key.Text));

        public Task<int> RemoveMany(IReadOnlyList<RecordKey<string>> keys, ContainerName container, CancellationToken ct)
            => ThrowOnBulkRemove
                ? throw new InvalidOperationException("simulated mid-bulk failure")
                : Task.FromResult(keys.Count(k => _rows.Remove(k.Text)));

        public async IAsyncEnumerable<StoredRecord<BulkCachedNote>> Scan(ScanRequest request, ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var r in _rows.Values) yield return r;
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
        {
            var count = (long)_rows.Count;
            _rows.Clear();
            return Task.FromResult<long?>(count);
        }
    }
}

[Cacheable]
public sealed class CachedNote : Entity
{
    public string Title { get; set; } = "";
}
