using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Providers;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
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
        services.AddKoanOptions<GlmOptions>(Constants.Glm.Section);
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
            return new OpenAiAdapter(
                OpenAiAdapter.CreateHttp(
                    options,
                    OpenAiWireDialect.OpenAi,
                    AiRetryOptions.Resolve(sp),
                    sp.GetService<TimeProvider>() ?? TimeProvider.System),
                sp.GetRequiredService<ILogger<OpenAiAdapter>>(),
                options);
        });
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GlmOptions>>().CurrentValue;
            return new GlmAdapter(
                GlmAdapter.CreateHttp(
                    options,
                    AiRetryOptions.Resolve(sp),
                    sp.GetService<TimeProvider>() ?? TimeProvider.System),
                sp.GetRequiredService<ILogger<GlmAdapter>>(),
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
        target.Add<GlmAdapterContributor>(Constants.Glm.Type);
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration cfg,
        IHostEnvironment env)
    {
        module.Describe(Version);

        var defaults = new GlmOptions();
        module.PublishConfigValue(
            GlmProvenanceItems.BaseUrl,
            Configuration.ReadWithSource(cfg, Constants.Glm.BaseUrlConfigurationKey, defaults.BaseUrl));
        module.PublishConfigValue(
            GlmProvenanceItems.DefaultModel,
            Configuration.ReadWithSource(cfg, Constants.Glm.DefaultModelConfigurationKey, defaults.DefaultModel));
        module.PublishConfigValue(
            GlmProvenanceItems.VisionModel,
            Configuration.ReadWithSource(cfg, Constants.Glm.VisionModelConfigurationKey, defaults.VisionModel));
        module.PublishConfigValue(
            GlmProvenanceItems.EmbeddingModel,
            Configuration.ReadWithSource(cfg, Constants.Glm.EmbeddingModelConfigurationKey, defaults.EmbeddingModel));

        // Only the name of the credential source is published, never the key.
        var configuredKey = Configuration.ReadWithSource(cfg, Constants.Glm.ApiKeyConfigurationKey, string.Empty);
        module.PublishConfigValue(
            GlmProvenanceItems.CredentialSource,
            configuredKey,
            displayOverride: ResolveCredentialSource(configuredKey.Value),
            sanitizeOverride: false);
    }

    private static string ResolveCredentialSource(string? configuredKey)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            return Constants.Glm.ApiKeyConfigurationKey;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Constants.Glm.ApiKeyVariable)))
        {
            return Constants.Glm.ApiKeyVariable;
        }

        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Constants.Glm.ApiKeyAliasVariable))
            ? Constants.Glm.ApiKeyAliasVariable
            : Constants.Glm.CredentialSourceNone;
    }
}
