using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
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
    /// Registers <typeparamref name="TProvider"/> as an AI source (Ai§5, T10): the one call a connector module makes.
    /// The layer's compose step reads its profile at startup, gates it, elects it and declares its node; the module
    /// writes no activation code. An application's own earlier registration of <typeparamref name="TProvider"/> is the
    /// instance used (a test's scripted adapter); the source is registered once either way.
    /// </summary>
    public static IServiceCollection AddAiProvider<TProvider>(
        this IServiceCollection services,
        Func<IServiceProvider, TProvider> create)
        where TProvider : class, IAiProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.TryAddSingleton(create);
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(IAiProvider) &&
                                               ReferenceEquals(descriptor.ImplementationFactory, Source<TProvider>.Of)))
        {
            services.AddSingleton(Source<TProvider>.Of);
        }

        return services;
    }

    // One forwarding factory per adapter type, so a second registration recognises the first.
    private static class Source<TProvider> where TProvider : class, IAiProvider
    {
        public static readonly Func<IServiceProvider, IAiProvider> Of = static sp => sp.GetRequiredService<TProvider>();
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
