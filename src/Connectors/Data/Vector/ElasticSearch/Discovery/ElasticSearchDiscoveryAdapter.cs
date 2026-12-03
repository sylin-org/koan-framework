using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.Data.Vector.Connector.ElasticSearch.Discovery;

internal sealed class ElasticSearchDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<ElasticSearchDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Provider.Name;
    public override string[] Aliases => ["elastic", "es"];
    protected override Type GetFactoryType() => typeof(ElasticSearchVectorAdapterFactory);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = SearchEngineRoute.NormalizeEndpoint(route, "Elasticsearch");
            using var request = new HttpRequestMessage(HttpMethod.Get, Infrastructure.Constants.HealthPath.TrimStart('/'));
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("Elasticsearch answered.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Infrastructure.Constants.Configuration.Keys.Endpoint] ??
        _configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString] ??
        _configuration.GetConnectionString("ElasticSearch");

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var value = Environment.GetEnvironmentVariable("ELASTICSEARCH_URLS") ??
                    Environment.GetEnvironmentVariable("ELASTIC_URLS");
        return string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(endpoint => new DiscoveryCandidate(
                    endpoint, "environment-elasticsearch", DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters) => baseUrl;

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration["services:elasticsearch:default:0"] ??
        _configuration["services:elastic:default:0"];
}
