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

        services.AddAiProvider(static sp => new InMemoryAiAdapter(sp.GetRequiredService<InMemoryAiBuilder>()));

        return services;
    }
}
