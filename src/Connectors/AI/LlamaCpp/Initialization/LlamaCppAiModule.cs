using Koan.AI.Connector.LlamaCpp.Discovery;
using Koan.AI.Connector.LlamaCpp.Infrastructure;
using Koan.AI.Connector.LlamaCpp.Options;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.LlamaCpp.Initialization;

public sealed class LlamaCppAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<LlamaCppOptions>(Constants.Section);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, LlamaCppDiscoveryAdapter>());
        services.AddAiProvider(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<LlamaCppOptions>>().CurrentValue;
            return new LlamaCppAdapter(
                sp.GetRequiredService<ILogger<LlamaCppAdapter>>(),
                sp.GetRequiredService<Core.Nodes.AdapterGraph>(),
                options,
                OpenAiCompatibleAdapterBase.Route(LlamaCppAdapter.Profile, options, sp.GetService<IConfiguration>()),
                AiRetryOptions.Resolve(sp));
        });
    }

    public override void Report(
        Core.Provenance.ProvenanceModuleWriter module,
        IConfiguration cfg,
        Microsoft.Extensions.Hosting.IHostEnvironment env) =>
        module.Describe(Version);
}
