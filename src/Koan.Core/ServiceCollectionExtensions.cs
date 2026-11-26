using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Console;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Logging;
using Koan.Core.Modules;
using Koan.Core.Observability.Health;
using Koan.Core.Modules.Pillars;
using Microsoft.Extensions.Options;
using Koan.Core.Hosting.App;
using Koan.Core.Context;
using Koan.Core.Provenance;
using Koan.Core.Scope;
using Koan.Core.Semantics;

namespace Koan.Core;

// Core DI bootstrap
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKoan(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Compose(services, configure: null);
    }

    /// <summary>
    /// Adds Koan and declares host-owned capability behavior in the same composition.
    /// </summary>
    /// <remarks>
    /// The parameterless overload remains the complete zero-configuration bootstrap. Use this
    /// overload only when the application has business-specific declarations such as
    /// <c>Order.Lifecycle.BeforeUpsert(...)</c>.
    /// </remarks>
    public static IServiceCollection AddKoan(this IServiceCollection services, Action configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        return Compose(services, configure);
    }

    /// <summary>
    /// Adds Koan and declares typed pillar behavior through one neutral application builder.
    /// </summary>
    public static IServiceCollection AddKoan(
        this IServiceCollection services,
        Action<KoanApplicationBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        return Compose(services, () => configure(new KoanApplicationBuilder()));
    }

    private static IServiceCollection Compose(IServiceCollection services, Action? configure)
    {
        var session = SemanticCompositionSession.GetOrCreate(services);
        if (session.IsFrozen)
        {
            if (configure is null) return services;
            throw new InvalidOperationException(
                "This Koan application is already composed. Put business declarations in the initial AddKoan(() => ...) call.");
        }

        using var lease = session.Enter(services);
        try
        {
            using var declarationScope = Composition.KoanCompositionScope.Enter(services);
            services.AddKoanCore();
            AppBootstrapper.InitializeModules(services);
            if (session.TryBeginEntityConfiguration())
            {
                foreach (var (_, entityConfigure) in Hosting.Registry.KoanRegistry.GetEntityConfigurations(services))
                {
                    entityConfigure();
                }
            }
            configure?.Invoke();
            lease.Complete();
            return services;
        }
        catch (Exception exception)
        {
            session.FailComposition(exception);
            throw;
        }
    }

    /// <summary>
    /// Registers the Core substrate and schedules Core's contribution targets. Idempotent per service collection:
    /// <c>AddKoan()</c> calls it, and an explicit earlier call (<c>services.AddKoanCore().AddKoanDataCore()</c>) is not
    /// a second Core.
    /// </summary>
    public static IServiceCollection AddKoanCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!SemanticCompositionSession.GetOrCreate(services).TryConfigureCore()) return services;

        CorePillarManifest.EnsureRegistered();

        services.TryAddSingleton<KoanEnvironmentHolder>();
        services.TryAddSingleton<ProvenanceRegistry>();
        services.TryAddSingleton<IProvenanceRegistry>(sp => sp.GetRequiredService<ProvenanceRegistry>());
        services.TryAddSingleton<KoanStartupTimelineState>();

        var scope = new ScopePlanBuilder();
        SemanticCompositionSession.GetOrCreate(services).ScheduleContributions<
            ScopeContributionTarget,
            ScopePlan>(
            scope.ForOwner,
            scope.Build,
            static (collection, plan) =>
            {
                collection.Replace(ServiceDescriptor.Singleton(plan));
                ScopeParticipation.Verify(collection, plan);
            });
        services.TryAddSingleton(ScopePlan.Empty);

        // Default logging: simple console with concise output and sane category levels.
        services.AddLogging(logging =>
        {
            logging.AddConsole(options =>
            {
                options.FormatterName = KoanConsoleFormatter.FormatterName;
                // When standard output carries a protocol, diagnostics belong on stderr.
                // The channel is process-derived, so this is already correct no matter when options
                // materialize.
                options.LogToStandardErrorThreshold =
                    Koan.Core.Hosting.KoanStandardStreams.IsStandardOutputProtocol
                        ? LogLevel.Trace
                        : LogLevel.None;
            });
            logging.AddConsoleFormatter<KoanConsoleFormatter, KoanConsoleFormatterOptions>(options =>
            {
                options.TimestampFormat = "HH:mm:ss";
                options.IncludeScopes = false;
                options.UseUtcTimestamp = false;
                options.IncludeCategory = true;
                options.CategoryMode = KoanConsoleCategoryMode.Short;
                options.IncludeSourceSuffix = true;
            });

            // Default verbosity: Debug outside Production for better diagnostics
            logging.AddFilter("Microsoft", LogLevel.Warning);
            logging.AddFilter("System", LogLevel.Warning);
            logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
            logging.Services.AddSingleton<IConfigureOptions<LoggerFilterOptions>>(sp =>
                new KoanLoggerFilterOptionsConfigure(sp));
        });

        // Application identity options (centralized metadata shared across modules)
        var identityBuilder = services.AddKoanOptions<ApplicationIdentityOptions>(ApplicationIdentityDefaults.ConfigurationSection);
        identityBuilder.Services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IPostConfigureOptions<ApplicationIdentityOptions>), typeof(ApplicationIdentityPostConfigure)));
        identityBuilder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<ApplicationIdentityOptions>>().Value);
        identityBuilder.Services.TryAdd(ServiceDescriptor.Singleton(
            typeof(ApplicationIdentitySnapshot),
            sp => sp.GetRequiredService<ApplicationIdentityOptions>().ToSnapshot()));

        // R07-01: one host-owned registry carries module-owned logical-flow context across durable boundaries.
        // The ambient KoanContext itself is flow-local and static; carrier instances and their composition stay in DI.
        services.TryAddSingleton<KoanContextCarrierRegistry>();
        services.TryAddSingleton<ScopeContextPlan>();

        // Establish the canonical ambient host before other hosted services start. KoanLog and other
        // terse framework surfaces resolve host-owned services through this same owner.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AppHostBinderHostedService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartupTimelineHostedService>());

        // One host-owned explanation snapshot feeds startup, health, operators, and agents.
        services.TryAddSingleton<Koan.Core.Diagnostics.KoanRuntimeFactStore>();
        services.TryAddSingleton<Koan.Core.Diagnostics.IKoanRuntimeFacts>(sp =>
            sp.GetRequiredService<Koan.Core.Diagnostics.KoanRuntimeFactStore>());
        services.TryAddSingleton<Koan.Core.Diagnostics.IKoanRuntimeFactRecorder>(sp =>
            sp.GetRequiredService<Koan.Core.Diagnostics.KoanRuntimeFactStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, Koan.Core.Diagnostics.KoanFactsHealthContributor>());

        if (!services.Any(d => d.ServiceType == typeof(Koan.Core.Hosting.Runtime.IAppRuntime)))
            services.AddSingleton<Koan.Core.Hosting.Runtime.IAppRuntime, Koan.Core.Hosting.Runtime.AppRuntime>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Koan.Core.Hosting.Runtime.AppRuntimeHostedService>());

        // Health Aggregator (push-first) is the single source of truth for readiness.
        services.AddKoanOptions<Koan.Core.Observability.Health.HealthAggregatorOptions>(Infrastructure.ConfigurationConstants.Health.AggregatorSection);
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Koan.Core.Observability.Health.HealthAggregatorOptions>>().Value);
        services.AddSingleton<Koan.Core.Observability.Health.IHealthAggregator, Koan.Core.Observability.Health.HealthAggregator>();
        // IHealthContributor is the public pull-check seam (implemented by adapters). The registry +
        // bridge fan those contributors into the push-first aggregator on probe.
        services.AddSingleton<IHealthRegistry, HealthRegistry>();
        services.AddHostedService<HealthContributorsBridge>();
        services.TryAddSingleton<HealthProbeScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<HealthProbeScheduler>());
        // Kick a startup probe so readiness is populated early
        services.AddHostedService<StartupProbeService>();
        Orchestration.ServiceDiscoveryBootstrap.Register(services);
        return services;
    }
}

file sealed class StartupTimelineHostedService : IHostedService
{
    private readonly IHostApplicationLifetime _lifetime;

    public StartupTimelineHostedService(IHostApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_lifetime.ApplicationStarted.IsCancellationRequested)
        {
            KoanStartupTimeline.Mark(KoanStartupStage.AppReady);
        }
        else
        {
            _lifetime.ApplicationStarted.Register(() => KoanStartupTimeline.Mark(KoanStartupStage.AppReady));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

file sealed class KoanLoggerFilterOptionsConfigure(IServiceProvider sp) : IConfigureOptions<LoggerFilterOptions>
{
    public void Configure(LoggerFilterOptions options)
    {
        var env = sp.GetService<IHostEnvironment>();
        var isProduction = env is not null
            ? env.IsProduction()
            : (sp.GetService<KoanEnvironmentHolder>() is { } holder && holder.Snapshot.IsProduction);
        var level = isProduction ? LogLevel.Information : LogLevel.Debug;
        options.MinLevel = level;
        options.Rules.Add(new LoggerFilterRule(null, "Koan", level, null));
    }
}
