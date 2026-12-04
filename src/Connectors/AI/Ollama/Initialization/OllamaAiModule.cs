using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Koan.AI.Connector.Ollama.Options;
using Koan.AI.Connector.Ollama.Discovery;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Nodes;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;

namespace Koan.AI.Connector.Ollama.Initialization;

public sealed class OllamaAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OllamaOptions>(Infrastructure.Constants.Section);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, OllamaDiscoveryAdapter>());
        services.AddAiProvider(sp => new OllamaAdapter(
            sp.GetRequiredService<AdapterGraph>(),
            sp.GetRequiredService<IOptionsMonitor<OllamaOptions>>().CurrentValue,
            AiRetryOptions.Resolve(sp),
            sp.GetService<IConfiguration>()));
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
        => module.Describe(Version);
}
