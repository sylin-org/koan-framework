using Koan.Core.Hosting.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.Core;

/// <summary>Registers a periodic worker behind the host's worker switch (<c>Koan:BackgroundServices:Enabled</c>).</summary>
public static class KoanWorkerServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TWorker"/> as a periodic worker: a singleton (so it stays drivable directly) that
    /// starts with the host only while the host's workers are on. A loop that delivers or serves work is registered as an
    /// ordinary hosted service instead.
    /// </summary>
    public static IServiceCollection AddKoanWorker<TWorker>(this IServiceCollection services)
        where TWorker : class, IHostedService
    {
        services.TryAddSingleton<TWorker>();
        return services.AddGate<TWorker>();
    }

    /// <summary>Registers <typeparamref name="TWorker"/> as a periodic worker built by <paramref name="factory"/>.</summary>
    public static IServiceCollection AddKoanWorker<TWorker>(this IServiceCollection services, Func<IServiceProvider, TWorker> factory)
        where TWorker : class, IHostedService
    {
        ArgumentNullException.ThrowIfNull(factory);
        services.TryAddSingleton(factory);
        return services.AddGate<TWorker>();
    }

    private static IServiceCollection AddGate<TWorker>(this IServiceCollection services)
        where TWorker : class, IHostedService
    {
        services.AddOptions();
        var before = services.Count;
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KoanWorkerGate<TWorker>>());
        if (services.Count > before)
            services.AddSingleton(new KoanWorkerDeclaration(typeof(TWorker).Name));
        return services;
    }
}
