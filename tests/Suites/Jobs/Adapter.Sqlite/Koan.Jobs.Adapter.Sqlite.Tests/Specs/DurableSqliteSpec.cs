using System.IO;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.TestKit;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Koan.Jobs.Adapter.Sqlite.Tests.Specs;

/// <summary>Tier-specific durable proofs (the shared behaviors run via <c>SqliteBehaviors</c>): the election picks
/// the data-backed ledger, and the transactional outbox enlists in an ambient transaction. The default shape is one
/// leased host; a spec that names its own sources starts its own.</summary>
public sealed class DurableSqliteSpec(SqliteJobsShape shapes) : IClassFixture<SqliteJobsShape>
{
    [Fact]
    public async Task transactional_duplicates_coalesce_like_any_other()
    {
        // JOBS-0010: a submission inside a transaction coalesces onto one the same transaction made, onto a committed
        // job, and is coalesced onto by a later submission outside any transaction.
        await using var host = await shapes.Lease();
        var item = new CountedOnceJob { Key = "tx" };
        using (EntityContext.Transaction("submit-twice"))
        {
            await item.Job.Submit();
            await item.Job.Submit();
            await EntityContext.Commit();
        }
        using (EntityContext.Transaction("submit-again"))
        {
            await item.Job.Submit();
            await EntityContext.Commit();
        }
        await item.Job.Submit();

        (await JobRecord.Query(r => r.WorkType == typeof(CountedOnceJob).FullName!)).Should().ContainSingle();
        await host.Drain();
        (await CountedOnceJob.Get(item.Id))!.Runs.Should().Be(1);
    }

    [Fact]
    public async Task cancelling_inside_a_transaction_pages_through_every_queued_job()
    {
        // JOBS-0010: cancellation reads a work item's queued jobs a page at a time. Inside a transaction the writes wait
        // for the commit, so the first page never empties; the cancel still reaches every job and returns.
        await using var host = await shapes.Lease();
        var item = new CountedJob { Name = "busy" };
        for (var i = 0; i < 230; i++) await item.Job.Submit();

        using (EntityContext.Transaction("cancel-many"))
        {
            await item.Job.Cancel().WaitAsync(TimeSpan.FromSeconds(30));
            await EntityContext.Commit();
        }

        (await JobRecord.Count.Where(r => r.WorkId == item.Id && r.Status == JobStatus.Cancelled, Koan.Data.Abstractions.CountStrategy.Exact))
            .Should().Be(230);
    }

