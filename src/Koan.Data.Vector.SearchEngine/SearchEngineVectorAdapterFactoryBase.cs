using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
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

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared vector store factory and source-node factory base for Lucene search-engine connectors.</summary>
public abstract class SearchEngineVectorAdapterFactoryBase<TOptions> :
    IVectorStoreFactory,
    IDataSourceNodeFactory
    where TOptions : SearchEngineVectorOptions
{
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly TOptions _options;
    private readonly ISearchEngineVectorDialect _dialect;
    private readonly HttpProfile _defaultHttpProfile;

    protected SearchEngineVectorAdapterFactoryBase(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<TOptions> options,
        ISearchEngineVectorDialect dialect)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _options = Validate(options.Value, dialect);
        _defaultHttpProfile = SearchEngineHttp.CreateProfile(_options);

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: SearchEngineHttp.Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Hex(64),
            indexedValueForm: IndexedValueForm.Native,
            batchAtomic: false,
            accuracy: VectorSearchAccuracy.Approximate,
            reportsWriteOutcomes: true);
    }

    public string Provider => _dialect.ProviderName;
    public abstract IReadOnlyCollection<string> Aliases { get; }
    protected abstract string Section { get; }
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public NameGrammar Names { get; } = new()
    {
        MaxBytes = 200,
        Casing = NameCasing.Lower,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyz0123456789-_."
    };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "-",
        PartitionSeparator = '-',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "-._" }
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var (endpoint, isAuto, credentialResolver, credentialScheme, error) = ResolveRoute(plan.Source);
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
                        $"Configure a valid {_dialect.DisplayName} http(s) endpoint or set 'auto'.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var profile = string.Equals(credentialScheme, "ApiKey", StringComparison.Ordinal)
            ? _defaultHttpProfile
            : _defaultHttpProfile with { CredentialScheme = credentialScheme };

        return new DataSourceNodeDescriptor
        {
            Route = isAuto ? SearchEngineConstants.Automatic : endpoint!.ToString(),
            DiscoveryService = Provider,
            Owner = new SearchEngineSourceProbe(_configuration, time, profile, credentialResolver, _dialect.DisplayName, Section),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = credentialResolver,
                Http = profile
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
        return new SearchEngineStore<TKey>(() => ResolveHttp(binding, plan.Source, time), _options, _dialect);
    }

    private (Uri? Endpoint, bool IsAuto, CredentialResolver Credential, string Scheme, InvalidOperationException? Error)
        ResolveRoute(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var rawEndpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.Endpoint, this);
        var (resolver, scheme) = SearchEngineHttp.BuildCredential(
            Section,
            Setting(name, "ApiKey", _options.ApiKey),
            Setting(name, "Username", _options.Username),
            Setting(name, "Password", _options.Password));

        if (SearchEngineHttp.IsAuto(rawEndpoint))
            return (null, true, resolver, scheme, null);

        try
        {
            return (SearchEngineHttp.NormalizeEndpoint(rawEndpoint, _dialect.DisplayName), false, resolver, scheme, null);
        }
        catch (InvalidOperationException ex)
        {
            return (null, false, resolver, scheme, ex);
        }
    }

    private AdapterHttp ResolveHttp(IDataStoreBinding? binding, string source, TimeProvider time)
    {
        if (binding?.SourceNode.Http is { } bound)
            return bound;

        var (endpoint, _, resolver, scheme, error) = ResolveRoute(source);
        if (error is not null) throw error;

        if (endpoint is null &&
            binding?.SourceNode.Route is { Length: > 0 } nodeRoute &&
            !SearchEngineHttp.IsAuto(nodeRoute))
        {
            endpoint = SearchEngineHttp.NormalizeEndpoint(nodeRoute, _dialect.DisplayName);
        }

        if (endpoint is null)
        {
            throw new InvalidOperationException(
                $"{_dialect.DisplayName} source '{source}' has not resolved an endpoint route yet.");
        }

        var secret = binding?.SourceNode.Credential;
        if (secret is null)
            resolver.TryResolve(_configuration, out secret, out _);

        var profile = string.Equals(scheme, "ApiKey", StringComparison.Ordinal)
            ? _defaultHttpProfile
            : _defaultHttpProfile with { CredentialScheme = scheme };

        return AdapterHttp.Create(profile, endpoint, secret, time);
    }

    private string? Setting(string source, string key, string? fallback)
    {
        var value = AdapterConnectionResolver.GetSourceSetting(
            _configuration, _sources, Provider, source, key, fallback ?? string.Empty, this);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static TOptions Validate(TOptions value, ISearchEngineVectorDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(value);
        var optionsName = typeof(TOptions).Name;
        if (!SearchEngineHttp.IsAuto(value.Endpoint))
            _ = SearchEngineHttp.NormalizeEndpoint(value.Endpoint, dialect.DisplayName);
        if (value.TimeoutSeconds <= 0) throw Invalid(optionsName, nameof(value.TimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(optionsName, nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(optionsName, nameof(value.MaxBatchPoints));
        if (value.MaxRequestBytes <= 0) throw Invalid(optionsName, nameof(value.MaxRequestBytes));
        if (value.MaxSearchCandidates <= 1 || value.MaxSearchCandidates > 10_000)
            throw new InvalidOperationException($"{optionsName}.MaxSearchCandidates must be between 2 and 10,000.");
        if (value.MaxResponseBytes <= 0) throw Invalid(optionsName, nameof(value.MaxResponseBytes));
        return value;
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key) =>
        settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    private static InvalidOperationException Invalid(string optionsName, string name) =>
        new($"{optionsName}.{name} must be greater than zero.");
}
