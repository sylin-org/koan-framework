using Koan.Communication.AdapterSurface.Support;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;

namespace Koan.Communication.AdapterSurface;

/// <summary>
/// <c>RedeliveryLimit</c>, <c>MessageIdentity</c> and <c>OverloadMeaning</c> (messaging spec 3): a failed Transport
/// delivery is redelivered up to the lane limit and then dead-lettered, never handled again; each message keeps its own
/// identity, and so its own count, across redeliveries; and a receiver that cannot keep up never holds the sender.
/// </summary>
public abstract partial class CommunicationAdapterConformance
{
    private static readonly int Attempts = Adapters.CommunicationRedelivery.Limit + 1;

    [Fact]
    public async Task RedeliveryLimit_a_failing_delivery_is_redelivered_up_to_the_limit_then_dead_lettered()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Transport);
        using var hostScope = AppHost.PushScope(host.Services);
        var observable = Observable(host);

        var acceptance = await new PoisonOrder { Tag = "poison" }.Transport.Send(ct);
        await Until(() => state.PoisonAttempts.GetValueOrDefault("poison") >= Attempts, ct);
        await Task.Delay(Quiet, ct);

        state.PoisonAttempts["poison"].Should().Be(Attempts, "it is handled once and redelivered up to the limit, never past it");
        if (observable)
        {
            var settlement = await acceptance.WaitForSettlement(ct);
            settlement.Failed.Should().Be(1, "its operation settles once, when it is dead-lettered");
        }
    }

    [Fact]
    public async Task MessageIdentity_each_message_keeps_its_own_identity_and_count_across_redeliveries()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Transport);
        using var hostScope = AppHost.PushScope(host.Services);

        await new[] { new PoisonOrder { Tag = "first" }, new PoisonOrder { Tag = "second" } }.Transport.Send(ct);
        await Until(
            () => state.PoisonAttempts.GetValueOrDefault("first") >= Attempts
                && state.PoisonAttempts.GetValueOrDefault("second") >= Attempts,
            ct);
        await Task.Delay(Quiet, ct);

        state.PoisonAttempts.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["first"] = Attempts,
            ["second"] = Attempts
        });
    }

    [Fact]
    public async Task OverloadMeaning_a_receiver_that_cannot_keep_up_never_holds_the_sender()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        await using var host = await Start(state, ct);
        RequireLane(host, CommunicationLane.Transport);
        using var hostScope = AppHost.PushScope(host.Services);

        await new BlockingOrder { Name = "held" }.Transport.Send(ct);
        await state.BlockingStarted.Task.WaitAsync(Patience, ct);
        using (var bound = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            bound.CancelAfter(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 50; i++)
                (await new BlockingOrder { Name = $"waiting-{i}" }.Transport.Send(bound.Token)).Accepted.Should().Be(1);
        }

        state.BlockingObservations.Should().BeEmpty("the receiver is still held while every send returned");
        state.BlockingRelease.TrySetResult(true);
        await Until(() => state.BlockingObservations.Count == 51, ct);
    }
}
