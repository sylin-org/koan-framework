using Koan.Communication.Infrastructure;
using Koan.Communication.Runtime;
using Koan.Communication.Adapters;
using Koan.Communication.Signals;
using Koan.Core.Composition;
using Koan.Core.Context;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Communication.Composition;

internal static class CommunicationCompositionFacts
{
    public static void Project(KoanCompositionBuilder builder, IServiceProvider services, string source)
    {
        var handlers = services.GetService<CommunicationHandlerCatalog>();
        var carriers = services.GetService<KoanContextCarrierRegistry>();
        var options = services.GetService<IOptions<CommunicationOptions>>()?.Value;
        var router = services.GetService<CommunicationRouter>();
        var transportRoutes = router?.Routes
            .Where(static route => route.Lane == CommunicationLane.Transport)
            .ToArray() ?? [];
        var eventRoutes = router?.Routes
            .Where(static route => route.Lane == CommunicationLane.Events)
            .ToArray() ?? [];
        var frameworkSignals = router?.For(CommunicationLane.FrameworkSignals);
        var frameworkBroadcasts = router?.For(CommunicationLane.FrameworkBroadcasts);

        foreach (var transport in transportRoutes)
        {
            var subject = Constants.Diagnostics.Subjects.TransportFor(transport.Channel);
            builder.AddElection(
                transport.Receipt,
                source: source,
                factCode: Constants.Diagnostics.Codes.TransportSelected);
            var transportCapabilities = new List<string>
            {
                Constants.Diagnostics.Capabilities.Scalar,
                Constants.Diagnostics.Capabilities.Set,
                Constants.Diagnostics.Capabilities.Stream,
                Constants.Diagnostics.Capabilities.SnapshotCopy,
                Constants.Diagnostics.Capabilities.TypedReceivers,
                Constants.Diagnostics.Capabilities.ContextCarriage
            };
            if (transport.Adapter.Profile.Election == CommunicationElection.BuiltIn)
            {
                transportCapabilities.Add(Constants.Diagnostics.Capabilities.LocalSettlement);
                transportCapabilities.Add(Constants.Diagnostics.Capabilities.BoundedIngress);
            }
            else if (transport.Adapter.Profile.Assurance >= CommunicationDeliveryAssurance.Acknowledged)
            {
                transportCapabilities.Add(Constants.Diagnostics.Capabilities.ConfirmedPublication);
            }
            if (!transport.Adapter.Profile.SettlementObservable)
            {
                transportCapabilities.Add(Constants.Diagnostics.Capabilities.RemoteSettlementUnobservable);
            }
            builder.AddCapability(subject, transportCapabilities);
            AddContextGuarantees(builder, transport, "transport", source);
        }

        foreach (var events in eventRoutes)
        {
            var subject = Constants.Diagnostics.Subjects.EventsFor(events.Channel);
            builder.AddElection(
                events.Receipt,
                source: source,
                factCode: Constants.Diagnostics.Codes.EventsSelected);
            var eventCapabilities = new List<string>
            {
                Constants.Diagnostics.Capabilities.EventsScalar,
                Constants.Diagnostics.Capabilities.EventsSet,
                Constants.Diagnostics.Capabilities.EventsStream,
                Constants.Diagnostics.Capabilities.OccurrenceIdentity,
                Constants.Diagnostics.Capabilities.TypedSubscriptions,
                Constants.Diagnostics.Capabilities.ZeroSubscriberAcceptance,
                Constants.Diagnostics.Capabilities.EventContextCarriage
            };
            if (events.Adapter.Profile.Election == CommunicationElection.BuiltIn)
            {
                eventCapabilities.Add(Constants.Diagnostics.Capabilities.EventLocalSettlement);
                eventCapabilities.Add(Constants.Diagnostics.Capabilities.EventBoundedIngress);
            }
            builder.AddCapability(subject, eventCapabilities);
            AddContextGuarantees(builder, events, "events", source);
        }
        builder.AddConfigKey(Constants.Configuration.InProcessBacklogBytes);
        builder.AddConfigKey(Constants.Configuration.HandlerTimeout);
        builder.AddConfigKey(Constants.Configuration.TransportProvider);
        builder.AddConfigKey(Constants.Configuration.EventsProvider);
        builder.AddConfigKey(Constants.Configuration.FrameworkSignalsProvider);
        builder.AddConfigKey(Constants.Configuration.FrameworkBroadcastsProvider);
        builder.AddConfigKey(Constants.Configuration.Channels);

        if (frameworkSignals is not null)
            builder.AddElection(
                frameworkSignals.Receipt,
                source: source,
                factCode: Constants.Diagnostics.Codes.FrameworkSignalsSelected);
        builder.AddCapability(
            Constants.Diagnostics.Subjects.FrameworkSignals,
            [
                Constants.Diagnostics.Capabilities.InternalFrameworkSignals,
                Constants.Diagnostics.Capabilities.BestEffortFallback,
                Constants.Diagnostics.Capabilities.BoundedSignalEgress
            ]);

        var frameworkBindings = services.GetServices<FrameworkMessageTargetBinding>().ToArray();
        var signalBindings = frameworkBindings
            .Where(static binding => binding.Lane == CommunicationLane.FrameworkSignals)
            .ToArray();
        builder.AddObservation(
            Constants.Diagnostics.Codes.FrameworkSignalGroupsDiscovered,
            Constants.Diagnostics.Subjects.FrameworkSignalGroups,
            $"Koan registered {signalBindings.Length} internal framework-signal group(s); " +
            "signals are bounded latency hints and are not an application Messaging API.",
            Constants.Diagnostics.Reasons.TypedDiscovery,
            source);

        if (frameworkBroadcasts is not null)
            builder.AddElection(
                frameworkBroadcasts.Receipt,
                source: source,
                factCode: Constants.Diagnostics.Codes.FrameworkBroadcastsSelected);
        builder.AddCapability(
            Constants.Diagnostics.Subjects.FrameworkBroadcasts,
            [
                Constants.Diagnostics.Capabilities.InternalFrameworkBroadcasts,
                Constants.Diagnostics.Capabilities.EveryActiveNode,
                Constants.Diagnostics.Capabilities.BestEffortFallback,
                Constants.Diagnostics.Capabilities.BoundedSignalEgress
            ]);
        var broadcastBindings = frameworkBindings
            .Where(static binding => binding.Lane == CommunicationLane.FrameworkBroadcasts)
            .ToArray();
        builder.AddObservation(
            Constants.Diagnostics.Codes.FrameworkBroadcastNodesDiscovered,
            Constants.Diagnostics.Subjects.FrameworkBroadcastNodes,
            $"Koan registered {broadcastBindings.Length} node-scoped framework-broadcast binding(s); " +
            "each active node within provider reach receives its own copy.",
            Constants.Diagnostics.Reasons.TypedDiscovery,
            source);
        if (options is not null)
        {
            foreach (var transport in transportRoutes)
            {
                var subject = Constants.Diagnostics.Subjects.TransportBoundsFor(transport.Channel);
                if (transport.Adapter.Profile.Election == CommunicationElection.BuiltIn)
                {
                    builder.AddObservation(
                        Constants.Diagnostics.Codes.TransportBounds,
                        subject,
                        $"Process-local Transport/{transport.Channel} uses " +
                        $"{Constants.Transport.ProcessMemoryAssurance} acceptance, " +
                        $"{LocalGroupBounds(options, "receiver")}, a {options.HandlerTimeout} handler timeout, and " +
                        $"{PayloadLimit(transport)}; only a group whose backlog reaches its budget fails further " +
                        "deliveries, in settlement, and the sender never waits. " + Redelivery(transport.Adapter),
                        Constants.Diagnostics.Reasons.BoundedProcessMemory,
                        source);
                }
                else
                {
                    builder.AddObservation(
                        Constants.Diagnostics.Codes.TransportBounds,
                        subject,
                        $"Transport/{transport.Channel} uses '{transport.AdapterId}' with " +
                        $"{transport.Assurance} publisher acceptance, a {options.HandlerTimeout} handler timeout, " +
                        $"and {PayloadLimit(transport)}; handler settlement is " +
                        $"{(transport.Adapter.Profile.SettlementObservable ? "observable" : "not observable")} " +
                        "by the publisher. " + Redelivery(transport.Adapter),
                        transport.Reason,
                        source);
                }
            }

            foreach (var events in eventRoutes)
            {
                builder.AddObservation(
                    Constants.Diagnostics.Codes.EventsBounds,
                    Constants.Diagnostics.Subjects.EventsBoundsFor(events.Channel),
                    $"Events/{events.Channel} uses '{events.AdapterId}' with {events.Assurance} acceptance, " +
                    (events.Adapter.Profile.Election == CommunicationElection.BuiltIn ? LocalGroupBounds(options, "subscription") + ", " : "") +
                    $"a {options.HandlerTimeout} handler timeout, and {PayloadLimit(events)}; handler settlement is " +
                    $"{(events.Adapter.Profile.SettlementObservable ? "observable" : "not observable")}. " +
                    Redelivery(events.Adapter),
                    events.Adapter.Profile.Election == CommunicationElection.BuiltIn
                        ? Constants.Diagnostics.Reasons.BoundedProcessMemory
                        : events.Reason,
                    source);
            }
        }

        var bindings = handlers?.TransportReceivers ?? [];
        builder.AddObservation(
            Constants.Diagnostics.Codes.ReceiversDiscovered,
            Constants.Diagnostics.Subjects.Receivers,
            $"Koan discovered {bindings.Count} typed Entity Transport receiver group(s) across " +
            $"{transportRoutes.Length} declared channel(s).",
            Constants.Diagnostics.Reasons.TypedDiscovery,
            source);
        foreach (var binding in bindings)
        {
            foreach (var route in transportRoutes)
            {
                builder.AddObservation(
                    Constants.Diagnostics.Codes.ReceiverDiscovered,
                    Constants.Diagnostics.Subjects.ReceiverFor(route.Channel, binding.GroupIdentity),
                    $"{binding.GroupIdentity} receives isolated {binding.EntityType.FullName} snapshots on " +
                    $"Transport/{route.Channel} through '{route.AdapterId}'.",
                    Constants.Diagnostics.Reasons.TypedDiscovery,
                    source);
            }
        }

        var subscriptions = handlers?.EventSubscriptions ?? [];
        builder.AddObservation(
            Constants.Diagnostics.Codes.SubscriptionsDiscovered,
            Constants.Diagnostics.Subjects.Subscriptions,
            $"Koan discovered {subscriptions.Count} typed Entity Event subscription group(s) across " +
            $"{eventRoutes.Length} declared channel(s). " +
            "Zero subscriptions remain a valid zero-target occurrence.",
            Constants.Diagnostics.Reasons.TypedDiscovery,
            source);
        foreach (var subscription in subscriptions)
        {
            var detailsPosture = Attribute.IsDefined(
                subscription.EventType,
                typeof(EventDetailsRequiredAttribute),
                inherit: false)
                ? "requires explicit details"
                : "allows payloadless occurrences";
            foreach (var route in eventRoutes)
            {
                builder.AddObservation(
                    Constants.Diagnostics.Codes.SubscriptionDiscovered,
                    Constants.Diagnostics.Subjects.SubscriptionFor(route.Channel, subscription.GroupIdentity),
                    $"{subscription.GroupIdentity} handles {subscription.EventType.FullName} for isolated " +
                    $"{subscription.EntityType.FullName} snapshots on Events/{route.Channel} through " +
                    $"'{route.AdapterId}' and {detailsPosture}.",
                    Constants.Diagnostics.Reasons.TypedDiscovery,
                    source);
            }
        }

        builder.AddObservation(
            Constants.Diagnostics.Codes.ContextCarriage,
            Constants.Diagnostics.Subjects.Context,
            $"Entity Events and Transport capture and restore " +
            $"{carriers?.Descriptors.Count ?? 0} host context carrier(s).",
            Constants.Diagnostics.Reasons.HostContextCarriers,
            source);
    }

