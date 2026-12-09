using System.Text;
using Koan.Core.Naming;
using Koan.Core.Http;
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
    private static readonly NameGrammar Grammar = new()
    {
        MaxBytes = 200,
        Casing = NameCasing.Lower,
        AllowedCharacters = "abcdefghijklmnopqrstuvwxyz0123456789-_."
    };

    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly TOptions _options;
    private readonly ISearchEngineVectorDialect _dialect;
    private readonly HttpSource _source;
    private readonly HttpSourceDeclaration _basic;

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
        _options = Validate(options.Value);

        // Section is a constant of the derived connector, so reading it here is safe.
        var declaration = new HttpSourceDeclaration(
            dialect.DisplayName,
            Section,
            _options.Endpoint,
            _options.ApiKey,
            SearchEngineHttp.CreateProfile(_options),
            SearchEngineConstants.HealthPath,
            Grammar);
        _source = new HttpSource(this, configuration, sources, declaration);
        _basic = declaration with
        {
            Http = SearchEngineHttp.CreateProfile(_options, BasicScheme),
            CredentialSetting = "Password"
        };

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

    private const string BasicScheme = "Basic";

    public string Provider => _dialect.ProviderName;
    public abstract IReadOnlyCollection<string> Aliases { get; }
    protected abstract string Section { get; }
    public NameGrammar Names => Grammar;
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "-",
        PartitionSeparator = '-',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "-._" }
    };

    // A source with an API key, or with no credential, is the HTTP source tool's own. A source that names a user and no
    // key signs in with Basic: its node carries the Basic profile, credential and probe instead.
    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var node = _source.Declare(services, plan);
        if (node.Owner is null || BasicToken(plan.Source) is not { } token)
            return node;

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return node with
        {
            Owner = new HttpSourceProbe(_basic, _configuration, time, token),
            Profile = node.Profile! with { Credential = BasicCredential(token), Http = _basic.Http }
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
        return new SearchEngineStore<TKey>(() => Http(binding, plan.Source, time), _options, _dialect);
    }

    // The bound node's client serves either credential. Unbound, a Basic source's client is built here, on the
    // configured endpoint or the node's discovered route, because the tool's client sends the API key credential.
    private AdapterHttp Http(IDataStoreBinding? binding, string? source, TimeProvider time)
    {
        if (binding?.SourceNode.Http is not null || BasicToken(source) is not { } token)
            return _source.Http(binding, source, time);

        var name = SourceName(source);
        var configured = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.Endpoint, this);
        var route = !HttpSource.IsUnresolved(configured) ? configured
            : binding?.SourceNode.Route is { Length: > 0 } discovered && !HttpSource.IsUnresolved(discovered) ? discovered
            : throw new InvalidOperationException(
                $"{_dialect.DisplayName} source '{name}' has not resolved an endpoint route yet.");

        var secret = binding?.SourceNode.Credential;
        if (secret is null)
            BasicCredential(token).TryResolve(_configuration, out secret, out _);
        return AdapterHttp.Create(_basic.Http, HttpSource.NormalizeEndpoint(route, _dialect.DisplayName), secret, time);
    }

    // The Basic token of a source that names a user and no API key, or null when the tool's key credential serves.
    private string? BasicToken(string? source)
    {
        var name = SourceName(source);
        if (Setting(name, "ApiKey", _options.ApiKey) is not null ||
            Setting(name, "Username", _options.Username) is not { } user)
        {
            return null;
        }

        var password = Setting(name, "Password", _options.Password) ?? string.Empty;
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
    }

    private CredentialResolver BasicCredential(string token) =>
        CredentialResolver.Optional.FromOptions($"{Section}:{_basic.CredentialSetting}", token);

    private static string SourceName(string? source) => string.IsNullOrWhiteSpace(source) ? "Default" : source;

    private string? Setting(string source, string key, string? fallback)
    {
        var value = AdapterConnectionResolver.GetSourceSetting(
            _configuration, _sources, Provider, source, key, fallback ?? string.Empty, this);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static TOptions Validate(TOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var optionsName = typeof(TOptions).Name;
        if (value.TimeoutSeconds <= 0) throw Invalid(optionsName, nameof(value.TimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(optionsName, nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(optionsName, nameof(value.MaxBatchPoints));
        if (value.MaxRequestBytes <= 0) throw Invalid(optionsName, nameof(value.MaxRequestBytes));
        if (value.MaxSearchCandidates <= 1 || value.MaxSearchCandidates > 10_000)
            throw new InvalidOperationException($"{optionsName}.MaxSearchCandidates must be between 2 and 10,000.");
        if (value.MaxResponseBytes <= 0) throw Invalid(optionsName, nameof(value.MaxResponseBytes));
        return value;
    }

    private static InvalidOperationException Invalid(string optionsName, string name) =>
        new($"{optionsName}.{name} must be greater than zero.");
}
