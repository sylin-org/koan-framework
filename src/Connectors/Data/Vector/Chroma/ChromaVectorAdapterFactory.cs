using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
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

namespace Koan.Data.Vector.Connector.Chroma;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "Chroma",
    ContainerImage = "chromadb/chroma", DefaultTag = "1.5.9",
    DefaultPorts = new[] { 8000 },
    Capabilities = new[] { "protocol=http", "vector-search=true", "filters=scalar", "session-visibility=true" },
    Volumes = new[] { "./Data/chroma-1.5:/data" },
    AppEnv = new[] { "Koan__Data__Chroma__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = Infrastructure.Constants.HeartbeatPath,
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 3, HealthRetries = 12,
    Scheme = "http", Host = Infrastructure.Constants.Provider.Name, EndpointPort = 8000,
    UriPattern = "http://{host}:{port}", LocalScheme = "http", LocalHost = "localhost",
    LocalPort = 8000, LocalPattern = "http://{host}:{port}")]
public sealed class ChromaVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private static readonly NameGrammar Grammar = new()
    {
        MaxBytes = 63,
        Casing = NameCasing.AsIs,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-"
    };

    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly ChromaOptions _options;
    private readonly HttpSource _source;

    public ChromaVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<ChromaOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _source = new HttpSource(this, configuration, sources, Source(_options));

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: ChromaHttp.Failures);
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
        Style = StorageNamingStyle.EntityType,
        Separator = "_",
        PartitionSeparator = '_',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "-_" }
    };

    // A source whose tenant or database is blank declares a node that fails validation, before its route is read.
    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Placement(plan.Source).Error is { } error
            ? new DataSourceNodeDescriptor
            {
                Profile = new AdapterProfile { Names = Grammar, Timeout = _source.Declaration.ProbeTimeout },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        error.Message,
                        "Configure a non-blank Chroma tenant and database.",
                        untilChanged: true,
                        error: () => error)))
            }
            : _source.Declare(services, plan);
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

        var (tenant, database, error) = Placement(plan.Source);
        if (error is not null) throw error;

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new ChromaStore<TKey>(() => _source.Http(binding, plan.Source, time), tenant, database);
    }

    internal static HttpSourceDeclaration Source(ChromaOptions options) => new(
        "Chroma",
        Infrastructure.Constants.Configuration.Section,
        options.Endpoint,
        options.ApiKey,
        ChromaHttp.CreateProfile(options),
        Infrastructure.Constants.HeartbeatPath,
        Grammar);

    // Chroma's own placement: the tenant and database a source's collections live in.
    private (string Tenant, string Database, InvalidOperationException? Error) Placement(string? source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var tenant = Setting(name, "Tenant", _options.Tenant);
        var database = Setting(name, "Database", _options.Database);
        if (string.IsNullOrWhiteSpace(tenant))
            return (tenant, database, new InvalidOperationException("Chroma tenant must not be blank."));
        if (string.IsNullOrWhiteSpace(database))
            return (tenant, database, new InvalidOperationException("Chroma database must not be blank."));
        return (tenant, database, null);
    }

    private string Setting(string source, string key, string fallback) =>
        AdapterConnectionResolver.GetSourceSetting(_configuration, _sources, Provider, source, key, fallback, this);

    private static ChromaOptions Validate(ChromaOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.Tenant)) throw new InvalidOperationException("Chroma tenant must not be blank.");
        if (string.IsNullOrWhiteSpace(value.Database)) throw new InvalidOperationException("Chroma database must not be blank.");
        if (value.TimeoutSeconds <= 0) throw Invalid(nameof(value.TimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 1) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.MaxResponseBytes <= 0) throw Invalid(nameof(value.MaxResponseBytes));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"ChromaOptions.{name} must be greater than zero.");
}
