using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.Data.Vector.Connector.Qdrant.Discovery;

internal sealed class QdrantDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<QdrantDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Provider.Name;
    public override string[] Aliases => Infrastructure.Constants.Provider.Aliases;

    protected override Type GetFactoryType() => typeof(QdrantVectorAdapterFactory);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = QdrantRoute.NormalizeEndpoint(route);
            using var request = new HttpRequestMessage(HttpMethod.Get, Infrastructure.Constants.ReadyPath.TrimStart('/'));
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("Qdrant answered.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Infrastructure.Constants.Configuration.Keys.Endpoint] ??
        _configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString] ??
        _configuration.GetConnectionString("Qdrant");

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var value = Environment.GetEnvironmentVariable("QDRANT_URLS") ??
                    Environment.GetEnvironmentVariable("QDRANT_URL") ??
                    Environment.GetEnvironmentVariable("QDRANT_ENDPOINT");
        return string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(endpoint => new DiscoveryCandidate(
                    endpoint, "environment-qdrant", DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters) => baseUrl;

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration["services:qdrant:default:0"] ?? _configuration["services:qdrant-db:default:0"];
}
