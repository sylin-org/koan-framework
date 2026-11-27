using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Providers;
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

namespace Koan.AI.Connector.OpenAI.Initialization;

[ProvidesCapability("koan.ai.provider.openai")]
public sealed class OpenAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OpenAiOptions>(Constants.Section);
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
            var timeoutSeconds = options.RequestTimeoutSeconds > 0
                ? options.RequestTimeoutSeconds
                : Constants.Defaults.RequestTimeoutSeconds;

            return new OpenAiAdapter(
                new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) },
                sp.GetRequiredService<ILogger<OpenAiAdapter>>(),
                options);
        });
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
            return new OpenAiCliAdapter(
                sp.GetRequiredService<ILogger<OpenAiCliAdapter>>(),
                options,
                sp.GetService<ICliProcessRunner>());
        });
    }

    public void Contribute(AiProviderContributionTarget target)
    {
        target.Add<OpenAiAdapterContributor>(Constants.Adapter.Type);
        target.Add<OpenAiCliAdapterContributor>(Constants.Cli.Type);
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration cfg,
        IHostEnvironment env) =>
        module.Describe(Version);
}
