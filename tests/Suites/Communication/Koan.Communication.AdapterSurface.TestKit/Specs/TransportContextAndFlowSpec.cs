using Koan.Communication.AdapterSurface.Support;
using Koan.Core.Scope;
using Koan.Data.Core;
using Koan.Tenancy;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;

namespace Koan.Communication.AdapterSurface;

public abstract partial class CommunicationAdapterConformance
{
    [Fact]
    public async Task Tenant_context_is_sealed_at_send_and_restored_only_for_that_delivery()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        using var hostScope = AppHost.PushScope(host.Services);

        TransportAcceptance tenantAcceptance;
        using (Tenant.Use("tenant-a"))
        {
            tenantAcceptance = await new TenantOrder().Transport.Send(ct);
        }

        var unscoped = () => new TenantOrder().Transport.Send(ct);
        await unscoped.Should().ThrowAsync<ScopeRequiredException>();
        await tenantAcceptance.WaitForSettlement(ct);

        state.TenantObservations.Should().Equal("tenant-a");
        Tenant.Current.Should().BeNull();
    }

    [Fact]
    public async Task EntityContext_partition_is_carried_across_transport_dispatch_via_EntityRoutingCarrier()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        using var hostScope = AppHost.PushScope(host.Services);

        TransportAcceptance acceptance;
        using (EntityContext.Partition("archive-2026"))
        {
            acceptance = await new PartitionOrder().Transport.Send(ct);
        }

        EntityContext.Current.Should().BeNull();
        await acceptance.WaitForSettlement(ct);

        state.PartitionObservations.Should().Equal("archive-2026");
        EntityContext.Current.Should().BeNull();
    }

    [Fact]
    public async Task Stream_cancellation_reports_the_accepted_prefix_and_settles_only_that_operation()
    {
        var outerCt = TestContext.Current.CancellationToken;
        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        var state = new TransportTestState();
        await using var host = await Start(state, outerCt);
        using var hostScope = AppHost.PushScope(host.Services);
        var thirdReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var send = Source(thirdReady, proceed.Task).Transport.Send(sendCts.Token);
        await state.CancellationStarted.Task.WaitAsync(outerCt);
        await thirdReady.Task.WaitAsync(outerCt);
        sendCts.Cancel();
        proceed.TrySetResult(true);

        Func<Task> waitForSend = async () => await send;
        var error = (await waitForSend.Should().ThrowAsync<TransportCanceledException>()).Which;
        error.Acceptance.SourceCompleted.Should().BeFalse();
        error.Acceptance.Enumerated.Should().Be(3);
        error.Acceptance.Accepted.Should().Be(2);
        error.Acceptance.Rejected.Should().Be(1);

        state.CancellationRelease.TrySetResult(true);
        var settlement = await error.Acceptance.WaitForSettlement(outerCt);
        settlement.Expected.Should().Be(2);
        settlement.Delivered.Should().Be(2);
    }

    private static async IAsyncEnumerable<CancellationOrder> Source(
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

            yield return new CancellationOrder { Value = value };
        }
    }
}
