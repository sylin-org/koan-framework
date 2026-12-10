using Koan.Communication.AdapterSurface.Support;
using Koan.Core.Scope;
using Koan.Data.Core;
using Koan.Tenancy;
using static Koan.Communication.AdapterSurface.Support.EventHandlerFixtures;

namespace Koan.Communication.AdapterSurface;

public abstract partial class CommunicationAdapterConformance
{
    [Fact]
    public async Task Tenant_context_is_sealed_at_raise_and_restored_only_for_that_occurrence()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new EventTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Events);
        using var hostScope = AppHost.PushScope(host.Services);

        EventAcceptance tenantAcceptance;
        await CommunicationHosting.EnsureTenant("tenant-a", ct);
        using (Tenant.Use("tenant-a"))
        {
            tenantAcceptance = await new TenantEventOrder().Events.Raise<TenantEvent>(ct);
        }

        var unscoped = () => new TenantEventOrder().Events.Raise<TenantEvent>(ct);
        await unscoped.Should().ThrowAsync<ScopeRequiredException>();
        await tenantAcceptance.WaitForSettlement(ct);

        state.TenantObservations.Should().Equal("tenant-a");
        Tenant.Current.Should().BeNull();
    }

    [Fact]
    public async Task EntityContext_partition_is_carried_across_event_dispatch_via_EntityRoutingCarrier()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new EventTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Events);
        using var hostScope = AppHost.PushScope(host.Services);

        EventAcceptance acceptance;
        using (EntityContext.Partition("archive-2026"))
        {
            acceptance = await new PartitionEventOrder().Events.Raise<PartitionEvent>(ct);
        }

        EntityContext.Current.Should().BeNull();
        await acceptance.WaitForSettlement(ct);

        state.PartitionObservations.Should().Equal("archive-2026");
        EntityContext.Current.Should().BeNull();
    }

    [Fact]
    public async Task Stream_cancellation_reports_the_accepted_occurrence_prefix()
    {
        var outerCt = TestContext.Current.CancellationToken;
        using var raiseCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        var state = new EventTestState();
        await using var host = await Start(state, outerCt);
        RequireLane(host, CommunicationLane.Events);
        using var hostScope = AppHost.PushScope(host.Services);
        var thirdReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var raise = EventSource(thirdReady, proceed.Task).Events.Raise<CancellationEvent>(raiseCts.Token);
        await state.CancellationStarted.Task.WaitAsync(Patience, outerCt);
        await thirdReady.Task.WaitAsync(Patience, outerCt);
        raiseCts.Cancel();
        proceed.TrySetResult(true);

        Func<Task> waitForRaise = async () => await raise.WaitAsync(Patience, outerCt);
        var error = (await waitForRaise.Should().ThrowAsync<EventCanceledException>()).Which;
        error.Acceptance.SourceCompleted.Should().BeFalse();
        error.Acceptance.Enumerated.Should().Be(3);
        error.Acceptance.Accepted.Should().Be(2);
        error.Acceptance.Rejected.Should().Be(1);

        state.CancellationRelease.TrySetResult(true);
        var settlement = await error.Acceptance.WaitForSettlement(outerCt);
        settlement.Expected.Should().Be(2);
        settlement.Delivered.Should().Be(2);
    }

    private static async IAsyncEnumerable<CancellationEventOrder> EventSource(
        TaskCompletionSource<bool> thirdReady,
        Task proceed)
    {
        for (var value = 1; value <= 3; value++)
        {
            if (value == 3)
            {
                thirdReady.TrySetResult(true);
                await proceed;
            }

            yield return new CancellationEventOrder { Value = value };
        }
    }
}
