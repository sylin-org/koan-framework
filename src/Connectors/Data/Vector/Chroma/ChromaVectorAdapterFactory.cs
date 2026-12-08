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
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly ChromaOptions _options;
    private readonly HttpProfile _httpProfile;

    public ChromaVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<ChromaOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);
        _httpProfile = ChromaHttp.CreateProfile(_options);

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
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public NameGrammar Names { get; } = new()
    {
        MaxBytes = 63,
        Casing = NameCasing.AsIs,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-"
    };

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

        var (endpoint, isAuto, tenant, database, apiKey, error) = ResolveRoute(plan.Source);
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
                        "Configure a valid Chroma http(s) endpoint, tenant, and database, or set 'auto'.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new DataSourceNodeDescriptor
        {
            Route = isAuto ? Infrastructure.Constants.Configuration.Automatic : endpoint!.ToString(),
            DiscoveryService = Provider,
            Owner = new ChromaSourceProbe(_configuration, time, _httpProfile, apiKey),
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
        var name = string.IsNullOrWhiteSpace(plan.Source) ? "Default" : plan.Source;
        var tenant = Setting(name, "Tenant", _options.Tenant);
        var database = Setting(name, "Database", _options.Database);
        if (string.IsNullOrWhiteSpace(tenant)) throw new InvalidOperationException("Chroma tenant must not be blank.");
        if (string.IsNullOrWhiteSpace(database)) throw new InvalidOperationException("Chroma database must not be blank.");

        return new ChromaStore<TKey>(() => ResolveHttp(binding, name, time), tenant, database);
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
                $"Chroma endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.");
        }

        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    private (Uri? Endpoint, bool IsAuto, string Tenant, string Database, string? ApiKey, InvalidOperationException? Error)
        ResolveRoute(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var rawEndpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.Endpoint, this);
        var apiKey = AdapterConnectionResolver.GetSourceSetting(
            _configuration, _sources, Provider, name, "ApiKey", _options.ApiKey ?? string.Empty, this);
        var tenant = Setting(name, "Tenant", _options.Tenant);
        var database = Setting(name, "Database", _options.Database);
        var normalizedKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;

        if (string.IsNullOrWhiteSpace(tenant))
            return (null, false, tenant, database, normalizedKey, new InvalidOperationException("Chroma tenant must not be blank."));
        if (string.IsNullOrWhiteSpace(database))
            return (null, false, tenant, database, normalizedKey, new InvalidOperationException("Chroma database must not be blank."));

        if (IsAuto(rawEndpoint))
            return (null, true, tenant, database, normalizedKey, null);

        try
        {
            return (NormalizeEndpoint(rawEndpoint), false, tenant, database, normalizedKey, null);
        }
        catch (InvalidOperationException ex)
        {
            return (null, false, tenant, database, normalizedKey, ex);
        }
    }

    private AdapterHttp ResolveHttp(IDataStoreBinding? binding, string source, TimeProvider time)
    {
        if (binding?.SourceNode.Http is { } bound)
            return bound;

        var (endpoint, _, _, _, apiKey, error) = ResolveRoute(source);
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
                $"Chroma source '{source}' has not resolved an endpoint route yet.");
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

    private string Setting(string source, string key, string fallback) =>
        AdapterConnectionResolver.GetSourceSetting(_configuration, _sources, Provider, source, key, fallback, this);

    private static ChromaOptions Validate(ChromaOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsAuto(value.Endpoint))
            _ = NormalizeEndpoint(value.Endpoint);
        if (string.IsNullOrWhiteSpace(value.Tenant)) throw new InvalidOperationException("Chroma tenant must not be blank.");
        if (string.IsNullOrWhiteSpace(value.Database)) throw new InvalidOperationException("Chroma database must not be blank.");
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
        new($"ChromaOptions.{name} must be greater than zero.");
}

internal sealed class ChromaSourceProbe(
    IConfiguration configuration,
    TimeProvider time,
    HttpProfile httpProfile,
    string? fallbackApiKey) : IAdapterProbe
{
    private const string Correction =
        "Verify Chroma is running and reachable, and check Koan:Data:Chroma:Endpoint and ApiKey.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (ChromaVectorAdapterFactory.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "Chroma endpoint is set to 'auto' and no backing instance was discovered.",
                Correction);
        }

        Uri endpoint;
        try
        {
            endpoint = ChromaVectorAdapterFactory.NormalizeEndpoint(route);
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
            using var request = ChromaHttp.JsonRequest(HttpMethod.Get, Infrastructure.Constants.HeartbeatPath, null);
            using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
                .ConfigureAwait(false);
            return ProbeResult.Reached("Chroma answered /api/v2/heartbeat.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "Chroma did not answer /api/v2/heartbeat before the probe timeout.",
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
                $"Chroma health probe failed ({ex.NativeCode ?? ex.Kind.ToString()}).",
                Correction);
        }
    }
}
