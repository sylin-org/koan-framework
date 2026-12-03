using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.Data.Vector.Connector.Weaviate.Discovery;

internal sealed class WeaviateDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<WeaviateDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Provider.Name;
    public override string[] Aliases => Infrastructure.Constants.Provider.Aliases;
    protected override Type GetFactoryType() => typeof(WeaviateVectorAdapterFactory);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = WeaviateRoute.NormalizeEndpoint(route);
            using var request = new HttpRequestMessage(HttpMethod.Get, Infrastructure.Constants.ReadyPath.TrimStart('/'));
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("Weaviate answered.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Infrastructure.Constants.Configuration.Keys.Endpoint] ??
        _configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString] ??
        _configuration.GetConnectionString("Weaviate");

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var value = Environment.GetEnvironmentVariable("WEAVIATE_URLS") ??
                    Environment.GetEnvironmentVariable("WEAVIATE_URL") ??
                    Environment.GetEnvironmentVariable("WEAVIATE_ENDPOINT");
        return string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(endpoint => new DiscoveryCandidate(
                    endpoint, "environment-weaviate", DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters) => baseUrl;
    protected override string? ReadAspireServiceDiscovery() =>
        _configuration["services:weaviate:default:0"] ?? _configuration["services:weaviate-db:default:0"];
}
