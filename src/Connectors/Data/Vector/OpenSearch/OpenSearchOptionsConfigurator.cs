using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.OpenSearch;

internal sealed class OpenSearchOptionsConfigurator(
    IConfiguration configuration,
    ILogger<OpenSearchOptionsConfigurator> logger)
    : SearchEngineOptionsConfigurator<OpenSearchOptions>(configuration, logger)
{
    protected override string ProviderName => "OpenSearch";
    protected override string Section => Infrastructure.Constants.Configuration.Section;
    protected override string ProviderId => Infrastructure.Constants.Provider.Name;
    protected override string ConnectionStringName => "OpenSearch";
}
