using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Nodes;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.OpenAI.Initialization;

[ProvidesCapability("koan.ai.provider.openai")]
public sealed class OpenAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OpenAiOptions>(Constants.Section);
        services.AddKoanOptions<GlmOptions>(Constants.Glm.Section);
        services.AddKoanOptions<OpenAiCliOptions>(Constants.Cli.Section);
        services.AddAiProvider(sp => new OpenAiAdapter(
            EffectiveOptions(sp), AiRetryOptions.Resolve(sp), sp.GetRequiredService<AdapterGraph>()));
        services.AddAiProvider(sp => GlmAdapter.Create(
            sp.GetRequiredService<IOptionsMonitor<GlmOptions>>().CurrentValue,
            AiRetryOptions.Resolve(sp),
            sp.GetRequiredService<AdapterGraph>()));
        // The CLI runs on the vendor's key when one is configured.
        services.AddAiProvider(sp => new OpenAiCliAdapter(
            sp.GetRequiredService<IOptionsMonitor<OpenAiCliOptions>>().CurrentValue,
            sp.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue.ApiKey,
            sp.GetService<ICliProcessRunner>(),
            AiCliOptions.Resolve(sp)));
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

        // Only the name of the credential source is published, never the key: the source the node's own resolver finds.
        var configuredKey = Configuration.ReadWithSource(cfg, Constants.Glm.ApiKeyConfigurationKey, string.Empty);
        GlmDialect.Credential(configuredKey.Value).TryResolve(cfg, out _, out var source);
        module.PublishConfigValue(
            GlmProvenanceItems.CredentialSource,
            configuredKey,
            displayOverride: source ?? Constants.Glm.CredentialSourceNone,
            sanitizeOverride: false);
    }
}
