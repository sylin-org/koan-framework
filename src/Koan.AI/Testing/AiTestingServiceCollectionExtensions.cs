using Koan.AI.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.AI;

public static class AiTestingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the in-memory AI double and elects it as configuration does: <c>Koan:Providers:Ai</c> names it, from an
    /// in-memory configuration source beneath the host's own, so a source the test configures still wins.
    /// </summary>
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
            Elect(services);
        }

        configure?.Invoke(builder);

        services.AddAiProvider(static sp => new InMemoryAiAdapter(sp.GetRequiredService<InMemoryAiBuilder>()));

        return services;
    }

    // The host's configuration, chained over one in-memory source that names the double: the host's keys keep their
    // precedence, and the double is elected wherever nothing else is configured.
    private static void Elect(IServiceCollection services)
    {
        var host = services.LastOrDefault(static descriptor => descriptor.ServiceType == typeof(IConfiguration));
        var election = new Dictionary<string, string?> { ["Koan:Providers:Ai"] = InMemoryAiAdapter.ProviderId };
        services.Add(ServiceDescriptor.Singleton<IConfiguration>(sp =>
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(election);
            if (host is not null) configuration.AddConfiguration(Resolve(host, sp), shouldDisposeConfiguration: false);
            return configuration.Build();
        }));
    }

    private static IConfiguration Resolve(ServiceDescriptor descriptor, IServiceProvider services)
        => (IConfiguration)(descriptor.ImplementationInstance
                            ?? descriptor.ImplementationFactory?.Invoke(services)
                            ?? ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType!));
}
