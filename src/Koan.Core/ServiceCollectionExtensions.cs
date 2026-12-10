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

        services.TryAddSingleton(static sp => new KoanEnvironment(sp.GetService<IConfiguration>(), sp.GetService<IHostEnvironment>()));
        services.TryAddSingleton<ProvenanceRegistry>();
        services.TryAddSingleton<IProvenanceRegistry>(sp => sp.GetRequiredService<ProvenanceRegistry>());
        // The composition session owns the host's timeline, so compose-time marks land on this host's instance.
        services.TryAddSingleton(SemanticCompositionSession.GetOrCreate(services).Timeline);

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

            // Default verbosity: Debug outside Production for better diagnostics (honors Logging:LogLevel:* in IConfiguration)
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

        // A Koan host binds to the flow that builds it (Main's, a test's) until its provider is disposed; KoanLog and
        // the other terse surfaces resolve host-owned services through that flow.
        HostFlowBinding.EnsureObserving();
        services.TryAddSingleton<HostFlowBinding>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AppHostBinderHostedService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartupTimelineHostedService>());

        // One host-owned explanation snapshot feeds startup, health, operators, and agents.
        services.TryAddSingleton(sp => new Koan.Core.Diagnostics.KoanRuntimeFactStore(
            () => sp.GetServices<Koan.Core.Diagnostics.IKoanFactSource>()));
        services.TryAddSingleton<Koan.Core.Diagnostics.IKoanRuntimeFacts>(sp =>
            sp.GetRequiredService<Koan.Core.Diagnostics.KoanRuntimeFactStore>());
        services.TryAddSingleton<Koan.Core.Diagnostics.IKoanRuntimeFactRecorder>(sp =>
            sp.GetRequiredService<Koan.Core.Diagnostics.KoanRuntimeFactStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, Koan.Core.Diagnostics.KoanFactsHealthContributor>());

        // The host's one clock: every layer reads it, and a test host replaces it.
        services.TryAddSingleton(TimeProvider.System);

        // The graph of provider sources (core layer 5.2). Its startup trigger composes before the startup report is
        // built, so it is registered ahead of the runtime's hosted service.
        services.TryAddSingleton(sp => new Koan.Core.Providers.ProviderElections(
            sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()));
        services.TryAddSingleton(sp => Koan.Core.Providers.ElectionResidency.From(
            sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()));
        services.TryAddSingleton(sp => new Koan.Core.Nodes.AdapterGraph(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<Koan.Core.Nodes.NodeDeclaration>(),
            sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>(),
            sp.GetService<Koan.Core.Orchestration.Abstractions.IServiceDiscoveryCoordinator>(),
            sp.GetService<ILogger<Koan.Core.Nodes.AdapterGraph>>(),
            sp.GetService<IHostEnvironment>(),
            sp.GetRequiredService<Koan.Core.Providers.ProviderElections>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Koan.Core.Nodes.AdapterGraphStartup>());
        // Its nodes' health and facts are views read when asked, not samples or records the graph pushes.
        services.AddSingleton<Koan.Core.Observability.Health.IHealthSource>(sp =>
            sp.GetRequiredService<Koan.Core.Nodes.AdapterGraph>());
        services.AddSingleton<Koan.Core.Diagnostics.IKoanFactSource>(sp =>
            sp.GetRequiredService<Koan.Core.Nodes.AdapterGraph>());

        // ARCH-0155, ARCH-0157: what the host exposes, retained once composition resolves it, and the start check that warns of an open removal.
        services.TryAddSingleton<Koan.Core.Composition.KoanExposureRecord>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Koan.Core.Composition.KoanExposureStartCheck>());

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

        // The host's one worker switch (Koan:BackgroundServices:Enabled): every periodic worker registers through
        // AddKoanWorker, whose gate honours it; the facts name the switch and the workers it holds.
        services.AddKoanOptions<Koan.Core.Hosting.Workers.KoanWorkersOptions>(Infrastructure.ConfigurationConstants.BackgroundServices.Section);
        services.TryAddSingleton<Koan.Core.Hosting.Workers.HostWorkers>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Koan.Core.Diagnostics.IKoanFactSource, Koan.Core.Hosting.Workers.HostWorkers>(
            sp => sp.GetRequiredService<Koan.Core.Hosting.Workers.HostWorkers>()));
        services.AddKoanWorker<HealthProbeScheduler>();
        // Kick a startup probe so readiness is populated early (on demand /health/ready probes regardless)
        services.AddKoanWorker<StartupProbeService>();
        Orchestration.ServiceDiscoveryBootstrap.Register(services);
        return services;
    }
}

file sealed class StartupTimelineHostedService(
    IHostApplicationLifetime lifetime,
    KoanStartupTimelineState timeline) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
        {
            timeline.Mark(KoanStartupStage.Started);
        }
        else
        {
            lifetime.ApplicationStarted.Register(() => timeline.Mark(KoanStartupStage.Started));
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
            : (sp.GetService<KoanEnvironment>() is { } koanEnvironment && koanEnvironment.Snapshot.IsProduction);
        var defaultKoanLevel = isProduction ? LogLevel.Information : LogLevel.Debug;

        var cfg = sp.GetService<IConfiguration>();
        var logLevelSection = cfg?.GetSection("Logging:LogLevel");
        var hasExplicitDefault = false;
        var explicitDefaultLevel = LogLevel.Information;

        if (logLevelSection is not null)
        {
            foreach (var child in logLevelSection.GetChildren())
            {
                if (string.IsNullOrWhiteSpace(child.Value)
                    || !Enum.TryParse<LogLevel>(child.Value, ignoreCase: true, out var configuredLevel))
                {
                    continue;
                }

                var category = string.Equals(child.Key, "Default", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : child.Key;
                if (category is null)
                {
                    hasExplicitDefault = true;
                    explicitDefaultLevel = configuredLevel;
                }

                if (!HasGlobalCategoryRule(options.Rules, category))
                {
                    options.Rules.Add(new LoggerFilterRule(null, category, configuredLevel, null));
                }
            }
        }

        var hasDefaultRule = hasExplicitDefault || HasGlobalCategoryRule(options.Rules, null);
        if (hasExplicitDefault)
        {
            options.MinLevel = explicitDefaultLevel;
        }
        else if (!hasDefaultRule && options.MinLevel == LogLevel.Information)
        {
            options.MinLevel = defaultKoanLevel;
        }

        AddDefaultRuleIfMissing(options, "Microsoft", LogLevel.Warning);
        AddDefaultRuleIfMissing(options, "System", LogLevel.Warning);
        AddDefaultRuleIfMissing(options, "Microsoft.Hosting.Lifetime", LogLevel.Information);
        if (!hasDefaultRule)
        {
            AddDefaultRuleIfMissing(options, "Koan", defaultKoanLevel);
        }
    }

    private static bool HasGlobalCategoryRule(IList<LoggerFilterRule> rules, string? category)
    {
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule.ProviderName is null && string.Equals(rule.CategoryName, category, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddDefaultRuleIfMissing(LoggerFilterOptions options, string category, LogLevel level)
    {
        if (!HasGlobalCategoryRule(options.Rules, category))
        {
            options.Rules.Insert(0, new LoggerFilterRule(null, category, level, null));
        }
    }
}
