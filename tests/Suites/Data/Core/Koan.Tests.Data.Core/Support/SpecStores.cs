using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Stores;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Support;

/// <summary>
/// The surviving store path for a pipeline spec: a real <c>AddKoan()</c> host, the Entity's source binding, and a
/// <see cref="PrimitivePath{TEntity, TKey}"/> over the spec's own store fake.
/// </summary>
internal static class SpecStores
{
    public static Task<IntegrationHost> Host(
        CancellationToken ct,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        var builder = KoanIntegrationHost.Configure();
        if (settings is not null) builder = builder.WithSettings(settings);
        return builder.ConfigureServices(collection =>
        {
            services?.Invoke(collection);
            collection.AddKoan();
        }).Start(ct);
    }

    public static SourceBinding Binding<TEntity>(this IntegrationHost host)
        => host.Services.GetRequiredService<SourceBindings>().For(typeof(TEntity));

    public static PrimitivePath<TEntity, TKey> Path<TEntity, TKey>(
        this IntegrationHost host,
        IDataStore<TEntity, TKey> store,
        StoreProfile? profile = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => new(host.Binding<TEntity>(), store, profile ?? new StoreProfile());
}

/// <summary>
/// A primitive store over one in-process container that counts each primitive it serves. Its readiness is the binding
/// node's Validate step (data §8): <see cref="ReadinessCalls"/> counts it, <see cref="Ready"/> can hold it, and a target
/// that is not <see cref="Present"/> asks the framework to provision it.
/// </summary>
internal class SpecStore<TEntity, TKey> : IDataStore<TEntity, TKey>, IDataTargetLifecycle
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private int _readinessCalls;
    private int _provisionCalls;

    public Dictionary<string, StoredRecord<TEntity>> Records { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs inside the binding node's Validate step, before the target is reported present.</summary>
    public Func<CancellationToken, Task>? Ready { get; init; }

    /// <summary>Whether the binding's target exists; a missing one is provisioned when the source may provision it.</summary>
    public bool Present { get; set; } = true;

    public int ReadinessCalls => Volatile.Read(ref _readinessCalls);
    public int ProvisionCalls => Volatile.Read(ref _provisionCalls);
    public int ReadCalls { get; private set; }
    public int WriteCalls { get; private set; }
    public int RemoveCalls { get; private set; }
    public int ScanCalls { get; private set; }
    public int ClearCalls { get; private set; }

    public DataLifecycleSteps? BindingLifecycle => new(
        Validate: async (_, ct) =>
        {
            Interlocked.Increment(ref _readinessCalls);
            if (Ready is not null) await Ready(ct);
            return Present ? DataTargetValidation.Present : DataTargetValidation.Missing("The spec store's target is missing.");
        },
        Provision: (_, _) =>
        {
            Interlocked.Increment(ref _provisionCalls);
            Present = true;
            return ValueTask.FromResult(StepVerdict.Fine);
        });

    public SpecStore<TEntity, TKey> Seed(params TEntity[] entities)
    {
        foreach (var entity in entities)
            Records[EntityDescriptor.FormatKey(entity.Id)!] = new StoredRecord<TEntity>(entity);
        return this;
    }

    public virtual Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        ReadCalls++;
        return Task.FromResult(Records.GetValueOrDefault(key.Text));
    }

    public virtual Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        WriteCalls++;
        Records[key.Text] = record;
        return Task.CompletedTask;
    }

    public virtual Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        RemoveCalls++;
        return Task.FromResult(Records.Remove(key.Text));
    }

    public virtual async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ScanCalls++;
        await Task.CompletedTask;
        foreach (var record in Records.Values.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            yield return record;
        }
    }

    public virtual Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        ClearCalls++;
        long count = Records.Count;
        Records.Clear();
        return Task.FromResult<long?>(count);
    }
}
