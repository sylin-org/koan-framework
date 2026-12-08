using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Workers;
using Koan.Core.Provenance;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Koan.Core.Semantics;
using Koan.Core.Composition;
using Koan.Jobs.Composition;

namespace Koan.Jobs;

/// <summary>
/// Boot module for the Jobs pillar (ARCH-0086). Auto-discovered via <see cref="KoanModule"/>; registers the
/// orchestrator + ledger + coordinator + worker, and self-reports the elected tier in the boot report.
/// </summary>
[ProvidesCapability("koan.jobs")]
public sealed class KoanJobsModule : KoanModule
{
    public override void Register(IServiceCollection services) => services.AddKoanJobs();

    /// <summary>
    /// Refuses startup when the durable job ledger is elected, background workers are active, and its source refuses
    /// writes (DATA-0183, F0d): Jobs keeps its ledger there, so every submission would fail. The policy read is pure
    /// and activates no route. <see cref="JobRecord"/> is a framework entity, so only <c>Access=ReadOnly</c> refuses.
    /// </summary>
    public override Task Start(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetService<IOptions<JobsOptions>>()?.Value;
        if (options is not null) JobOrchestrator.RefuseUnhonorable(options);
        var workers = services.GetService<IOptions<KoanWorkersOptions>>()?.Value;
        if (options is { Enabled: false } || options is { EnableWorker: false } || workers is { Enabled: false })
            return Task.CompletedTask;

        IJobLedger? ledger;
        try
        {
            ledger = services.GetService<IJobLedger>();
        }
        catch (InvalidOperationException)
        {
            // The ledger cannot be elected on this host (for example DataStore persistence without a durable adapter);
            // that refusal keeps surfacing where the ledger is first used, as it always has.
            return Task.CompletedTask;
        }

        // The predicate the worker uses to recognise the durable ledger.
        if (ledger is not (RoutingJobLedger or DataJobLedger)) return Task.CompletedTask;

        EffectiveStoragePolicy policy;
        try
        {
            using (AppHost.PushScope(services))
            using (JobsStorageScope.Enter())
                policy = Data<JobRecord, string>.StoragePolicy;
        }
        catch (InvalidOperationException)
        {
            // The ledger's route cannot be resolved now; that failure surfaces where the ledger is first used.
            return Task.CompletedTask;
        }

        if (!policy.ReadOnly) return Task.CompletedTask;

        throw new InvalidOperationException(
            $"{StoragePolicyCodes.JobsReadOnly}: Koan Jobs keeps its durable ledger ({nameof(JobRecord)}) on source " +
            $"'{policy.Source}', which is Access={DataSourceAccess.ReadOnly}. Give source '{policy.Source}' " +
            $"Access={DataSourceAccess.ReadWrite}; Jobs needs a writable store for its ledger.");
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.SetSetting("jobs.types", b => b
            .Label("Discovered job types")
            .Value(JobTypeRegistry.FromDiscovery().Count.ToString()));
    }

    public override void ReportComposition(KoanCompositionBuilder composition, IServiceProvider services)
        => JobsCompositionFacts.Project(composition, services, GetType().FullName ?? Id);
}
