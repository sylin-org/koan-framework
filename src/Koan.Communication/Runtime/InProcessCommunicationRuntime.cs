using Koan.Communication.Adapters;
using Koan.Communication.Infrastructure;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Communication.Runtime;

/// <summary>
/// The built-in process-local provider: a route table of the layer's inboxes (T4). Every bound receiver, subscription,
/// or framework group owns one <see cref="BoundedInbox"/>, so a slow or hung handler holds only its own group and each
/// group receives its deliveries in publication order. Publication never waits; a group whose backlog reaches
/// <see cref="CommunicationOptions.InProcessBacklogBytes"/> refuses further deliveries, failed in settlement, while the
/// publisher and every other group carry on. A requeued delivery goes back to its inbox.
/// </summary>
[ProviderPriority(int.MinValue)]
internal sealed class InProcessCommunicationRuntime : ICommunicationAdapter
{
    private static readonly CommunicationProfile AdapterProfile = new(
        "in-process",
        [
            CommunicationLane.Events,
            CommunicationLane.Transport,
            CommunicationLane.FrameworkSignals,
            CommunicationLane.FrameworkBroadcasts
        ],
        CommunicationDeliveryAssurance.ProcessMemory,
        ContextIngressTrust.HostTrusted)
    {
        Election = CommunicationElection.BuiltIn,
        SettlementObservable = true
    };

    private readonly long _backlogBytes;
    private readonly ILogger<InProcessCommunicationRuntime> _logger;
    private readonly Lock _binding = new();
    private IReadOnlyDictionary<RouteKey, BoundedInbox[]> _routes = new Dictionary<RouteKey, BoundedInbox[]>();

    public InProcessCommunicationRuntime(
        IOptions<CommunicationOptions> options,
        ILogger<InProcessCommunicationRuntime> logger)
    {
        _backlogBytes = options.Value.InProcessBacklogBytes;
        _logger = logger;
    }

    public CommunicationProfile Profile => AdapterProfile;

    public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct) => Task.CompletedTask;

    public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct)
    {
        var inbox = new BoundedInbox(queue, sink, _backlogBytes, Constants.Configuration.InProcessBacklogBytes, _logger);
        var key = new RouteKey(queue.Lane, queue.Channel, queue.ContractId);
        lock (_binding)
        {
            var routes = new Dictionary<RouteKey, BoundedInbox[]>(_routes);
            routes[key] = routes.TryGetValue(key, out var bound) ? [.. bound, inbox] : [inbox];
            Volatile.Write(ref _routes, routes);
        }

        return Task.CompletedTask;
    }

    public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
    {
        ((BoundedInbox)delivery.Native!).Settle(delivery, settlement);
        return ValueTask.CompletedTask;
    }

    public ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var targets = _routes.GetValueOrDefault(
            new RouteKey(publication.Lane, publication.Channel, publication.ContractId)) ?? [];
        foreach (var inbox in targets)
            inbox.Offer(new Delivery(inbox.Queue, publication.Payload, inbox) { Operation = publication.Operation });
        return ValueTask.FromResult(new CommunicationAdapterAcceptance(targets.Length, SettlementObservable: true));
    }

    /// <summary>Closes every inbox: a delivery still waiting fails, and a handler still running is abandoned.</summary>
    public Task Close(CancellationToken ct)
        => Task.WhenAll(_routes.Values.SelectMany(static inboxes => inboxes).Select(static inbox => inbox.Close()));

    public ValueTask DisposeAsync() => new(Close(CancellationToken.None));

    private readonly record struct RouteKey(CommunicationLane Lane, string Channel, string ContractId);
}
