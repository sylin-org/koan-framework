using Koan.AI.Connector.LMStudio.Discovery;
using Koan.AI.Connector.LMStudio.Infrastructure;
using Koan.AI.Connector.LMStudio.Options;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Semantics.Contributions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.LMStudio.Initialization;

public sealed class LMStudioAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<LMStudioOptions>(Constants.Section);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, LMStudioDiscoveryAdapter>());
        services.TryAddSingleton(sp => new LMStudioAdapter(
            new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(
                    sp.GetRequiredService<IOptionsMonitor<LMStudioOptions>>()
                        .CurrentValue.RequestTimeoutSeconds)
            },
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LMStudioAdapter>>(),
            sp.GetRequiredService<Core.Nodes.AdapterGraph>(),
            sp.GetRequiredService<IOptionsMonitor<LMStudioOptions>>().CurrentValue,
            // Required for host readiness only when the AI pillar elects it; the AI rebuild makes election the source.
            string.Equals(
                global::Koan.Core.KoanProviderPreferences.Get(sp.GetService<IConfiguration>(), "Ai"),
                Constants.Adapter.Type,
                StringComparison.OrdinalIgnoreCase)));
    }

    public void Contribute(AiProviderContributionTarget target) =>
        target.Add<LMStudioAdapterContributor>(Constants.Adapter.Type);

    public override void Report(
        Core.Provenance.ProvenanceModuleWriter module,
        IConfiguration cfg,
        Microsoft.Extensions.Hosting.IHostEnvironment env) =>
        module.Describe(Version);
}
