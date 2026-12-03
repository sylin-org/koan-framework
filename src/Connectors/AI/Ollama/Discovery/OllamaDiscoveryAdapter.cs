using Koan.AI.Connector.Ollama.Infrastructure;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.AI.Connector.Ollama.Discovery;

internal sealed class OllamaDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<OllamaDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["ollama-ai"];

    protected override Type GetFactoryType() => typeof(OllamaServiceDescriptor);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var endpoint = new Uri(route.TrimEnd('/') + "/");
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Discovery.ModelsPath.TrimStart('/'));
            using var response = await ProbeHttp(endpoint).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("Ollama answered.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];
}
