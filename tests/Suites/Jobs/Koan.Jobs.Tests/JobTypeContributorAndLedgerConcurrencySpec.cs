using System.Collections.Concurrent;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Koan.Jobs.Tests;

public sealed class JobTypeContributorAndLedgerConcurrencySpec
{
    public sealed class ContributedWorkItem : Entity, IKoanJob<ContributedWorkItem>
    {
        public string Note { get; set; } = "";
        public static Task Execute(ContributedWorkItem job, JobContext ctx, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TestJobTypeContributor(IEnumerable<Type> workTypes) : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services) => workTypes;
    }

    [Fact]
    public async Task JobTypeRegistry_composes_discovered_and_contributed_work_types_without_duplicates()
    {
        await using var host = await JobsHarness.StartInMemoryAsync(configureServices: services =>
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobTypeContributor>(
                new TestJobTypeContributor([typeof(ContributedWorkItem), typeof(ContributedWorkItem), typeof(GreetJob)])));
        });

        var registry = host.Services.GetRequiredService<JobTypeRegistry>();

        registry.Get(typeof(GreetJob).FullName!).Should().NotBeNull("discovered job types must remain registered");
        registry.Get(typeof(ContributedWorkItem).FullName!).Should().NotBeNull("contributed work types must be composed");
        registry.All.Count(b => b.WorkType == typeof(ContributedWorkItem).FullName!).Should().Be(1);
    }

    [Fact]
    public async Task DataJobLedger_concurrent_ClaimNext_safely_updates_WFQ_virtual_time()
    {
        await using var host = await JobsHarness.StartInMemoryAsync();
        using var appScope = AppHost.PushScope(host.Services);

        var options = Options.Create(new JobsOptions());
        options.Value.LaneWeights["fast"] = 2.0;
        options.Value.LaneWeights["slow"] = 1.0;

        var ledger = new DataJobLedger(options, host.Services.GetRequiredService<JobTypeRegistry>());
        var now = host.Clock.GetUtcNow();

        const int totalJobs = 40;
        var lanes = new[] { "fast", "slow", "default" };
        var batch = Enumerable.Range(0, totalJobs)
            .Select(i => new JobRecord
            {
                WorkType = typeof(GreetJob).FullName!,
                WorkId = $"w-{i}",
                Action = "",
                Lane = lanes[i % lanes.Length],
                Status = JobStatus.Queued,
                FirstSubmittedAt = now.AddMilliseconds(i),
                VisibleAt = now,
            })
            .ToList();
        await ledger.AppendMany(batch, TestContext.Current.CancellationToken);

        var claimedIds = new ConcurrentBag<string>();
        var workers = Enumerable.Range(0, 8)
            .Select(workerId => Task.Run(async () =>
            {
                var owner = $"worker-{workerId}";
                while (!TestContext.Current.CancellationToken.IsCancellationRequested)
                {
                    var claimed = await ledger.ClaimNext(
                        owner,
                        now,
                        now.AddMinutes(1),
                        Array.Empty<string>(),
                        TestContext.Current.CancellationToken);
                    if (claimed is null)
                    {
                        break;
                    }
                    claimedIds.Add(claimed.Id);
                }
            }, TestContext.Current.CancellationToken))
            .ToArray();

        await Task.WhenAll(workers);

        claimedIds.Should().HaveCount(totalJobs);
        claimedIds.Should().OnlyHaveUniqueItems("every queued job must be claimed at most once under concurrent WFQ claims");
    }
}
