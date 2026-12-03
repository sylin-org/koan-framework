using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Infrastructure;
using Koan.Core.Http;
using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LlamaCpp.Discovery;

internal sealed class LlamaCppDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<LlamaCppDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["llama-cpp", "llama-server"];

    protected override Type GetFactoryType() => typeof(LlamaCppServiceDescriptor);

    protected override string? ReadExplicitConfiguration() =>
        _configuration.GetConnectionString("LlamaCpp");

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        OpenAiCompatibleAdapterBase.Ask(ProbeHttp(new Uri(route)), route, LlamaCppAdapter.Profile, ct);
}
