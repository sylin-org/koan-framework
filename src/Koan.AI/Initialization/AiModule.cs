using System;
using System.Collections.Generic;
using System.Linq;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Infrastructure;
using Koan.AI.Pillars;
using Koan.AI.Providers;
using Koan.AI.Resilience;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Provenance;
using Koan.Core.Semantics.Contributions;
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

        var planBuilder = new AiProviderPlanBuilder();
        if (services.Any(static d => d.ServiceType == typeof(InMemoryAiProviderActivator)))
        {
            planBuilder.ForOwner("Koan.AI.Testing")
                .Add<InMemoryAiProviderActivator>(InMemoryAiAdapter.ProviderId);
        }

        SemanticContributionPlans.Schedule<AiProviderContributionTarget, AiProviderPlan>(
            services,
            planBuilder.ForOwner,
            planBuilder.Build,
            static (collection, plan) =>
            {
                var finalPlan = plan;
                if (collection.Any(static d => d.ServiceType == typeof(InMemoryAiProviderActivator)) &&
                    !finalPlan.Providers.Any(static p => string.Equals(p.Id, InMemoryAiAdapter.ProviderId, StringComparison.OrdinalIgnoreCase)))
                {
                    finalPlan = new AiProviderPlan(finalPlan.Providers.Add(
                        new AiProviderRegistration("Koan.AI.Testing", InMemoryAiAdapter.ProviderId, typeof(InMemoryAiProviderActivator))));
                }

                collection.Replace(ServiceDescriptor.Singleton(finalPlan));
                foreach (var provider in finalPlan.Providers)
                {
                    collection.TryAdd(ServiceDescriptor.Singleton(provider.ActivatorType, provider.ActivatorType));
                }
            });

        var catalog = new AiCompositionCatalog(
            KoanRegistry.GetAiConfigurations(services),
            KoanRegistry.GetAiPlaybooks(services));
        catalog.ApplyConfigurations();

        services.TryAddSingleton(AiProviderPlan.Empty);
        services.AddAi();
        services.Replace(ServiceDescriptor.Singleton(catalog));
        services.TryAddSingleton<AiProviderPlanInitializer>();
        services.TryAddSingleton<AiProvenancePublisher>();
    }

    public override async Task Start(IServiceProvider services, CancellationToken ct)
    {
        services.GetService<AiCompositionCatalog>()?.ApplyConfigurations();
        await services.GetRequiredService<AiProviderPlanInitializer>()
            .Initialize(ct)
            .ConfigureAwait(false);

        ApplyConfiguredProviderSelections(services);

        await services.GetRequiredService<AiProvenancePublisher>()
            .PublishStartup(ct)
            .ConfigureAwait(false);
    }

    private static void ApplyConfiguredProviderSelections(IServiceProvider services)
    {
        var cfg = services.GetService<IConfiguration>();
        if (cfg is null)
        {
            return;
        }

        using var scope = AppHost.PushScope(services);

        var defaultAi = cfg["Koan:Providers:Ai"] ?? cfg["Koan:Ai:Provider"];
        if (!string.IsNullOrWhiteSpace(defaultAi))
        {
            Ai.Sources.Select(defaultAi.Trim());
        }

        // Collect verb-namespaced overrides from lowest to highest precedence:
        // Koan:Ai:Providers:<Verb> -> Koan:Providers:Ai:<Verb> -> Koan:Providers:Ai.<Verb>
        var verbSelections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var child in cfg.GetSection("Koan:Ai:Providers").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                verbSelections[AiCapabilityAliases.Normalize(child.Key)] = child.Value.Trim();
            }
        }

        var providersSection = cfg.GetSection("Koan:Providers");
        foreach (var child in providersSection.GetSection("Ai").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                verbSelections[AiCapabilityAliases.Normalize(child.Key)] = child.Value.Trim();
            }
        }

        foreach (var child in providersSection.GetChildren())
        {
            if (child.Key.StartsWith("Ai.", StringComparison.OrdinalIgnoreCase) &&
                child.Key.Length > 3 &&
                !string.IsNullOrWhiteSpace(child.Value))
            {
                var verb = child.Key[3..];
                verbSelections[AiCapabilityAliases.Normalize(verb)] = child.Value.Trim();
            }
        }

        foreach (var (verb, provider) in verbSelections)
        {
            Ai.Sources.Select(provider, verb);
        }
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

        DescribeConfiguredSources(module, configuration);
        DescribeCategoryRouting(module, configuration);
        DescribeActiveRecipe(module, configuration);

        module.AddNote("AI pipeline registered via Microsoft.Extensions.AI (default chat + embeddings bridged to existing adapters).");
    }

    private static void DescribeConfiguredSources(ProvenanceModuleWriter module, IConfiguration configuration)
    {
        var sourcesSection = configuration.GetSection(ConfigurationConstants.Sources.Section);
        var configuredSources = sourcesSection.Exists()
            ? sourcesSection.GetChildren().Select(c => c.Key).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray()
            : [];

        if (configuredSources.Length > 0)
        {
            module.SetSetting(KoanAiProvenanceItems.ConfiguredSources.Key, builder =>
            {
                builder
                    .Label(KoanAiProvenanceItems.ConfiguredSources.Label)
                    .Description(KoanAiProvenanceItems.ConfiguredSources.Description)
                    .Value(string.Join(", ", configuredSources))
                    .Source(ProvenanceSettingSource.AppSettings, ConfigurationConstants.Sources.Section)
                    .State(ProvenanceSettingState.Configured);
            });

            var details = new List<string>(configuredSources.Length);
            foreach (var child in sourcesSection.GetChildren())
            {
                var name = child.Key;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var provider = child["Provider"] ?? "";
                var policy = child["Policy"] ?? "Fallback";
                int members = 0;
                if (!string.IsNullOrWhiteSpace(provider))
                {
                    members = child.GetSection(provider).GetSection("Urls").Get<string[]>()?.Length ?? 0;
                }
                details.Add($"{name} → provider={provider switch { null or "" => "(missing provider)", var p => p }}, policy={policy}, members={members}");
            }

            if (details.Count > 0)
            {
                module.AddNote("Configured AI sources: " + string.Join("; ", details));
            }
        }
        else
        {
            module.SetSetting(KoanAiProvenanceItems.ConfiguredSources.Key, builder =>
            {
                builder
                    .Label(KoanAiProvenanceItems.ConfiguredSources.Label)
                    .Description(KoanAiProvenanceItems.ConfiguredSources.Description)
                    .Value("(auto-discovery)")
                    .Source(ProvenanceSettingSource.Auto)
                    .State(ProvenanceSettingState.Default);
            });
        }
    }

    private static void DescribeCategoryRouting(ProvenanceModuleWriter module, IConfiguration configuration)
    {
        var categories = new[] { "Chat", "Embed", "Ocr" };
        var routingDetails = new List<string>();

        foreach (var category in categories)
        {
            var source = configuration[ConfigurationConstants.Category.Source(category)];
            var model = configuration[ConfigurationConstants.Category.Model(category)];
            var via = configuration[ConfigurationConstants.Category.Via(category)];

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(source)) parts.Add($"source={source}");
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

