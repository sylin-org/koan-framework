using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Nodes;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Gemini.Initialization;

public sealed class GeminiAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<GeminiOptions>(Constants.Section);
        services.AddKoanOptions<GeminiCliOptions>(Constants.Cli.Section);
        services.AddKoanOptions<AgyOptions>(Constants.Agy.Section);
        services.AddAiProvider(sp => new GeminiAdapter(
            sp.GetRequiredService<AdapterGraph>(),
            sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue,
            AiRetryOptions.Resolve(sp)));
        // Each CLI runs on the vendor's key when one is configured.
        services.AddAiProvider(sp => new GeminiCliAdapter(
            sp.GetRequiredService<IOptionsMonitor<GeminiCliOptions>>().CurrentValue,
            sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue.ApiKey,
            sp.GetService<ICliProcessRunner>(),
            AiCliOptions.Resolve(sp)));
        services.AddAiProvider(sp => new AgyCliAdapter(
            sp.GetRequiredService<IOptionsMonitor<AgyOptions>>().CurrentValue,
            sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue.ApiKey,
            sp.GetService<ICliProcessRunner>(),
            AiCliOptions.Resolve(sp)));
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env) =>
        module.Describe(Version);
}
