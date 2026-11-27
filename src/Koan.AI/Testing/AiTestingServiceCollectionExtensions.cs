using Koan.AI.Providers;
using Koan.AI.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.AI;

public static class AiTestingServiceCollectionExtensions
{
    public static IServiceCollection AddInMemoryAi(
        this IServiceCollection services,
        Action<InMemoryAiBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var existingBuilder = services
            .Select(static d => d.ImplementationInstance)
            .OfType<InMemoryAiBuilder>()
            .FirstOrDefault();

        var builder = existingBuilder ?? new InMemoryAiBuilder();
        if (existingBuilder is null)
        {
            services.AddSingleton(builder);
        }

        configure?.Invoke(builder);

        services.TryAddSingleton(sp => new InMemoryAiAdapter(sp.GetRequiredService<InMemoryAiBuilder>()));
        services.TryAddSingleton<InMemoryAiProviderActivator>();

        // If AddKoan() / AiModule.Register already froze AiProviderPlan (e.g. KoanTestHost.StartAsync),
        // append "inmemory-ai" cleanly before AiProviderPlanInitializer compiles the registry.
        var existingPlanDescriptor = services.FirstOrDefault(static d => d.ServiceType == typeof(AiProviderPlan));
        if (existingPlanDescriptor?.ImplementationInstance is AiProviderPlan existingPlan &&
            !existingPlan.Providers.Any(static p => string.Equals(p.Id, InMemoryAiAdapter.ProviderId, StringComparison.OrdinalIgnoreCase)))
        {
            var updated = new AiProviderPlan(existingPlan.Providers.Add(
                new AiProviderRegistration("Koan.AI.Testing", InMemoryAiAdapter.ProviderId, typeof(InMemoryAiProviderActivator))));
            services.Replace(ServiceDescriptor.Singleton(updated));
        }

        return services;
    }
}
