using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.AI.Cli;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Infrastructure;
using Koan.AI.Pipeline;
using Koan.AI.Resilience;
using Koan.AI.Routing;
using Koan.Core.Nodes;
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
            services.AddKoanOptions<AiCliOptions>(config, AiCliOptions.SectionPath);
        }
        else
        {
            services.AddKoanOptions<AiOptions>(ConfigurationConstants.Section);
            services.AddKoanOptions<AiRetryOptions>(ConfigurationConstants.Retry.Section);
            services.AddKoanOptions<AiCliOptions>(AiCliOptions.SectionPath);
        }

        services.TryAddSingleton<AiProvenancePublisher>();
        services.TryAddSingleton<AiPlaybook.RunMemory>();

        // Register infrastructure
        services.TryAddSingleton<AiElection>();
        services.TryAddSingleton<IAiRecipeProvider>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetService<ILogger<AiRecipeProvider>>();
            return new AiRecipeProvider(configuration, logger);
        });
        services.TryAddSingleton(sp => new AiCategoryRouter(
            sp.GetRequiredService<AdapterGraph>(),
            sp.GetRequiredService<AiElection>(),
            sp.GetRequiredService<IOptions<AiOptions>>(),
            sp.GetService<IAiRecipeProvider>(),
            sp.GetService<IAiModelAdvisor>(),
            sp.GetService<ILogger<AiCategoryRouter>>()));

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
