using System;
using System.Collections.Generic;
using System.Linq;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Infrastructure;
using Koan.AI.Pillars;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.AI.Initialization;

[ProvidesCapability("koan.ai")]
public sealed class AiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        AiPillarManifest.EnsureRegistered();

        var catalog = new AiCompositionCatalog(
            KoanRegistry.GetAiConfigurations(services),
            KoanRegistry.GetAiPlaybooks(services));
        catalog.ApplyConfigurations();

        services.AddAi();
        services.Replace(ServiceDescriptor.Singleton(catalog));
        services.TryAddSingleton<AiSourceComposition>();
        services.TryAddSingleton<AiProvenancePublisher>();
    }

    public override async Task Start(IServiceProvider services, CancellationToken ct)
    {
        services.GetService<AiCompositionCatalog>()?.ApplyConfigurations();
        await services.GetRequiredService<AiSourceComposition>()
            .Compose(ct)
            .ConfigureAwait(false);

        await services.GetRequiredService<AiProvenancePublisher>()
            .PublishStartup(ct)
            .ConfigureAwait(false);
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        var configuration = cfg ?? new ConfigurationBuilder().Build();
        var defaults = new AiOptions();

        var autoDiscoveryOption = Configuration.ReadWithSource(configuration, ConfigurationConstants.FullKey(ConfigurationConstants.Keys.AutoDiscoveryEnabled), defaults.AutoDiscoveryEnabled);
        var allowNonDevOption = Configuration.ReadWithSource(configuration, ConfigurationConstants.FullKey(ConfigurationConstants.Keys.AllowDiscoveryInNonDev), defaults.AllowDiscoveryInNonDev);
        var policyOption = Configuration.ReadWithSource(configuration, ConfigurationConstants.FullKey(ConfigurationConstants.Keys.DefaultPolicy), defaults.DefaultPolicy);

        module.PublishConfigValue(KoanAiProvenanceItems.AutoDiscoveryEnabled, autoDiscoveryOption);
        module.PublishConfigValue(KoanAiProvenanceItems.AllowDiscoveryOutsideDevelopment, allowNonDevOption);
        module.PublishConfigValue(KoanAiProvenanceItems.DefaultRoutingPolicy, policyOption);

        var retryDefaults = new AiRetryOptions();
        module.PublishConfigValue(
            KoanAiProvenanceItems.RetryEnabled,
            Configuration.ReadWithSource(configuration, ConfigurationConstants.Retry.Enabled, retryDefaults.Enabled));
        module.PublishConfigValue(
            KoanAiProvenanceItems.RetryMaxAttempts,
            Configuration.ReadWithSource(configuration, ConfigurationConstants.Retry.MaxAttempts, retryDefaults.MaxAttempts));
        module.PublishConfigValue(
            KoanAiProvenanceItems.RetryMaxDelaySeconds,
            Configuration.ReadWithSource(configuration, ConfigurationConstants.Retry.MaxDelaySeconds, retryDefaults.MaxDelaySeconds));

        DescribeCategoryRouting(module, configuration);
        DescribeActiveRecipe(module, configuration);

        module.AddNote("AI pipeline registered via Microsoft.Extensions.AI (default chat + embeddings bridged to existing adapters).");
    }

    private static void DescribeCategoryRouting(ProvenanceModuleWriter module, IConfiguration configuration)
    {
        var categories = new[] { "Chat", "Embed", "Ocr" };
        var routingDetails = new List<string>();

        foreach (var category in categories)
        {
            var model = configuration[ConfigurationConstants.Category.Model(category)];
            var via = configuration[ConfigurationConstants.Category.Via(category)];

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(model)) parts.Add($"model={model}");
            if (!string.IsNullOrWhiteSpace(via)) parts.Add($"via={via}");

            if (parts.Count > 0)
            {
                routingDetails.Add($"{category}: {string.Join(", ", parts)}");
            }
        }

        if (routingDetails.Count > 0)
        {
            module.SetSetting(KoanAiProvenanceItems.CategoryRouting.Key, builder =>
            {
                builder
                    .Label(KoanAiProvenanceItems.CategoryRouting.Label)
                    .Description(KoanAiProvenanceItems.CategoryRouting.Description)
                    .Value(string.Join("; ", routingDetails))
                    .Source(ProvenanceSettingSource.AppSettings, "Koan:Ai:{Category}")
                    .State(ProvenanceSettingState.Configured);
            });
        }
    }

    private static void DescribeActiveRecipe(ProvenanceModuleWriter module, IConfiguration configuration)
    {
        var recipeName = configuration[ConfigurationConstants.Recipe.ActiveRecipe];
        if (string.IsNullOrWhiteSpace(recipeName))
            return;

        var section = configuration.GetSection(ConfigurationConstants.Recipe.ForRecipe(recipeName));
        var bindings = section.Exists()
            ? section.GetChildren()
                .Where(c => !string.IsNullOrWhiteSpace(c.Value))
                .Select(c => $"{c.Key}={c.Value}")
                .ToArray()
            : [];

        module.SetSetting(KoanAiProvenanceItems.ActiveRecipe.Key, builder =>
        {
            builder
                .Label(KoanAiProvenanceItems.ActiveRecipe.Label)
                .Description(KoanAiProvenanceItems.ActiveRecipe.Description)
                .Value(bindings.Length > 0
                    ? $"{recipeName} ({string.Join(", ", bindings)})"
                    : $"{recipeName} (no bindings found)")
                .Source(ProvenanceSettingSource.AppSettings, "Koan:Ai:ActiveRecipe")
                .State(bindings.Length > 0
                    ? ProvenanceSettingState.Configured
                    : ProvenanceSettingState.Unknown);
        });
    }

}

