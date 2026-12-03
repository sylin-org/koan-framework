using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.AI.Connector.ComfyUi.Discovery;

internal sealed class ComfyUiDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<ComfyUiDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["comfy-ui"];

    protected override Type GetFactoryType() => typeof(ComfyUiServiceDescriptor);

    protected override string? ReadExplicitConfiguration() =>
        _configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = new Uri(route.TrimEnd('/') + "/");
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Discovery.SystemStatsPath.TrimStart('/'));
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("ComfyUI answered.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }
}
