using Koan.Core;
using Koan.Core.Naming;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.Qdrant;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "Qdrant",
    ContainerImage = "qdrant/qdrant", DefaultTag = "v1.18.3",
    DefaultPorts = new[] { 6333, 6334 },
    Capabilities = new[] { "protocol=http", "vector-search=true", "filters=true", "session-visibility=true" },
    Volumes = new[] { "./Data/qdrant-1.18:/qdrant/storage" },
    AppEnv = new[] { "Koan__Data__Qdrant__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = Infrastructure.Constants.ReadyPath,
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 3, HealthRetries = 12,
    Scheme = "http", Host = Infrastructure.Constants.Provider.Name, EndpointPort = 6333,
    UriPattern = "http://{host}:{port}", LocalScheme = "http", LocalHost = "localhost",
    LocalPort = 6333, LocalPattern = "http://{host}:{port}")]
public sealed class QdrantVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private static readonly NameGrammar Grammar = new() { MaxBytes = 255 };

    private readonly HttpSource _source;

    public QdrantVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<QdrantOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = Validate(options.Value);
        _source = new HttpSource(this, configuration, sources, Source(value));

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: value.MaxMetadataBytesPerPoint,
            failures: QdrantHttp.Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: value.MaxBatchPoints,
            maxSearchCandidates: value.MaxSearchCandidates,
            idForm: StorageIdForm.Uuid,
            indexedValueForm: IndexedValueForm.Native,
            batchAtomic: false,
            accuracy: VectorSearchAccuracy.Approximate,
            reportsWriteOutcomes: false);
    }

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public NameGrammar Names => Grammar;
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "_",
        PartitionSeparator = '_',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "-_" }
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
        => _source.Declare(services, plan);

    public IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new QdrantStore<TKey>(() => _source.Http(binding, plan.Source, time));
    }

    // The source declaration discovery probes with too, so both answer the same way.
    internal static HttpSourceDeclaration Source(QdrantOptions options) => new(
        "Qdrant",
        Infrastructure.Constants.Configuration.Section,
        options.Endpoint,
        options.ApiKey,
        QdrantHttp.CreateProfile(options),
        Infrastructure.Constants.ReadyPath,
        Grammar);

    private static QdrantOptions Validate(QdrantOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.TimeoutSeconds <= 0) throw Invalid(nameof(value.TimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 1) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.MaxResponseBytes <= 0) throw Invalid(nameof(value.MaxResponseBytes));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"QdrantOptions.{name} must be greater than zero.");
}
