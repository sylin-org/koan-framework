using Koan.AI.Connector.ComfyUi.Discovery;
using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Koan.Core.Semantics.Contributions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.ComfyUi.Initialization;

public sealed class ComfyUiAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<ComfyUiOptions>(Constants.Section);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, ComfyUiDiscoveryAdapter>());
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<ComfyUiOptions>>().CurrentValue;
            var timeoutSeconds = options.TimeoutSeconds > 0
                ? options.TimeoutSeconds
                : Constants.Defaults.TimeoutSeconds;
            return new ComfyUiAdapter(
                new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) },
                sp.GetRequiredService<ILogger<ComfyUiAdapter>>(),
                options);
        });
    }

    public void Contribute(AiProviderContributionTarget target) =>
        target.Add<ComfyUiAdapterContributor>(Constants.Adapter.Type);

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env) =>
        module.Describe(Version);
}
