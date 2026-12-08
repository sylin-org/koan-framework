using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Modules;
using Koan.Communication;
using Koan.Communication.Signals;
using Koan.Data.Abstractions;
using Koan.Data.Core.Outbox;
using Koan.Data.Core.Routing;
using Koan.Jobs.Outbox;
using Koan.Jobs.Semantics;
using Koan.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Jobs;

/// <summary>DI wiring for the Jobs pillar. Invoked by <see cref="KoanJobsModule"/> (Reference = Intent); also callable
/// directly by tests. Idempotent (TryAdd); ledger election follows the composed Data capabilities.</summary>
public static class JobsServiceCollectionExtensions
{
    public static IServiceCollection AddKoanJobs(this IServiceCollection services, Action<JobsOptions>? configure = null)
    {
        // Jobs owns the wake meaning; Communication owns its local/network carriage and provider election.
        services.AddKoanCommunication();
        services.AddOptions();
        if (!services.Any(static d => d.ServiceType == typeof(JobsOptionsBindingMarker)))
        {
            services.AddSingleton<JobsOptionsBindingMarker>();
            services.AddKoanOptions<JobsOptions>(JobsOptions.SectionPath);
        }
        if (configure is not null) services.Configure(configure);

        // The host's declaration catalogs: present even when nothing was declared, so the orchestrator and scheduler
        // always inject the catalogs this host composed.
        KoanCompositionScope.Attach(services, static () => new JobScheduleCatalog());
        KoanCompositionScope.Attach(services, static () => new EntityScheduleCatalog());
        KoanCompositionScope.Attach(services, static () => new JobEventCatalog());
        services.TryAddSingleton<JobCompletions>();
        // Capability election. No durable adapter → in-memory only (Local tier). Durable adapter present →
        // RoutingJobLedger so [JobPersistence(InMemory)] types stay volatile while Auto/DataStore types persist.
        services.TryAddSingleton<IJobLedger>(CreateLedger);
        services.TryAddSingleton(sp =>
            JobTypeRegistry.FromDiscovery(sp.GetServices<IJobTypeContributor>().SelectMany(c => c.GetWorkTypes(sp))));
        ScopeParticipation.Declare(
            services,
            new ScopeParticipation(
                "jobs",
                typeof(JobsContextPlan),
                "Do not remove Koan.Jobs's JobsContextPlan registration when scope isolation is active."));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            IScopeRealization,
            JobsContextPlan>());
        services.TryAddSingleton(sp => sp
            .GetServices<IScopeRealization>()
            .OfType<JobsContextPlan>()
            .Single());
        services.TryAddSingleton<JobWakeCoordinator>();
        services.AddFrameworkSignal<JobReadySignal, JobWakeCoordinator>();
        services.TryAddSingleton<JobOrchestrator>();
        services.TryAddSingleton<JobScheduler>();
        services.TryAddSingleton<IJobCoordinator, JobCoordinator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKoanOutboxHandler, JobsOutboxHandler>());
        services.AddKoanWorker<JobWorkerService>();
        // Self-reporting (JOBS-0008): per-lane queue depth / oldest-queued-age / reclaim backlog → /health, so a stalled
        // or starved lane is a first-class signal instead of an inference. Mirrors how the data connectors register theirs.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, JobsHealthContributor>());
        return services;
    }

    private static IJobLedger CreateLedger(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<JobsOptions>>();
        var registry = services.GetRequiredService<JobTypeRegistry>();
        var completions = services.GetRequiredService<JobCompletions>();
        if (!HasDurableDataAdapter(services))
        {
            var required = registry.All
                .Where(binding => binding.Persistence == JobPersistenceMode.DataStore)
                .Select(binding => binding.WorkType)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (required.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Koan Jobs cannot honor [JobPersistence(DataStore)] for {string.Join(", ", required)} because " +
                    "the host has no durable Data adapter. Reference SQLite, PostgreSQL, SQL Server, MongoDB, or " +
                    "another durable Koan Data provider; otherwise use Auto or InMemory explicitly.");
            }

            return new InMemoryJobLedger(options, completions);
        }

        return new RoutingJobLedger(
            new InMemoryJobLedger(options, completions),
            new DataJobLedger(options, registry, services.GetServices<Koan.Data.Abstractions.Failures.IDataFailureClassifier>(), completions),
            registry);
    }

    /// <summary>True when a durable data adapter (Mongo/Postgres/SqlServer/SQLite/…) is registered — i.e. anything
    /// other than the in-memory / JSON development adapters. Gates the durable-ledger election.</summary>
    private static bool HasDurableDataAdapter(IServiceProvider sp)
    {
        foreach (var candidate in sp.GetService<DataProviderCatalog>()?.Candidates ?? [])
        {
            var name = candidate.Value.GetType().Name;
            if (name.IndexOf("InMemory", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("Json", StringComparison.OrdinalIgnoreCase) < 0)
                return true;
        }
        return false;
    }

    private sealed class JobsOptionsBindingMarker;
}
