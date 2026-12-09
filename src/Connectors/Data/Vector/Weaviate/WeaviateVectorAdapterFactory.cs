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

namespace Koan.Data.Vector.Connector.Weaviate;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "Weaviate",
    ContainerImage = "cr.weaviate.io/semitechnologies/weaviate", DefaultTag = "1.37.6",
    DefaultPorts = new[] { Infrastructure.Constants.Defaults.Port },
    Capabilities = new[] { "protocol=http", "vector-search=true", "filters=true", "session-visibility=true" },
    Env = new[]
    {
        "AUTHENTICATION_ANONYMOUS_ACCESS_ENABLED=true",
        "AUTOSCHEMA_ENABLED=false",
        "ASYNC_INDEXING=false",
        "DEFAULT_VECTORIZER_MODULE=none",
        "PERSISTENCE_DATA_PATH=/var/lib/weaviate",
        "CLUSTER_HOSTNAME=node1",
        "RAFT_BOOTSTRAP_EXPECT=1"
    },
    Volumes = new[] { "./Data/weaviate-1.37:/var/lib/weaviate" },
    AppEnv = new[] { "Koan__Data__Weaviate__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = Infrastructure.Constants.ReadyPath,
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 3, HealthRetries = 12,
    Scheme = "http", Host = Infrastructure.Constants.Provider.Name, EndpointPort = Infrastructure.Constants.Defaults.Port,
    UriPattern = "http://{host}:{port}", LocalScheme = "http", LocalHost = "localhost",
    LocalPort = Infrastructure.Constants.Defaults.Port, LocalPattern = "http://{host}:{port}")]
public sealed class WeaviateVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private static readonly NameGrammar Grammar = new()
    {
        MaxBytes = 64,
        Casing = NameCasing.AsIs,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_"
    };

    private readonly WeaviateOptions _options;
    private readonly HttpSource _source;

    public WeaviateVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<WeaviateOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _source = new HttpSource(this, configuration, sources, Source(_options));

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: WeaviateHttp.Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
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
        Style = StorageNamingStyle.FullNamespace,
        Separator = "_",
        PartitionSeparator = '_',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "_" }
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
        return new WeaviateStore<TKey>(() => _source.Http(binding, plan.Source, time), _options, time);
    }

    internal static HttpSourceDeclaration Source(WeaviateOptions options) => new(
        "Weaviate",
        Infrastructure.Constants.Configuration.Section,
        options.Endpoint,
        options.ApiKey,
        WeaviateHttp.CreateProfile(options),
        Infrastructure.Constants.ReadyPath,
        Grammar);

    private static WeaviateOptions Validate(WeaviateOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.TimeoutSeconds <= 0) throw Invalid(nameof(value.TimeoutSeconds));
        if (value.VisibilityTimeoutSeconds <= 0) throw Invalid(nameof(value.VisibilityTimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxClearPoints <= 0) throw Invalid(nameof(value.MaxClearPoints));
        if (value.MaxSearchCandidates <= 1) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.MaxResponseBytes <= 0) throw Invalid(nameof(value.MaxResponseBytes));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"WeaviateOptions.{name} must be greater than zero.");
}
