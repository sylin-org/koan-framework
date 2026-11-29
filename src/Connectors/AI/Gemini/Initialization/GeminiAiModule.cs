using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Providers;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Core.Semantics.Contributions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Gemini.Initialization;

public sealed class GeminiAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<GeminiOptions>(Constants.Section);
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
            var timeoutSeconds = options.RequestTimeoutSeconds > 0
                ? options.RequestTimeoutSeconds
                : Constants.Defaults.RequestTimeoutSeconds;
            return new GeminiAdapter(
                AiHttpClientFactory.Create(sp, TimeSpan.FromSeconds(timeoutSeconds)),
                sp.GetRequiredService<ILogger<GeminiAdapter>>(),
                options,
                AiHttpClientFactory.ResolveRetryOptions(sp),
                AiHttpClientFactory.ResolveTimeProvider(sp));
        });
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
            return new GeminiCliAdapter(
                sp.GetRequiredService<ILogger<GeminiCliAdapter>>(),
                options,
                sp.GetService<ICliProcessRunner>());
        });
    }

    public void Contribute(AiProviderContributionTarget target)
    {
        target.Add<GeminiAdapterContributor>(Constants.Adapter.Type);
        target.Add<GeminiCliAdapterContributor>(Constants.Cli.Type);
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env) =>
        module.Describe(Version);
}
