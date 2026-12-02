using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Health;
using Koan.AI.Infrastructure;
using Koan.AI.Pipeline;
using Koan.AI.Resilience;
using Koan.AI.Sources;
using Koan.Core;
using Koan.Core.Modules;

namespace Koan.AI;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAi(this IServiceCollection services, IConfiguration? config = null)
    {
        // Register options
        if (config is not null)
        {
            services.AddKoanOptions<AiOptions>(config, ConfigurationConstants.Section);
            services.AddKoanOptions<AiRetryOptions>(config, ConfigurationConstants.Retry.Section);
        }
        else
        {
            services.AddKoanOptions<AiOptions>(ConfigurationConstants.Section);
            services.AddKoanOptions<AiRetryOptions>(ConfigurationConstants.Retry.Section);
        }

        // Register source registry (ADR-0015: No group registry - sources contain members)
        services.TryAddSingleton<IAiSourceRegistry>(sp =>
        {
            var registry = new AiSourceRegistry();
            var configuration = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetService<ILogger<AiSourceRegistry>>();
            registry.DiscoverFromConfiguration(configuration, logger);
            return registry;
        });
        services.TryAddSingleton<IAiSourceRuntimeRegistry>(sp =>
            sp.GetRequiredService<IAiSourceRegistry>() as IAiSourceRuntimeRegistry
            ?? throw new InvalidOperationException(
                "IAiSourceControl requires a revision-aware AI source registry. " +
                "Use Koan's AiSourceRegistry or implement the internal runtime contract."));
        services.TryAddSingleton<AiProvenancePublisher>();
        services.TryAddSingleton<IAiSourceControl, AiSourceControl>();

        // ADR-0015 Phase 5: Background health monitoring
        services.AddHttpClient("KoanAiHealthProbe");
        services.AddHostedService<AiSourceHealthMonitor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, AiSourcesHealthContributor>());

        // Register infrastructure
        services.TryAddSingleton<IAiEndpointCatalog, AiEndpointCatalog>();
        services.TryAddSingleton<InMemoryAdapterRegistry>();
        services.TryAddSingleton<IAiAdapterRegistry>(sp => sp.GetRequiredService<InMemoryAdapterRegistry>());
        services.TryAddSingleton<IAiRecipeProvider>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetService<ILogger<AiRecipeProvider>>();
            return new AiRecipeProvider(configuration, logger);
        });
        services.TryAddSingleton(sp => new AiCategoryRouter(
            sp.GetRequiredService<IAiAdapterRegistry>(),
            sp.GetRequiredService<IAiSourceRegistry>(),
            sp.GetRequiredService<IOptions<AiOptions>>(),
            sp.GetService<IAiRecipeProvider>(),
            sp.GetService<IAiModelAdvisor>(),
            sp.GetService<ILogger<AiCategoryRouter>>(),
            sp.GetService<IAiEndpointCatalog>()));

        services.TryAddSingleton<IChatClient, AdapterBackedChatClient>();
        services.TryAddSingleton<IEmbeddingGenerator<string, Embedding<float>>, AdapterBackedEmbeddingGenerator>();
        services.TryAddSingleton<KoanAiPipeline>();
        services.TryAddSingleton<IAiPipeline>(sp =>
        {
            IAiPipeline inner = sp.GetRequiredService<KoanAiPipeline>();
            var middlewares = sp.GetServices<IAiMiddleware>().ToArray();
            return middlewares.Length == 0
                ? inner
                : new MiddlewareAiPipeline(inner, middlewares);
        });

        return services;
    }

    /// <summary>
    /// Registers an <see cref="IAiMiddleware"/> into the AI pipeline in registration order
    /// (first registered is outermost) without displacing built-in caching, tracing, or routing.
    /// </summary>
    public static IServiceCollection AddAiMiddleware<TMiddleware>(this IServiceCollection services)
        where TMiddleware : class, IAiMiddleware
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiMiddleware, TMiddleware>());
        return services;
    }
}
