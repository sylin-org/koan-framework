using Koan.Communication.AdapterSurface.Support;
using Koan.Communication.Runtime;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;

namespace Koan.Communication.AdapterSurface;

/// <summary>
/// <c>SettlementMeaning</c> and <c>FailureClassification</c> (messaging spec 3, 9): Koan decides what becomes of a
/// delivery and the adapter applies it, so a handled or filtered delivery is acknowledged once and never handled again;
/// a publication with no receiver group is refused as no route, classified over core's kinds, on the adapter's node.
/// </summary>
public abstract partial class CommunicationAdapterConformance
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task SettlementMeaning_a_handled_delivery_is_acknowledged_and_never_handled_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        using var hostScope = AppHost.PushScope(host.Services);
        var observable = Observable(host);

        var acceptance = await new IsolationOrder().Transport.Send(ct);
        await Until(() => Volatile.Read(ref state.IsolationHandled) == 1, ct);
        await Task.Delay(Quiet, ct);

        state.IsolationHandled.Should().Be(1);
        if (observable) (await acceptance.WaitForSettlement(ct)).Delivered.Should().Be(1);
    }

    [Fact]
    public async Task SettlementMeaning_a_filtered_delivery_is_acknowledged_and_never_handled_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        using var hostScope = AppHost.PushScope(host.Services);
        var observable = Observable(host);

        var filtered = await new FilterOrder { Accepted = false }.Transport.Send(ct);
        await new FilterOrder { Accepted = true }.Transport.Send(ct);
        await Until(() => Volatile.Read(ref state.FilterHandled) == 1, ct);
        await Task.Delay(Quiet, ct);

        state.FilterHandled.Should().Be(1, "the group receives in order, and the filtered delivery never reaches the handler");
        if (observable) (await filtered.WaitForSettlement(ct)).Filtered.Should().Be(1);
    }

    [Fact]
    public async Task FailureClassification_a_publication_with_no_receiver_group_is_no_route_on_the_adapter_node()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await Start(new TransportTestState(), ct);
        using var hostScope = AppHost.PushScope(host.Services);

        var send = () => new NoReceiverOrder().Transport.Send(ct);

        var failure = (await send.Should().ThrowAsync<TransportException>()).Which;
        failure.Failure.Should().Be(TransportException.FailureKind.NoReceivers);
        if (failure.InnerException is AdapterFailureException classified)
        {
            classified.Kind.Should().Be(AdapterFailureKind.NotFound);
            classified.Meaning.FamilyKind.Should().Be(CommunicationFailureKind.NoRoute);
            classified.NodeId.Should().Be(Node);
        }
    }

    [Fact]
    public async Task Drain_a_stopping_host_reports_the_adapter_node_inactive_for_reason_stopping_and_its_facts_name_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await Start(new TransportTestState(), ct);
        var node = host.Services.GetRequiredService<AdapterGraph>().Node(Node);
        await node.Ready(ct);
        KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)
            .Should().Contain(Node);

        await host.Stop(ct);
        await host.DisposeAsync();

        node.Status.State.Should().Be(NodeState.Inactive);
        node.Status.Reason.Should().Be(AdapterReason.Stopping);
    }

    private static bool Observable(IntegrationHost host)
        => host.Services.GetRequiredService<CommunicationRouter>()
            .For(CommunicationLane.Transport).Adapter.Profile.SettlementObservable;

    private static async Task Until(Func<bool> condition, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), bound.Token);
    }
}
