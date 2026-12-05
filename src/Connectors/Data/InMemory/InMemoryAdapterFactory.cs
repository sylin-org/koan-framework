using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.InMemory.Infrastructure;
using Koan.Data.Connector.InMemory.Runtime;
using Koan.Data.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.InMemory;

/// <summary>Creates explicitly ephemeral, host-owned Entity stores.</summary>
[ProviderPriority(Constants.Provider.Priority)]
public sealed class InMemoryAdapterFactory : IDataStoreFactory, IDataAdapterSetup, IDataSourceNodeFactory
{
    public string Provider => Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => [Constants.Provider.Alias];
    public IReadOnlyCollection<string> ReferenceIdentities => [Constants.Provider.ReferenceIdentity];

    public StoreProfile Profile { get; } = new(singleWriterProcess: true, memoryResident: true);

    public void DescribeClaims(IDataClaims claims)
    {
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        claims.Capability(DataCapabilityIds.QueryFastCount);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
        claims.Capability(DataCapabilityIds.WriteBulkRead);
        claims.Capability(DataCapabilityIds.WriteBulkUpsert);
        claims.Capability(DataCapabilityIds.WriteBulkDelete);
        claims.Capability(DataCapabilityIds.WriteFastRemove);
        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    public DataAdapterSetupDescriptor DescribeSetup() => new("In-memory", []);

    public Task<DataProviderProbeResult> Probe(
        IServiceProvider services,
        DataProviderProbeContext candidate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DataProviderProbeResult.Ready(
            "The in-memory provider is ready for this host lifetime."));
    }

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(binding);
        var resolved = ResolveSource(binding.Source);
        if (services.GetRequiredService<IDataMappingPlans>().Find<TEntity>(resolved) is not null)
            throw new NotSupportedException(
                $"InMemory does not expose a physical compatibility-mapping surface for '{typeof(TEntity).Name}'. " +
                "Remove Map<T>(...) or select an adapter with provider-owned physical storage.");

        var definition = services.GetRequiredService<DataSourceRegistry>().GetSource(resolved);
        if (definition?.StorageLifecycle == StorageLifecycle.External)
            throw new NotSupportedException(
                $"InMemory cannot open source '{resolved}' as External because no provider-owned storage exists. " +
                "Use StorageLifecycle=Managed or select an adapter that can open external storage.");

        return new InMemoryStore<TEntity, TKey>(
            services.GetRequiredService<InMemoryState>(),
            resolved);
    }

    /// <summary>One host-owned store per source name, exactly as <see cref="InMemoryState"/> keys it.</summary>
    public string? ResolveStoreIdentity(IServiceProvider services, string source)
        => DataSourceRegistry.IdentityOf(
            "inmemory\n" + ResolveSource(source));

    /// <summary>
    /// The source's store marker (DATA-0148), held beside its stores for the host's lifetime. A ReadOnly source reads it
    /// and never creates it.
    /// </summary>
    public ValueTask<string?> ReadStoreMarker(
        IServiceProvider services,
        string source,
        bool create,
        CancellationToken ct = default)
    {
        var resolved = ResolveSource(source);
        var definition = services.GetRequiredService<DataSourceRegistry>().GetSource(resolved);
        var allowed = create && (definition?.Access ?? DataSourceAccess.ReadWrite) == DataSourceAccess.ReadWrite &&
                      (definition?.StorageLifecycle ?? StorageLifecycle.Managed) == StorageLifecycle.Managed;
        return ValueTask.FromResult(services.GetRequiredService<InMemoryState>().Marker(resolved, allowed));
    }

    /// <summary>Each source name keys its own host-owned store, so two different identities are two stores.</summary>
    public ValueTask<bool> ProveDistinctStores(
        IServiceProvider services,
        string source,
        string other,
        CancellationToken ct = default) => ValueTask.FromResult(true);

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        DataLifecycleSteps? lifecycle = plan.StorageLifecycle == StorageLifecycle.External
            ? new DataLifecycleSteps(Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                $"InMemory cannot open source '{plan.Source}' as External because no provider-owned storage exists.",
                "Use StorageLifecycle=Managed or select an adapter that can open external storage.",
                untilChanged: true,
                error: () => new NotSupportedException(
                    $"InMemory cannot open source '{plan.Source}' as External because no provider-owned storage exists. " +
                    "Use StorageLifecycle=Managed or select an adapter that can open external storage."))))
            : null;

        return new DataSourceNodeDescriptor
        {
            Route = null,
            Owner = null,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names
            },
            Lifecycle = lifecycle
        };
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        PartitionSeparator = '#',
        Partition = PartitionTokenPolicy.Default
    };

    private static string ResolveSource(string? source)
        => string.IsNullOrWhiteSpace(source) ? Constants.Provider.DefaultSource : source;
}
