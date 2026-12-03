using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Infrastructure;
using Koan.Core.Http;
using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LMStudio.Discovery;

internal sealed class LMStudioDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<LMStudioDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["lm-studio"];

    protected override Type GetFactoryType() => typeof(LMStudioServiceDescriptor);

    protected override string? ReadExplicitConfiguration() =>
        _configuration.GetConnectionString("LMStudio");

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        OpenAiCompatibleAdapterBase.Ask(ProbeHttp(new Uri(route)), route, LMStudioAdapter.Profile, ct);
}
