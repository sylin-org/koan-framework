using Koan.Core;
using Koan.Core.Services;
using Koan.Data.Core;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.ElasticSearch;

[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "Elasticsearch",
    ContainerImage = "docker.elastic.co/elasticsearch/elasticsearch", DefaultTag = "9.4.3",
    DefaultPorts = new[] { 9200 },
    Capabilities = new[] { "protocol=http", "vector-search=true", "filters=true", "session-visibility=true" },
    Env = new[] { "discovery.type=single-node", "xpack.security.enabled=false", "ES_JAVA_OPTS=-Xms512m -Xmx512m" },
    Volumes = new[] { "./Data/elasticsearch-9.4:/usr/share/elasticsearch/data" },
    AppEnv = new[] { "Koan__Data__ElasticSearch__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = Infrastructure.Constants.HealthPath,
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 3, HealthRetries = 12,
    Scheme = "http", Host = Infrastructure.Constants.Provider.Name, EndpointPort = 9200,
    UriPattern = "http://{host}:{port}", LocalScheme = "http", LocalHost = "localhost",
    LocalPort = 9200, LocalPattern = "http://{host}:{port}")]
public sealed class ElasticSearchVectorAdapterFactory(
    IConfiguration configuration,
    DataSourceRegistry sources,
    IOptions<ElasticSearchOptions> options)
    : SearchEngineVectorAdapterFactoryBase<ElasticSearchOptions>(
        configuration, sources, options, ElasticSearchDialect.Instance)
{
    public override IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    protected override string Section => Infrastructure.Constants.Configuration.Section;
}
