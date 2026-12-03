using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.ElasticSearch;

internal sealed class ElasticSearchOptionsConfigurator(
    IConfiguration configuration,
    ILogger<ElasticSearchOptionsConfigurator> logger,
    IServiceDiscoveryCoordinator? discovery = null)
    : SearchEngineOptionsConfigurator<ElasticSearchOptions>(configuration, logger, discovery)
{
    protected override string ProviderName => "Elasticsearch";
    protected override string Section => Infrastructure.Constants.Configuration.Section;
    protected override string ProviderId => Infrastructure.Constants.Provider.Name;
    protected override string ConnectionStringName => "ElasticSearch";
}
