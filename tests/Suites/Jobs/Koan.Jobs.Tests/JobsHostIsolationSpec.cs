using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;

namespace Koan.Jobs.Tests;

/// <summary>
/// T5: job schedules, entity schedules and lifecycle observers belong to the host that composed them. Two hosts run
/// side by side; what host A declared is neither seen nor run by host B, and B's declarations never reach A.
/// </summary>
public sealed class JobsHostIsolationSpec
{
    public sealed class IsolationSweep : Entity;

    [Fact]
    public async Task declarations_made_in_one_host_are_not_seen_and_never_run_in_another()
    {
        var aCompleted = 0;
        var bCompleted = 0;
        var aSweeps = 0;

        await using var hostA = await JobsHarness.StartInMemory(declare: () =>
        {
            GreetJob.Jobs
                .Schedule("", TimeSpan.FromMinutes(1))
                .OnCompleted(_ => Interlocked.Increment(ref aCompleted));
            IsolationSweep.Schedule.Every(TimeSpan.FromMinutes(1), (_, _) =>
            {
                Interlocked.Increment(ref aSweeps);
                return Task.CompletedTask;
            });
        });
        await using var hostB = await JobsHarness.StartInMemory(
            declare: () => GreetJob.Jobs.OnCompleted(_ => Interlocked.Increment(ref bCompleted)));

        // Host B's scheduler knows neither host A's job schedule nor its entity schedule.
        using (AppHost.PushScope(hostB.Services))
        {
            await hostB.TriggerDue();
            await hostB.Drain();
        }

        (await hostB.Ledger.Query(new JobQuery(WorkType: typeof(GreetJob).FullName!), default))
            .Should().BeEmpty("host A's schedule is not host B's");
        Volatile.Read(ref aSweeps).Should().Be(0, "host A's entity schedule never runs in host B");

        // A job completing in host B fires host B's observer only.
        using (AppHost.PushScope(hostB.Services))
        {
            await new GreetJob { Name = "in-b" }.Job.Submit("");
            await hostB.Drain();
        }

        Volatile.Read(ref bCompleted).Should().Be(1);
        Volatile.Read(ref aCompleted).Should().Be(0, "host A's observer never sees host B's jobs");

        // Host A runs exactly what it declared, and host B's observer never sees it.
        using (AppHost.PushScope(hostA.Services))
        {
            await hostA.TriggerDue();
            await hostA.Drain();
        }

        (await hostA.Ledger.Query(new JobQuery(WorkType: typeof(GreetJob).FullName!), default))
            .Should().ContainSingle("host A's interval schedule fires once on its first pass");
        Volatile.Read(ref aSweeps).Should().Be(1);
        Volatile.Read(ref aCompleted).Should().Be(1);
        Volatile.Read(ref bCompleted).Should().Be(1, "host B's observer never sees host A's jobs");
    }
}
