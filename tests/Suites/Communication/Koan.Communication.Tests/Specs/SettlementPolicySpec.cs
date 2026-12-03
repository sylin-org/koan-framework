using Koan.Communication.Adapters;
using Koan.Communication.Runtime;

namespace Koan.Communication.Tests.Specs;

/// <summary>The layer decides every settlement from the outcome, the queue and whether the host is stopping (T3).</summary>
public sealed class SettlementPolicySpec
{
    private static readonly BoundQueue Group = new(
        "mesh",
        "transport|default|order@1|receiver@1",
        CommunicationLane.Transport,
        "default",
        "order@1",
        "receiver@1");

    private static readonly BoundQueue Node = Group with
    {
        Lane = CommunicationLane.FrameworkBroadcasts,
        Scope = CommunicationBindingScope.Node
    };

    [Theory]
    [InlineData((int)CommunicationDeliveryOutcome.Delivered, false, false, Settlement.Ack)]
    [InlineData((int)CommunicationDeliveryOutcome.Filtered, false, false, Settlement.Ack)]
    [InlineData((int)CommunicationDeliveryOutcome.Delivered, true, true, Settlement.Ack)]
    [InlineData((int)CommunicationDeliveryOutcome.IngressRejected, false, false, Settlement.DeadLetter)]
    [InlineData((int)CommunicationDeliveryOutcome.IngressRejected, true, true, Settlement.DeadLetter)]
    [InlineData((int)CommunicationDeliveryOutcome.Failed, false, false, Settlement.Requeue)]
    [InlineData((int)CommunicationDeliveryOutcome.Failed, true, false, Settlement.Drop)]
    [InlineData((int)CommunicationDeliveryOutcome.Failed, false, true, Settlement.Requeue)]
    [InlineData((int)CommunicationDeliveryOutcome.Failed, true, true, Settlement.Requeue)]
    public void A_delivery_settles_by_its_outcome_its_queue_and_the_host_state(
        int outcome,
        bool nodeQueue,
        bool stopping,
        Settlement expected)
        => CommunicationBindingHost.Decide((CommunicationDeliveryOutcome)outcome, nodeQueue ? Node : Group, stopping).Should().Be(expected);
}
