using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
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
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly QdrantOptions _options;
    private readonly HttpProfile _httpProfile;

    public QdrantVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<QdrantOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _httpProfile = QdrantHttp.CreateProfile(_options);

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: QdrantHttp.Failures);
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
    public NameGrammar Names { get; } = new() { MaxBytes = 255 };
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
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var (endpoint, isAuto, apiKey, error) = ResolveRoute(plan.Source);
        if (error is not null)
        {
            return new DataSourceNodeDescriptor
            {
                Route = null,
                Owner = null,
                Profile = new AdapterProfile
                {
                    Names = Names,
                    Timeout = TimeSpan.FromSeconds(5)
                },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        error.Message,
                        "Configure a valid Qdrant http(s) endpoint or set 'auto' for discovery.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new DataSourceNodeDescriptor
        {
            Route = isAuto ? Infrastructure.Constants.Configuration.Automatic : endpoint!.ToString(),
            DiscoveryService = Provider,
            Owner = new QdrantSourceProbe(_configuration, time, _httpProfile, apiKey),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    Infrastructure.Constants.Configuration.Keys.ApiKey,
                    apiKey),
                Http = _httpProfile
            },
            ProvisionConsent = ParseConsent(plan.Settings, "AllowProductionProvisioning")
                || ParseConsent(plan.Settings, "AllowProductionDdl")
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

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new QdrantStore<TKey>(() => ResolveHttp(binding, plan.Source, time));
    }

    internal static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);

    internal static Uri NormalizeEndpoint(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"Qdrant endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.");
        }

        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    private (Uri? Endpoint, bool IsAuto, string? ApiKey, InvalidOperationException? Error) ResolveRoute(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var rawEndpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.Endpoint, this);
        var apiKey = AdapterConnectionResolver.GetSourceSetting(
            _configuration, _sources, Provider, name, "ApiKey", _options.ApiKey ?? string.Empty, this);
        var normalizedKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;

        if (IsAuto(rawEndpoint))
            return (null, true, normalizedKey, null);

        try
        {
            return (NormalizeEndpoint(rawEndpoint), false, normalizedKey, null);
        }
        catch (InvalidOperationException ex)
        {
            return (null, false, normalizedKey, ex);
        }
    }

    private AdapterHttp ResolveHttp(IDataStoreBinding? binding, string source, TimeProvider time)
    {
        if (binding?.SourceNode.Http is { } bound)
            return bound;

        var (endpoint, _, apiKey, error) = ResolveRoute(source);
        if (error is not null) throw error;

        if (endpoint is null &&
            binding?.SourceNode.Route is { Length: > 0 } nodeRoute &&
            !IsAuto(nodeRoute))
        {
            endpoint = NormalizeEndpoint(nodeRoute);
        }

        if (endpoint is null)
        {
            throw new InvalidOperationException(
                $"Qdrant source '{source}' has not resolved an endpoint route yet.");
        }

        var secret = binding?.SourceNode.Credential;
        if (secret is null)
        {
            CredentialResolver.Optional
                .FromOptions(Infrastructure.Constants.Configuration.Keys.ApiKey, apiKey)
                .TryResolve(_configuration, out secret, out _);
        }

        return AdapterHttp.Create(_httpProfile, endpoint, secret, time);
    }

    private static QdrantOptions Validate(QdrantOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsAuto(value.Endpoint))
            _ = NormalizeEndpoint(value.Endpoint);
        if (value.TimeoutSeconds <= 0) throw Invalid(nameof(value.TimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 1) throw Invalid(nameof(value.MaxSearchCandidates));
        if (value.MaxResponseBytes <= 0) throw Invalid(nameof(value.MaxResponseBytes));
        return value;
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key) =>
        settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    private static InvalidOperationException Invalid(string name) =>
        new($"QdrantOptions.{name} must be greater than zero.");
}

internal sealed class QdrantSourceProbe(
    IConfiguration configuration,
    TimeProvider time,
    HttpProfile httpProfile,
    string? fallbackApiKey) : IAdapterProbe
{
    private const string Correction =
        "Verify Qdrant is running and reachable, and check Koan:Data:Qdrant:Endpoint and ApiKey.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (QdrantVectorAdapterFactory.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "Qdrant endpoint is set to 'auto' and no backing instance was discovered.",
                Correction);
        }

        Uri endpoint;
        try
        {
            endpoint = QdrantVectorAdapterFactory.NormalizeEndpoint(route);
        }
        catch (InvalidOperationException ex)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, ex.Message, Correction);
        }

        CredentialResolver.Optional
            .FromOptions(Infrastructure.Constants.Configuration.Keys.ApiKey, fallbackApiKey)
            .TryResolve(configuration, out var secret, out _);

        using var http = AdapterHttp.Create(
            httpProfile with { Retry = RetrySchedule.None },
            endpoint,
            secret,
            time);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Infrastructure.Constants.ReadyPath.TrimStart('/'));
            using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
                .ConfigureAwait(false);
            return ProbeResult.Reached("Qdrant answered /readyz.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "Qdrant did not answer /readyz before the probe timeout.",
                Correction);
        }
        catch (AdapterFailureException ex)
        {
            var reason = ex.Kind switch
            {
                AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
                AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
                _ => AdapterReason.Unreachable
            };
            return ProbeResult.Failed(
                reason,
                $"Qdrant health probe failed ({ex.NativeCode ?? ex.Kind.ToString()}).",
                Correction);
        }
    }
}
