using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.OpenSearch;

internal sealed class OpenSearchOptionsConfigurator(
    IConfiguration configuration,
    ILogger<OpenSearchOptionsConfigurator> logger,
    IServiceDiscoveryCoordinator? discovery = null)
    : SearchEngineOptionsConfigurator<OpenSearchOptions>(configuration, logger, discovery)
{
    protected override string ProviderName => "OpenSearch";
    protected override string Section => Infrastructure.Constants.Configuration.Section;
    protected override string ProviderId => Infrastructure.Constants.Provider.Name;
    protected override string ConnectionStringName => "OpenSearch";
}
