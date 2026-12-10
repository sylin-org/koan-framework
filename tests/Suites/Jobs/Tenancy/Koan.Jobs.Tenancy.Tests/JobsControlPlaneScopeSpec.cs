using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.TestKit;
using Koan.Tenancy;
using Xunit;

namespace Koan.Jobs.Tenancy.Tests;

/// <summary>
/// The Jobs control plane is read through the caller's own captured context: a tenant-scoped caller's status, cancel
/// and query verbs see only the jobs that tenant submitted, a type-level trigger's singleton never shares an id (and so
/// never shares exclusivity) across tenants, and a failure's text is de-identified before the ledger holds it.
/// </summary>
public sealed class JobsControlPlaneScopeSpec(DurableCarrierHost shared) : IClassFixture<DurableCarrierHost>
{
    private async Task<JobsHarness> Host()
    {
        await shared.Harness.ClearLedger();
        return shared.Harness;
    }

    [Fact]
    public async Task Status_and_query_return_only_the_callers_own_tenant_jobs()
    {
        var host = await Host();
        var work = new TenantObservingJob();
        using (Tenant.Use("acme")) await work.Job.Submit();

        using (Tenant.Use("globex"))
        {
            (await TenantObservingJob.Jobs.Status(work.Id)).Should().BeNull();
            (await TenantObservingJob.Jobs.Query(new JobQuery())).Should().BeEmpty();
            (await TenantObservingJob.Jobs.WithStatus(JobStatus.Queued)).Should().BeEmpty();
        }

        using (Tenant.Use("acme"))
        {
            (await TenantObservingJob.Jobs.Status(work.Id)).Should().Be(JobStatus.Queued);
            (await TenantObservingJob.Jobs.Query(new JobQuery())).Should().ContainSingle(r => r.WorkId == work.Id);
        }
    }

    [Fact]
    public async Task Cancel_by_another_tenant_leaves_the_job_queued()
    {
        var host = await Host();
        var work = new TenantObservingJob();
        using (Tenant.Use("acme")) await work.Job.Submit();

        using (Tenant.Use("globex")) await TenantObservingJob.Jobs.Cancel(work.Id);

        (await host.StatusOf<TenantObservingJob>(work.Id)).Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task Type_level_triggers_of_two_tenants_hold_distinct_singleton_work_ids()
    {
        var host = await Host();

        using (Tenant.Use("acme")) await TenantTickJob.Jobs.Trigger("tick");
        using (Tenant.Use("globex")) await TenantTickJob.Jobs.Trigger("tick");

        var rows = await host.Ledger.Query(new JobQuery(WorkType: typeof(TenantTickJob).FullName), CancellationToken.None);
        rows.Should().HaveCount(2);
        rows.Select(r => r.WorkId).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task A_failure_message_is_de_identified_in_the_ledger()
    {
        var host = await Host();
        var work = new TenantLeakyFailureJob();
        using (Tenant.Use("acme")) await work.Job.Submit("fail");

        await host.Drain();

        var settled = await host.JobFor<TenantLeakyFailureJob>(work.Id);
        settled!.Status.Should().Be(JobStatus.Failed);
        settled.LastError.Should().NotBeNull().And.NotContain("hunter2");
        settled.Transitions.Should().OnlyContain(t => t.Note == null || !t.Note.Contains("hunter2"));
    }
}

/// <summary>A tenant-scoped work item triggered at the type level.</summary>
[JobAction("tick")]
public sealed class TenantTickJob : Entity, IKoanJob<TenantTickJob>
{
    public static Task Execute(TenantTickJob job, JobContext ctx, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A tenant-scoped work item whose failure message carries a credential.</summary>
[JobAction("fail", MaxAttempts = 1)]
public sealed class TenantLeakyFailureJob : Entity, IKoanJob<TenantLeakyFailureJob>
{
    public static Task Execute(TenantLeakyFailureJob job, JobContext ctx, CancellationToken ct)
        => throw new InvalidOperationException("connect failed: Server=db;User Id=app;Password=hunter2");
}
