using Koan.Communication.Infrastructure;
using Koan.Communication.Adapters;
using Koan.Communication.Outbox;
using Koan.Communication.Runtime;
using Koan.Communication.Signals;
using Koan.Communication.Semantics;
using Koan.Core;
using Koan.Core.Hosting.Registry;
using Koan.Core.Modules;
using Koan.Core.Scope;
using Koan.Data.Core.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Communication;

/// <summary>Registers Koan Communication and its built-in process-local Events and Transport floor.</summary>
public static class CommunicationServiceCollectionExtensions
{
    public static IServiceCollection AddKoanCommunication(
        this IServiceCollection services,
        Action<CommunicationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var firstRegistration = !services.Any(static descriptor =>
            descriptor.ServiceType == typeof(CommunicationRegistrationMarker));
        if (firstRegistration)
        {
            services.AddSingleton<CommunicationRegistrationMarker>();
            services.AddKoanOptions<CommunicationOptions>(Constants.Configuration.Section, validateOnStart: false)
                .Validate(
                    static value => value.InProcessBacklogBytes > 0,
                    $"{nameof(CommunicationOptions.InProcessBacklogBytes)} must be greater than zero.")
                .Validate(
                    static value => value.HandlerTimeout > TimeSpan.Zero
                                    && value.HandlerTimeout.TotalMilliseconds <= int.MaxValue,
                    $"{nameof(CommunicationOptions.HandlerTimeout)} must be greater than zero and at most " +
                    $"{int.MaxValue} milliseconds.")
                .Validate(
                    static value => value.MeshTolerance > TimeSpan.Zero
                                    && value.MeshTolerance <= TimeSpan.FromDays(1),
                    $"{nameof(CommunicationOptions.MeshTolerance)} must be greater than zero and at most one day.")
                .ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<
                IPostConfigureOptions<CommunicationOptions>,
                CommunicationProviderPreferencesPostConfigure>());

            EventSubscriptionRegistry.EnsureAttached(services);
            foreach (var handlerType in KoanRegistry.GetDiscoveredImplementors(typeof(IReceiveEntity), services)
                         .Concat(KoanRegistry.GetDiscoveredImplementors(typeof(IHandleEntityEvent), services))
                         .Where(static type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
                         .Distinct())
            {
                services.TryAdd(ServiceDescriptor.Scoped(handlerType, handlerType));
            }
            services.TryAddScoped(typeof(LambdaEventAdapter<,>), typeof(LambdaEventAdapter<,>));
            services.TryAddSingleton(sp =>
                CommunicationHandlerCatalog.FromDiscovery(sp.GetRequiredService<EventSubscriptionCatalog>()));

            services.TryAddSingleton<CommunicationIngress>();
            services.TryAddSingleton(static sp => MeshSignature.Resolve(
                sp.GetService<IConfiguration>(),
                sp.GetService<IHostEnvironment>(),
                Microsoft.Extensions.Logging.LoggerFactoryExtensions.CreateLogger<MeshSignature>(sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<IOptions<CommunicationOptions>>().Value.MeshTolerance));
            ScopeParticipation.Declare(
                services,
                new ScopeParticipation(
                    "communication",
                    typeof(CommunicationContextPlan),
                    "Do not remove Koan.Communication's CommunicationContextPlan registration when scope isolation is active."));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<
                IScopeRealization,
                CommunicationContextPlan>());
            services.TryAddSingleton(sp => sp
                .GetServices<IScopeRealization>()
                .OfType<CommunicationContextPlan>()
                .Single());
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<ICommunicationAdapter, InProcessCommunicationRuntime>());
            services.TryAddSingleton<CommunicationRouter>();
            services.TryAddSingleton<IFrameworkSignalPublisher, FrameworkSignalRuntime>();
            services.TryAddSingleton<EventCoordinator>();
            services.TryAddSingleton<TransportCoordinator>();
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<IKoanOutboxHandler, CommunicationEventOutboxHandler>());
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<IKoanOutboxHandler, CommunicationTransportOutboxHandler>());
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<IHostedService, CommunicationHostedService>());
        }

        if (configure is not null)
        {
            services.Configure(configure);
        }

        return services;
    }

    private sealed class CommunicationRegistrationMarker;

    private sealed class CommunicationProviderPreferencesPostConfigure(IServiceProvider services)
        : IPostConfigureOptions<CommunicationOptions>
    {
        public void PostConfigure(string? name, CommunicationOptions options)
        {
            var cfg = services.GetService<IConfiguration>();
            if (cfg is null) return;

            if (string.IsNullOrWhiteSpace(options.Provider))
            {
                var preferred = KoanProviderPreferences.Get(cfg, "Communication");
                if (!string.IsNullOrWhiteSpace(preferred))
                {
                    options.Provider = preferred;
                }
            }

            if (string.IsNullOrWhiteSpace(options.TransportProvider))
            {
                var transportPref = KoanProviderPreferences.Get(cfg, "Communication", "Transport")
                    ?? options.Provider;
                if (!string.IsNullOrWhiteSpace(transportPref))
                {
                    options.TransportProvider = transportPref;
                }
            }

            if (string.IsNullOrWhiteSpace(options.EventsProvider))
            {
                var eventsPref = KoanProviderPreferences.Get(cfg, "Communication", "Events");
                if (!string.IsNullOrWhiteSpace(eventsPref))
                {
                    options.EventsProvider = eventsPref;
                }
            }
        }
    }
}
