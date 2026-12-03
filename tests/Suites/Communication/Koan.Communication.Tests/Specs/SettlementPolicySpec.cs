using Koan.Communication.Adapters;
using Koan.Communication.Runtime;

namespace Koan.Communication.Tests.Specs;

/// <summary>
/// The layer decides every settlement from the outcome, the lane, whether the host is stopping, and how many times the
/// message has failed (T3, messaging 3 "Redelivery").
/// </summary>
public sealed class SettlementPolicySpec
{
    private const int Delivered = (int)CommunicationDeliveryOutcome.Delivered;
    private const int Filtered = (int)CommunicationDeliveryOutcome.Filtered;
    private const int Failed = (int)CommunicationDeliveryOutcome.Failed;
    private const int Rejected = (int)CommunicationDeliveryOutcome.IngressRejected;

    [Theory]
    [InlineData(Delivered, CommunicationLane.Transport, false, 0, Settlement.Ack)]
    [InlineData(Filtered, CommunicationLane.Events, false, 0, Settlement.Ack)]
    [InlineData(Delivered, CommunicationLane.FrameworkBroadcasts, true, 0, Settlement.Ack)]
    [InlineData(Rejected, CommunicationLane.Transport, false, 0, Settlement.DeadLetter)]
    [InlineData(Rejected, CommunicationLane.FrameworkSignals, true, 0, Settlement.DeadLetter)]
    [InlineData(Failed, CommunicationLane.Transport, false, 1, Settlement.Requeue)]
    [InlineData(Failed, CommunicationLane.Events, false, 5, Settlement.Requeue)]
    [InlineData(Failed, CommunicationLane.Transport, false, 6, Settlement.DeadLetter)]
    [InlineData(Failed, CommunicationLane.Events, false, int.MaxValue, Settlement.DeadLetter)]
    [InlineData(Failed, CommunicationLane.FrameworkSignals, false, 1, Settlement.Drop)]
    [InlineData(Failed, CommunicationLane.FrameworkBroadcasts, false, 1, Settlement.Drop)]
    [InlineData(Failed, CommunicationLane.Transport, true, 0, Settlement.Requeue)]
    [InlineData(Failed, CommunicationLane.FrameworkBroadcasts, true, 0, Settlement.Requeue)]
    public void A_delivery_settles_by_its_outcome_its_lane_the_host_state_and_its_failures(
        int outcome,
        CommunicationLane lane,
        bool stopping,
        int failures,
        Settlement expected)
        => CommunicationBindingHost.Decide((CommunicationDeliveryOutcome)outcome, lane, stopping, failures)
            .Should().Be(expected);
}
