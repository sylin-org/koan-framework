using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.OpenAI.Initialization;

[ProvidesCapability("koan.ai.provider.openai")]
public sealed class OpenAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OpenAiOptions>(Constants.Section);
        services.AddKoanOptions<GlmOptions>(Constants.Glm.Section);
        services.AddAiProvider(sp =>
        {
            var options = EffectiveOptions(sp);
            return new OpenAiAdapter(
                OpenAiAdapter.CreateHttp(
                    options,
                    OpenAiWireDialect.OpenAi,
                    AiRetryOptions.Resolve(sp),
                    sp.GetRequiredService<TimeProvider>()),
                sp.GetRequiredService<ILogger<OpenAiAdapter>>(),
                options);
        });
        // Only an endpoint that documents /embeddings gets the GLM adapter that embeds.
        services.AddAiProvider<GlmAdapter>(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GlmOptions>>().CurrentValue;
            var http = GlmAdapter.CreateHttp(
                options,
                AiRetryOptions.Resolve(sp),
                sp.GetRequiredService<TimeProvider>());
            var logger = sp.GetRequiredService<ILogger<GlmAdapter>>();
            return OpenAiWireDialect.DocumentsEmbeddings(options.BaseUrl)
                ? new GlmEmbeddingAdapter(http, logger, options)
                : new GlmAdapter(http, logger, options);
        });
        services.AddAiProvider(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
            return new OpenAiCliAdapter(options, sp.GetService<ICliProcessRunner>());
        });
    }

    /// <summary>The bound options, calling the <c>ConnectionStrings:OpenAI</c> endpoint when one is configured.</summary>
    private static OpenAiOptions EffectiveOptions(IServiceProvider sp)
    {
        var options = sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
        var connection = sp.GetService<IConfiguration>()?.GetConnectionString(Constants.Configuration.ConnectionStringName);
        return string.IsNullOrWhiteSpace(connection) ? options : options.WithBaseUrl(connection.Trim());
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
