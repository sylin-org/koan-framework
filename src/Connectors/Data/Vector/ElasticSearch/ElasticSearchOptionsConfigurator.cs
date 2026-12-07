using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.ElasticSearch;

internal sealed class ElasticSearchOptionsConfigurator(
    IConfiguration configuration,
    ILogger<ElasticSearchOptionsConfigurator> logger)
    : SearchEngineOptionsConfigurator<ElasticSearchOptions>(configuration, logger)
{
    protected override string ProviderName => "Elasticsearch";
    protected override string Section => Infrastructure.Constants.Configuration.Section;
    protected override string ProviderId => Infrastructure.Constants.Provider.Name;
    protected override string ConnectionStringName => "ElasticSearch";
}
