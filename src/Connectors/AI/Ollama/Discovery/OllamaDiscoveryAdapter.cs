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

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        OllamaAdapter.Ask(ProbeHttp(new Uri(route)), route, ct);

    protected override string? ReadExplicitConfiguration() =>
        _configuration.GetConnectionString("Ollama");

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];
}
