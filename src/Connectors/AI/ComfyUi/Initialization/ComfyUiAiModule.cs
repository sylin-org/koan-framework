using Koan.AI.Connector.ComfyUi.Discovery;
using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.ComfyUi.Initialization;

public sealed class ComfyUiAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<ComfyUiOptions>(Constants.Section);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, ComfyUiDiscoveryAdapter>());
        services.AddAiProvider(sp => new ComfyUiAdapter(
            sp.GetRequiredService<Core.Nodes.AdapterGraph>(),
            sp.GetRequiredService<IOptionsMonitor<ComfyUiOptions>>().CurrentValue,
            AiRetryOptions.Resolve(sp),
            sp.GetService<IConfiguration>()));
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env) =>
        module.Describe(Version);
}
