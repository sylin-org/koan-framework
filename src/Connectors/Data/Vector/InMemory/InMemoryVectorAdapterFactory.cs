using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.InMemory.Runtime;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.InMemory;

/// <summary>Host-owned factory for the infrastructure-free exact Vector adapter.</summary>
[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
public sealed class InMemoryVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory, IDisposable
{
    private readonly InMemoryVectorOptions _options;
    private readonly InMemoryVectorSpaces _spaces;

    public InMemoryVectorAdapterFactory(IOptions<InMemoryVectorOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _spaces = new InMemoryVectorSpaces(_options);
        StoreProfile = new StoreProfile(
            singleWriterProcess: true,
            memoryResident: true,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint);
        VectorProfile = new VectorProfile(
            maxDimensions: _options.MaxDimensions,
            maxSearchCandidates: _options.MaxPointsPerSpace,
            accuracy: VectorSearchAccuracy.Exact,
            reportsWriteOutcomes: true);
    }

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public bool IsAutomaticFloor => true;

    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        PartitionSeparator = '#',
        Partition = PartitionTokenPolicy.Default
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        return new DataSourceNodeDescriptor
        {
            Route = null,
            Owner = null,
            Profile = new AdapterProfile
            {
                Names = ((INamingProvider)this).Names
            }
        };
    }

    public IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Dimensions > _options.MaxDimensions)
            throw new InvalidOperationException(
                $"Vector space '{plan.Name}' declares {plan.Dimensions} dimensions; InMemory is bounded to {_options.MaxDimensions}. " +
                "Reduce Dimensions or increase Koan:Data:Vector:InMemory:MaxDimensions.");

        return new InMemoryVectorStore<TKey>(_spaces);
    }

    public void Dispose() => _spaces.Dispose();

    private static InMemoryVectorOptions Validate(InMemoryVectorOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.MaxSpaces <= 0) throw Invalid(nameof(value.MaxSpaces));
        if (value.MaxPointsPerSpace <= 0) throw Invalid(nameof(value.MaxPointsPerSpace));
        if (value.MaxDimensions <= 0) throw Invalid(nameof(value.MaxDimensions));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"InMemoryVectorOptions.{name} must be greater than zero.");
}
