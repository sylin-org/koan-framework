using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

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

    protected override async Task<bool> ValidateServiceHealth(
        string serviceUrl,
        DiscoveryContext context,
        CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = context.HealthCheckTimeout };
        var endpoint = new Uri(
            new Uri(serviceUrl.TrimEnd('/') + "/"),
            Constants.Discovery.SystemStatsPath.TrimStart('/'));
        using var response = await client.GetAsync(endpoint, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }
}
