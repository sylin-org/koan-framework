using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Orchestration.Composition;
using Koan.Core.Semantics;

namespace Koan.Core.Orchestration;

/// <summary>
/// Core-owned service-discovery registration and provenance.
/// </summary>
internal static class ServiceDiscoveryBootstrap
{
    public static void Register(IServiceCollection services)
    {
        var planBuilder = new ServiceDiscoveryPlanBuilder();
        SemanticCompositionSession.GetOrCreate(services).ScheduleContributions<
            DiscoveryContributionTarget,
            ServiceDiscoveryPlan>(
            owner => planBuilder.ForOwner(owner.Value),
            planBuilder.Build,
            static (collection, plan) =>
            {
                collection.Replace(ServiceDescriptor.Singleton(plan));
                foreach (var source in plan.Sources)
                {
                    collection.TryAdd(ServiceDescriptor.Singleton(source.SourceType, source.SourceType));
                }
            });

        services.TryAddSingleton(ServiceDiscoveryPlan.Empty);
        services.TryAddSingleton(provider => new ServiceDiscoveryRuntime(
            provider,
            provider.GetRequiredService<ServiceDiscoveryPlan>()));

        services.TryAddSingleton<IServiceDiscoveryCoordinator, ServiceDiscoveryCoordinator>();
    }

    /// <summary>
    /// Registers the discovered <see cref="IServiceDiscoveryAdapter"/> implementations belonging to active modules.
    /// </summary>
    public static void RegisterDiscovered(
        IServiceCollection services,
        IEnumerable<KoanRegistry.ServiceDiscoveryAdapterDescriptor> adapters)
    {
        foreach (var adapter in adapters)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IServiceDiscoveryAdapter), adapter.ServiceType));
        }
    }

    public static void Report(Koan.Core.Provenance.ProvenanceModuleWriter module)
    {
        var adapters = KoanRegistry.GetServiceDiscoveryAdapters();

        module.AddNote($"ServiceDiscoveryAdapters: {adapters.Length}");

        foreach (var adapter in adapters)
        {
            module.AddNote($"  • {adapter.ServiceType.Name}");
        }
    }
}
