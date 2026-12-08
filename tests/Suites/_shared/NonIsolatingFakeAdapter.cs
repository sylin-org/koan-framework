using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;

namespace Koan.Tests.Shared;

/// <summary>
/// A deliberately <b>non-isolating</b> data adapter for the fail-closed safety-net proofs (ARCH-0099 §1 / ARCH-0101 §8 /
/// DATA-0106 §4). It is a working in-memory store that declares <c>Query.Linq</c> + <c>Query.Filter(Full)</c> and
/// <b>does not satisfy RowScoped isolation</b> - so a managed-scoped (tenant / soft-delete / classification) entity
/// routed to it fails closed at <c>EntityInterceptorPipeline.InspectScopeAdapter</c> with the canonical "does not
/// announce" diagnostic, and a Production boot of a leaky entity onto it is refused by the data-axis pre-flight.
///
/// <para><b>Why a fake.</b> Before the ARCH-0103 fleet mandate the JSON adapter was the Docker-free "non-isolating"
/// example; once every real KV adapter realizes the Shared contract (JSON included), no real adapter is non-isolating, so
/// the safety-net tests need a fixture that is non-conformant <i>by construction</i>. It is registered explicitly by the
/// runtime fixtures (never auto-discovered) and is inert unless a source names provider <c>"fake-noniso"</c>.</para>
/// </summary>
[ProviderPriority(int.MinValue)]   // never the default/fallback election - only chosen when a source names "fake-noniso"
public sealed class NonIsolatingFakeAdapterFactory : IDataStoreFactory
{
    public const string ProviderId = "fake-noniso";

    public string Provider => ProviderId;

    public StoreProfile Profile { get; } = new();

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => new NonIsolatingFakeStore<TEntity, TKey>();

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
        => new()
        {
            Style = StorageNamingStyle.EntityType,
            PartitionSeparator = '#',
            Partition = PartitionTokenPolicy.Default,
        };
}

/// <summary>The non-isolating store - a plain in-memory dictionary that supports Full filtering but NOT RowScoped.</summary>
internal sealed class NonIsolatingFakeStore<TEntity, TKey> : IDataStore<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, StoredRecord<TEntity>>> _byContainer =
        new(StringComparer.Ordinal);

    private ConcurrentDictionary<string, StoredRecord<TEntity>> Container(ContainerName container) =>
        _byContainer.GetOrAdd(container.Value, static _ => new(StringComparer.Ordinal));

    public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
        => Task.FromResult(Container(container).TryGetValue(key.Text, out var record) ? record : null);

    public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        Container(container)[key.Text] = record;
        return Task.CompletedTask;
    }

    public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
        => Task.FromResult(Container(container).TryRemove(key.Text, out _));

    public Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        var target = Container(container);
        var count = target.Count;
        target.Clear();
        return Task.FromResult<long?>(count);
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var record in Container(container).Values)
        {
            ct.ThrowIfCancellationRequested();
            yield return record;
            await Task.Yield();
        }
    }
}