    /// <summary>What becomes of a failed Transport or Events delivery on <paramref name="adapter"/>.</summary>
    private static string Redelivery(ICommunicationAdapter adapter)
        => $"A failed delivery is redelivered up to {CommunicationRedelivery.Limit} times, counted " +
           (adapter is IBrokerRedelivery
               ? "by the provider"
               : "by message identity in memory, a count lost on restart") +
           ", then dead-lettered " +
           (adapter is IBrokerDeadLetter
               ? "by the provider."
               : "and lost: the provider has no dead-letter place, so Koan logs and counts it (degraded).");

    private static string LocalGroupBounds(CommunicationOptions options, string group)
        => $"a {options.InProcessBacklogBytes}-byte backlog budget and one sequential consumer per {group} group";

    private static string PayloadLimit(CommunicationRouteDecision route)
        => route.MaxPayloadBytes is { } limit
            ? $"a {limit}-byte transport payload limit"
            : "no transport payload limit";

    private static void AddContextGuarantees(
        KoanCompositionBuilder builder,
        CommunicationRouteDecision route,
        string lane,
        string source)
    {
        var subject = Constants.Diagnostics.Subjects.ContextGuaranteesFor(lane, route.Channel);
        builder.AddCapability(subject,
        [
            Constants.Diagnostics.Capabilities.LogicalContextEnforced,
            Constants.Diagnostics.Capabilities.TypedRouteScope,
            Constants.Diagnostics.Capabilities.SharedPhysicalTopology,
            Constants.Diagnostics.Capabilities.ConfidentialityNotProvided,
            $"context.ingress.{route.IngressTrust}"
        ]);
        builder.AddGuarantee(
            Constants.Diagnostics.Codes.ContextGuarantees,
            subject,
            $"{lane}/{route.Channel} restores composed context at {route.IngressTrust} ingress and re-binds hard " +
            "scope before application handlers; routing uses typed contract/groups, physical topology is " +
            "provider-shared, and Communication does not provide payload confidentiality.",
            Constants.Diagnostics.Reasons.ProviderTrustDeclaration,
            source);
    }
}
