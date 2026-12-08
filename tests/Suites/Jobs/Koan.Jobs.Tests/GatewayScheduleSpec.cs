using Koan.Core.Composition;
using Koan.Data.Core.Model;
using Koan.Jobs.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Jobs.Tests;

/// <summary>JOBS gateway pilot: code-first schedules via <c>MyJob.Jobs.Schedule</c> ride the same engine as
/// attribute-declared schedules. A schedule is declared while its host composes and belongs to that host.</summary>
public sealed class GatewayScheduleSpec
{
    [Fact]
    public async Task code_first_interval_schedule_fires_on_cadence()
    {
        GreetJob.Reset();
        await using var host = await JobsHarness.StartInMemory(
            declare: () => GreetJob.Jobs.Schedule("", TimeSpan.FromSeconds(2)));

        await host.TriggerDue();                       // interval: first fire is immediate
        await host.Drain();
        GreetJob.Executions.Should().Be(1);

        host.Advance(TimeSpan.FromSeconds(1));
        await host.TriggerDue();
        await host.Drain();
        GreetJob.Executions.Should().Be(1);            // interval not yet elapsed

        host.Advance(TimeSpan.FromSeconds(1.1));
        await host.TriggerDue();
        await host.Drain();
        GreetJob.Executions.Should().Be(2);
    }

    [Fact]
    public async Task code_first_boot_schedule_fires_once_at_boot()
    {
        GreetJob.Reset();
        await using var host = await JobsHarness.StartInMemory(
            declare: () => GreetJob.Jobs.Schedule("", "@boot"));

        await host.Boot();
        await host.Drain();
        GreetJob.Executions.Should().Be(1);
    }

    [Fact]
    public void conflicting_reregistration_is_corrective_and_identical_is_idempotent()
    {
        using var composing = KoanCompositionScope.Enter(new ServiceCollection());
        var gateway = GreetJob.Jobs;

        gateway.Schedule("", "0 9 * * *");
        gateway.Schedule("", "0 9 * * *");             // same expression: idempotent re-entry

        var act = () => gateway.Schedule("", "0 10 * * *");
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*'0 9 * * *'*'0 10 * * *'*");
    }

    [Fact]
    public void a_schedule_declared_with_no_composing_host_is_refused()
    {
        var act = () => GreetJob.Jobs.Schedule("", "0 9 * * *");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("GreetJob.Jobs.Schedule must be declared while Koan is composing the application*");
    }
}
