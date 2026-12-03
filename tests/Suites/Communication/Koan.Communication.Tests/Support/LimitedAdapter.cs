namespace Koan.Communication.Tests.Support;

/// <summary>
/// An external provider whose transport carries at most <paramref name="maxPayloadBytes"/> per publication. Pin it with
/// <c>TransportProvider</c> or <c>EventsProvider = "limited"</c>.
/// </summary>
public sealed class LimitedAdapter(int maxPayloadBytes) : ICommunicationAdapter
{
    public CommunicationProfile Profile { get; } = new(
        "limited",
        [CommunicationLane.Transport, CommunicationLane.Events],
        CommunicationDeliveryAssurance.Acknowledged,
        Koan.Core.Context.ContextIngressTrust.Authenticated)
    {
        References = ["Sylin.Koan.Communication.Connector.Limited"],
        MaxPayloadBytes = maxPayloadBytes
    };

    public int PublishCount;

    public Task Open(CommunicationNames names, Koan.Core.Nodes.AdapterNode node, CancellationToken ct)
    {
        return Task.CompletedTask;
    }

    public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => Task.CompletedTask;

    public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        Interlocked.Increment(ref PublishCount);
        return ValueTask.FromResult(new CommunicationAdapterAcceptance(null, SettlementObservable: false));
    }

    public Task Close(CancellationToken ct)
    {
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
