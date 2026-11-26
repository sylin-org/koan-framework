using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LlamaCpp.Discovery;

internal sealed class LlamaCppDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<LlamaCppDiscoveryAdapter> logger)
    : OpenAiCompatibleDiscoveryAdapterBase(configuration, logger, "LlamaCpp")
{
    public override string ServiceName => Constants.Adapter.Type;
    public override string[] Aliases => ["llama-cpp", "llama-server"];

    protected override Type GetFactoryType() => typeof(LlamaCppServiceDescriptor);
}
