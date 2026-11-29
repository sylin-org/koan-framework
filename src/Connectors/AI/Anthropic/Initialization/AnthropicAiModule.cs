using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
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

namespace Koan.AI.Connector.Anthropic.Initialization;

[ProvidesCapability("koan.ai.provider.anthropic")]
public sealed class AnthropicAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<AnthropicOptions>(Constants.Section);
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<AnthropicOptions>>().CurrentValue;
            var timeoutSeconds = options.RequestTimeoutSeconds > 0
                ? options.RequestTimeoutSeconds
                : Constants.Defaults.RequestTimeoutSeconds;

            return new AnthropicAdapter(
                AiHttpClientFactory.Create(sp, TimeSpan.FromSeconds(timeoutSeconds)),
                sp.GetRequiredService<ILogger<AnthropicAdapter>>(),
                options,
                AiHttpClientFactory.ResolveRetryOptions(sp),
                AiHttpClientFactory.ResolveTimeProvider(sp));
        });
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<AnthropicOptions>>().CurrentValue;
            return new AnthropicCliAdapter(
                sp.GetRequiredService<ILogger<AnthropicCliAdapter>>(),
                options,
                sp.GetService<ICliProcessRunner>());
        });
    }

    public void Contribute(AiProviderContributionTarget target)
    {
        target.Add<AnthropicAdapterContributor>(Constants.Adapter.Type);
        target.Add<AnthropicCliAdapterContributor>(Constants.Cli.Type);
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration cfg,
        IHostEnvironment env) =>
        module.Describe(Version);
}
