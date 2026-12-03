using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;
using Koan.Core.Failures;

namespace Koan.Data.Vector.Connector.Milvus.Discovery;

internal sealed class MilvusDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<MilvusDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Provider.Name;
    public override string[] Aliases => Infrastructure.Constants.Provider.Aliases;
    protected override Type GetFactoryType() => typeof(MilvusVectorAdapterFactory);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = MilvusRoute.NormalizeEndpoint(route);
            using var request = new HttpRequestMessage(HttpMethod.Post, "v2/vectordb/collections/list")
            {
                Content = new StringContent("{\"dbName\":\"default\"}", System.Text.Encoding.UTF8, "application/json")
            };
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            using var document = System.Text.Json.JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return document.RootElement.TryGetProperty("code", out var code) && code.GetInt64() is 0 or 200
                ? ProbeResult.Reached("Milvus answered a collection listing.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "Milvus answered the collection listing with an error code.",
                    "Wait for Milvus to finish starting, or point this route at a ready Milvus server.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Infrastructure.Constants.Configuration.Keys.Endpoint] ??
        _configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString] ??
        _configuration.GetConnectionString("Milvus");

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var value = Environment.GetEnvironmentVariable("MILVUS_URLS") ??
                    Environment.GetEnvironmentVariable("MILVUS_URL") ??
                    Environment.GetEnvironmentVariable("MILVUS_ENDPOINT");
        return string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(endpoint => new DiscoveryCandidate(
                    endpoint, "environment-milvus", DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters) => baseUrl;
    protected override string? ReadAspireServiceDiscovery() =>
        _configuration["services:milvus:default:0"] ?? _configuration["services:milvus-db:default:0"];
}