    [Fact]
    public async Task named_source_work_executes_from_central_ledger_and_survives_restart()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-address-root-{Guid.NewGuid():N}.db");
        var workPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-address-work-{Guid.NewGuid():N}.db");
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={rootPath};Pooling=False",
            ["Koan:Data:Sources:localized:Adapter"] = "sqlite",
            ["Koan:Data:Sources:localized:ConnectionString"] = $"Data Source={workPath};Pooling=False"
        };
        var work = new CountedJob { Name = "named-source" };
        try
        {
            await using (var host = await JobsHarness.StartWithSettings(settings))
            {
                using (EntityContext.Source("localized"))
                using (EntityContext.Partition("fr")) await work.Job.Submit();
                var record = await host.JobFor<CountedJob>(work.Id);
                record.Should().NotBeNull();
                record!.WorkSource.Should().Be("localized");
                (await CountedJob.Get(work.Id)).Should().BeNull();
            }
            // Preserve the ledger while booting the same configuration into a new host.
            await using var restarted = await JobsHarness.StartWithSettings(settings, clearOnStart: false);
            await restarted.Drain();
            using (EntityContext.Source("localized"))
            using (EntityContext.Partition("fr"))
            {
                (await CountedJob.Get(work.Id))!.Greeting.Should().Be("Hello, named-source");
                (await work.Job.Status()).Should().Be(JobStatus.Completed);
            }
        }
        finally
        {
            if (File.Exists(rootPath)) File.Delete(rootPath);
            if (File.Exists(workPath)) File.Delete(workPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task partitioned_submission_retains_transaction_commit_or_rollback(bool commit)
    {
        await using var host = await shapes.Lease();
        var work = new CountedJob { Name = "transaction" };
        using (EntityContext.Partition("fr"))
        using (EntityContext.Transaction("partitioned-submit"))
        {
            await work.Job.Submit();
            (await work.Job.Status()).Should().BeNull();
            if (commit) await EntityContext.Commit();
            else await EntityContext.Rollback();
        }
        await host.Drain();
        var records = await host.Ledger.Query(new JobQuery(WorkId: work.Id), default);
        records.Should().HaveCount(commit ? 1 : 0);
        using (EntityContext.Partition("fr"))
        {
            var stored = await CountedJob.Get(work.Id);
            if (commit) stored!.Greeting.Should().Be("Hello, transaction");
            else stored.Should().BeNull();
        }
    }

    [Fact]
    public async Task explicit_default_source_owns_the_database_file()
    {
        var db = Path.Combine(Path.GetTempPath(), $"koan-jobs-placement-{Guid.NewGuid():n}.db");
        var fallback = Path.Combine(Path.GetTempPath(), $"koan-jobs-fallback-{Guid.NewGuid():n}.db");
        try
        {
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={db};Pooling=False",
                ["Koan:Data:Sqlite:ConnectionString"] = $"Data Source={fallback};Pooling=False",
            };
            await using (var host = await JobsHarness.StartWithSettings(settings)) { }

            await using var connection = new SqliteConnection($"Data Source={db};Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            Convert.ToInt64(await command.ExecuteScalarAsync()).Should().BeGreaterThanOrEqualTo(3,
                "the configured file must contain the framework-owned job ledger schema, not merely a readiness probe");
            File.Exists(fallback).Should().BeFalse(
                "the unused provider fallback must not be materialized alongside the authoritative Default source");
        }
        finally
        {
            if (File.Exists(db)) File.Delete(db);
            if (File.Exists(fallback)) File.Delete(fallback);
        }
    }

    [Fact]
    public async Task election_picks_the_routing_ledger_over_a_durable_adapter()
    {
        await using var host = await shapes.Lease();
        // A durable adapter elects the RoutingJobLedger: durable for Auto/DataStore types, volatile for InMemory.
        host.Ledger.Should().BeOfType<RoutingJobLedger>();
    }

    [Fact]
    public async Task submit_in_a_rolled_back_transaction_never_enqueues()
    {
        await using var host = await shapes.Lease();
        var j = new CountedJob { Name = "x" };
        var id = j.Id;

        using (EntityContext.Transaction("rollback"))
        {
            await j.Job.Submit();
            await EntityContext.Rollback();
        }

        await host.Drain();
        ((await CountedJob.Get(id))?.Runs ?? 0).Should().Be(0, "a rolled-back transaction must not enqueue the job");
        (await host.StatusOf<CountedJob>(id)).Should().BeNull();
    }

    [Fact]
    public async Task submit_in_a_committed_transaction_enqueues_once_on_commit()
    {
        await using var host = await shapes.Lease();
        var j = new CountedJob { Name = "y" };
        var id = j.Id;

        using (EntityContext.Transaction("commit"))
        {
            await j.Job.Submit();
            (await host.StatusOf<CountedJob>(id)).Should().BeNull("deferred until commit (outbox)");
            await EntityContext.Commit();
        }

        await host.Drain();
        (await CountedJob.Get(id))!.Runs.Should().Be(1);
        (await host.StatusOf<CountedJob>(id)).Should().Be(JobStatus.Completed);
    }

    [Fact]
    public async Task collection_submission_reports_transaction_enlistment_until_commit()
    {
        await using var host = await shapes.Lease();
        var jobs = new[]
        {
            new CountedJob { Name = "one" },
            new CountedJob { Name = "two" }
        };

        using (EntityContext.Transaction("collection-commit"))
        {
            var submission = await jobs.Submit();

            submission.Accepted.Should().Be(2);
            submission.Submitted.Should().Be(2);
            submission.PendingCommit.Should().BeTrue();
            (await host.StatusOf<CountedJob>(jobs[0].Id)).Should().BeNull("the ledger rows are not visible before commit");
            await EntityContext.Commit();
        }

        (await host.StatusOf<CountedJob>(jobs[0].Id)).Should().Be(JobStatus.Queued);
        (await host.StatusOf<CountedJob>(jobs[1].Id)).Should().Be(JobStatus.Queued);
    }
}
