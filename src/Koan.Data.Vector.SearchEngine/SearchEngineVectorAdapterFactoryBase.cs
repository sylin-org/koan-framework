using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Vector.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared vector adapter factory base for search-engine connectors.</summary>
public abstract class SearchEngineVectorAdapterFactoryBase<TOptions> : IVectorAdapterFactory
    where TOptions : SearchEngineVectorOptions
{
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly TOptions _options;
    private readonly ISearchEngineVectorDialect _dialect;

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
    }

    public string Provider => _dialect.ProviderName;
    public abstract IReadOnlyCollection<string> Aliases { get; }

    public NameGrammar Names { get; } = new() { MaxBytes = 220 };

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "-",
        PartitionSeparator = '-',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false, AllowedExtraChars = "-._" }
    };

    public IVectorSearchRepository<TEntity, TKey> Create<TEntity, TKey>(
        IServiceProvider services,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Visibility != VectorVisibility.Session)
            throw new NotSupportedException(
                $"{_dialect.DisplayName} realizes awaited Session visibility with an explicit refresh and does not simulate Eventual visibility.");
        var http = services.GetService(typeof(IHttpClientFactory)) as IHttpClientFactory
            ?? throw new InvalidOperationException(
                $"{_dialect.DisplayName} requires IHttpClientFactory. Reference the connector and call AddKoan().");
        return new SearchEngineVectorRepository<TEntity, TKey>(
            services, this, plan, ResolveRoute(plan.Source), _options, http, _dialect);
    }

    public SearchEngineRoute ResolveRoute(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        var endpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, Provider, name, _options.Endpoint, this);
        return SearchEngineRoute.Create(
            name,
            endpoint,
            Setting(name, "ApiKey", _options.ApiKey),
            Setting(name, "Username", _options.Username),
            Setting(name, "Password", _options.Password),
            _sources.GetPlan(name, Provider),
            _dialect.DisplayName);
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
        _ = SearchEngineRoute.NormalizeEndpoint(value.Endpoint, dialect.DisplayName);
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
