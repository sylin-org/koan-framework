using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LMStudio.Discovery;

internal sealed class LMStudioDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<LMStudioDiscoveryAdapter> logger)
    : OpenAiCompatibleDiscoveryAdapterBase(configuration, logger, "LMStudio")
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["lm-studio"];

    protected override Type GetFactoryType() => typeof(LMStudioServiceDescriptor);
}
