using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;

namespace Koan.Communication.Adapters;

/// <summary>The semantic lanes a Communication adapter can faithfully carry.</summary>
public enum CommunicationLane
{
    Events,
    Transport,
    /// <summary>
    /// Framework-owned, non-application signals such as a Jobs wake hint. This infrastructure lane does not
    /// add an arbitrary-object Messaging surface to Entity or application code.
    /// </summary>
    FrameworkSignals,
    /// <summary>
    /// Framework-owned signals delivered once to every active node within the elected provider's reach.
    /// This differs from <see cref="FrameworkSignals"/>, whose stable receiver groups may compete across replicas.
    /// </summary>
    FrameworkBroadcasts
}

/// <summary>The point at which an adapter reports publication acceptance.</summary>
public enum CommunicationDeliveryAssurance
{
    ProcessMemory = 0,
    BestEffort = 1,
    Acknowledged = 2,
    DurablyAcknowledged = 3
}

/// <summary>The lifetime and fan-out identity represented by one receiver binding.</summary>
public enum CommunicationBindingScope
{
    /// <summary>Replicas with the same group identity compete for each publication.</summary>
    ConsumerGroup,
    /// <summary>Each active node owns an ephemeral binding and receives its own copy.</summary>
    Node
}

/// <summary>How an adapter enters election when no deployment pin names it.</summary>
public enum CommunicationElection
{
    /// <summary>Elected only when the application references its package directly.</summary>
    Referenced,

    /// <summary>Replaces the built-in floor when its owning engine activates it; listing no lanes keeps it dormant.</summary>
    Layered,

    /// <summary>The floor: elected when nothing else is.</summary>
    BuiltIn
}

/// <summary>
/// What a Communication adapter is, as values (messaging layer 4): its identity for election, the lanes it carries, the
/// assurance at which it reports acceptance, the ingress trust its transport gives before Koan's signature, whether a
/// publisher observes settlement, and the largest publication it carries. Listing a lane is the promise the lane's
/// conformance specs hold the adapter to; there is no separate capability flag.
/// </summary>
/// <param name="Id">The provider id that pins, facts and acceptances name.</param>
/// <param name="Lanes">The lanes it carries.</param>
/// <param name="Assurance">The point at which it reports a publication accepted; election prefers the stronger.</param>
/// <param name="IngressTrust">
/// What its transport gives before Koan's signature: an adapter over a network declares
/// <see cref="ContextIngressTrust.Unverified"/>, and Koan earns <see cref="ContextIngressTrust.Authenticated"/> by
/// signing.
/// </param>
public sealed record CommunicationProfile(
    string Id,
    IReadOnlyList<CommunicationLane> Lanes,
    CommunicationDeliveryAssurance Assurance,
    ContextIngressTrust IngressTrust)
{
    /// <summary>How it enters election; <see cref="CommunicationElection.Referenced"/> unless it says otherwise.</summary>
    public CommunicationElection Election { get; init; } = CommunicationElection.Referenced;

    /// <summary>The package and project identities whose direct reference states the application's intent.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Other names a deployment pin may use.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>Whether acceptance reports the target groups and the publisher can wait for settlement.</summary>
    public bool SettlementObservable { get; init; }

    /// <summary>
    /// The largest publication its transport carries, in bytes; Koan refuses a larger one before the adapter is called.
    /// Null declares no limit.
    /// </summary>
    public int? MaxPayloadBytes { get; init; }

    /// <summary>
    /// What its transport's failures mean. Koan classifies what a publication throws through it, so the adapter never
    /// catches to classify; messaging's own kinds are <see cref="CommunicationFailure"/>'s.
    /// </summary>
    public FailureMap Failures { get; init; } = new();

    /// <summary>
    /// The grammar of the names its broker accepts (an AMQP name is at most 255 bytes); the layer issues every name in it
    /// (<see cref="CommunicationNames"/>).
    /// </summary>
    public NameGrammar Names { get; init; } = NameGrammar.Unbounded;

    /// <summary>
    /// Where its node connects: a route without its secret, or <c>auto</c> to ask discovery for
    /// <see cref="DiscoveryService"/>; null when it connects to nothing. The node probes it, when the adapter is an
    /// <see cref="IAdapterProbe"/>, before it opens.
    /// </summary>
    public string? Route { get; init; }

    /// <summary>The service discovery looks for when <see cref="Route"/> is <c>auto</c>.</summary>
    public string? DiscoveryService { get; init; }

    /// <summary>Where its credential comes from; the node resolves it and <see cref="ICommunicationAdapter.Open"/>
    /// presents it.</summary>
    public CredentialResolver Credential { get; init; } = CredentialResolver.NoneExpected;
}

/// <summary>Messaging's redelivery mandate (messaging 3, "Redelivery").</summary>
public static class CommunicationRedelivery
{
    /// <summary>How many times a failed Transport or Events delivery is redelivered before it is dead-lettered.</summary>
    public const int Limit = 5;
}

/// <summary>The failure kinds messaging adds over core's (messaging layer 3, "Failure").</summary>
public enum CommunicationFailureKind
{
    /// <summary>A Transport or framework-signal publication found no bound receiver group; refines
    /// <see cref="AdapterFailureKind.NotFound"/>.</summary>
    NoRoute,

    /// <summary>An envelope's mesh signature is missing or does not verify; refines
    /// <see cref="AdapterFailureKind.Unauthenticated"/>. Its delivery is dead-lettered, never redelivered.</summary>
    IngressRejected
}

/// <summary>Messaging's failure meanings, each over the core kind it refines.</summary>
public static class CommunicationFailure
{
    /// <summary>No bound receiver group.</summary>
    public static FailureMeaning NoRoute { get; } =
        new(AdapterFailureKind.NotFound, CommunicationFailureKind.NoRoute);

    /// <summary>The envelope's mesh signature is missing or does not verify.</summary>
    public static FailureMeaning IngressRejected { get; } =
        new(AdapterFailureKind.Unauthenticated, CommunicationFailureKind.IngressRejected);
}

/// <summary>
/// One stable receiver group an elected adapter binds once, with every name Koan built for it: the mesh it belongs to,
/// the lane, channel and contract it receives, and the group whose replicas compete for it.
/// </summary>
public sealed record BoundQueue(
    string Mesh,
    string Id,
    CommunicationLane Lane,
    string Channel,
    string ContractId,
    string GroupId,
    CommunicationBindingScope Scope = CommunicationBindingScope.ConsumerGroup);

/// <summary>One host-encoded publication. Adapters route the bytes but never interpret Entity or context axes.</summary>
public sealed class CommunicationAdapterPublication
{
    internal CommunicationAdapterPublication(
        CommunicationLane lane,
        string channel,
        string contractId,
        string messageId,
        ReadOnlyMemory<byte> payload,
        Runtime.CommunicationOperation operation)
    {
        Lane = lane;
        Channel = channel;
        ContractId = contractId;
        MessageId = messageId;
        Payload = payload;
        Operation = operation;
    }

    public CommunicationLane Lane { get; }
    public string Channel { get; }
    public string ContractId { get; }
    public string MessageId { get; }
    public ReadOnlyMemory<byte> Payload { get; }
    internal Runtime.CommunicationOperation Operation { get; }
}

/// <summary>What an adapter knows at the publisher boundary after accepting one item.</summary>
public sealed record CommunicationAdapterAcceptance(
    int? TargetGroups,
    bool SettlementObservable);

/// <summary>The terminal result of one inbound group invocation, from which Koan decides the settlement.</summary>
internal enum CommunicationDeliveryOutcome
{
    Delivered,
    Filtered,
    Failed,

    /// <summary>The envelope's mesh signature is missing or does not verify: redelivery cannot make it valid.</summary>
    IngressRejected
}

/// <summary>
/// What the layer's dispatch made of one delivery: its <paramref name="Outcome"/>, and the message identity its envelope
/// carries (operation and ordinal), by which the layer counts its redeliveries; null when the envelope never decoded.
/// </summary>
internal readonly record struct CommunicationDispatch(CommunicationDeliveryOutcome Outcome, string? MessageId = null);

/// <summary>What becomes of one delivery once Koan has handled it; the adapter applies it natively.</summary>
public enum Settlement
{
    /// <summary>Handled (or filtered out): remove it.</summary>
    Ack,

    /// <summary>Not handled: return it to its queue to be delivered again.</summary>
    Requeue,

    /// <summary>Never to be handled: move it where an operator can see it, or drop it where the transport has no such place.</summary>
    DeadLetter,

    /// <summary>Not handled, and not to be retried: remove it.</summary>
    Drop
}

/// <summary>
/// One message an adapter received for a <see cref="BoundQueue"/>: its bytes, and the adapter's own handle for settling
/// it (a delivery tag, a stream position), which Koan passes back to <see cref="ICommunicationAdapter.Settle"/>.
/// </summary>
public sealed class Delivery
{
    private int _claimed;

    /// <summary>Creates a delivery.</summary>
    /// <param name="queue">The queue it arrived on.</param>
    /// <param name="payload">The bytes the publisher's adapter carried.</param>
    /// <param name="native">The adapter's handle for settling it, or null when it needs none.</param>
    public Delivery(BoundQueue queue, ReadOnlyMemory<byte> payload, object? native = null)
    {
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Payload = payload;
        Native = native;
    }

    /// <summary>The queue it arrived on.</summary>
    public BoundQueue Queue { get; }

    /// <summary>The bytes the publisher's adapter carried.</summary>
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>The adapter's handle for settling it.</summary>
    public object? Native { get; }

    /// <summary>The publication's operation, where the transport is this process and settlement is observable.</summary>
    internal Runtime.CommunicationOperation? Operation { get; init; }

    /// <summary>
    /// Whether Koan returned it without handling it because the host is stopping: a broker that counts failed deliveries
    /// toward a limit need not count this one.
    /// </summary>
    public bool Interrupted { get; internal set; }

    /// <summary>Claims the delivery's outcome once: by the handler that finished it, or by a stop that abandoned it.</summary>
    internal bool Claim() => Interlocked.Exchange(ref _claimed, 1) == 0;
}

/// <summary>
/// Where an adapter hands each delivery of a bound queue. <see cref="Deliver"/> verifies the envelope, runs the
/// receiver group's handler under the host's handler timeout, decides the <see cref="Settlement"/> and asks the adapter
/// to <see cref="ICommunicationAdapter.Settle"/> it, all before it returns. An adapter that awaits it before taking the
/// queue's next delivery bounds the queue's concurrency, even for a handler that ignores cancellation.
/// </summary>
public sealed class DeliverySink
{
    private readonly Func<Delivery, CancellationToken, Task<Settlement>> _deliver;

    internal DeliverySink(Func<Delivery, CancellationToken, Task<Settlement>> deliver) => _deliver = deliver;

    /// <summary>Handles and settles one delivery; returns the settlement applied.</summary>
    /// <param name="delivery">The delivery.</param>
    /// <param name="ct">Cancels the handler, together with Koan's own stop.</param>
    public Task<Settlement> Deliver(Delivery delivery, CancellationToken ct = default) => _deliver(delivery, ct);
}

/// <summary>
/// A transport that counts how often it has delivered a message (messaging 4, mechanism). Koan reads the count to decide
/// redelivery, so it survives a consumer restart. Without it the layer counts by message identity in memory, a count
/// lost on restart, and facts say so.
/// </summary>
public interface IBrokerRedelivery
{
    /// <summary>How many times <paramref name="delivery"/>'s message was delivered before this delivery.</summary>
    int DeliveryCount(Delivery delivery);
}

/// <summary>
/// A transport with a dead-letter place (messaging 4, guarantee): <see cref="Settlement.DeadLetter"/> moves the message
/// there, where it survives for an operator. Without it the layer logs and counts each dead letter, which is lost, and
/// facts record the degraded guarantee.
/// </summary>
public interface IBrokerDeadLetter
{
    /// <summary>Where a dead-lettered message of <paramref name="queue"/> goes.</summary>
    string DeadLetterName(BoundQueue queue);
}

/// <summary>
/// The connector seam (messaging layer 2): an adapter moves opaque bytes. Koan elects it by its
/// <see cref="Profile"/>, opens it, binds each of its queues to a <see cref="DeliverySink"/>, publishes through it, and
/// closes it. Business applications use Entity Events and Transport instead.
/// </summary>
/// <remarks>
/// Koan calls <see cref="Open"/>, then <see cref="Bind"/> once per queue, then <see cref="Close"/>, one at a time; an
/// adapter keeps no lifecycle state of its own. After a failed <see cref="Open"/> or <see cref="Bind"/> Koan calls
/// <see cref="Close"/>, and opens it again on the node's next attempt. Publications start once the adapter's node is
/// ready.
/// </remarks>
public interface ICommunicationAdapter : IAsyncDisposable
{
    /// <summary>What the adapter is.</summary>
    CommunicationProfile Profile { get; }

    /// <summary>
    /// Connects on its node's resolved route, with its credential, and declares what every queue shares, by the names
    /// the layer issued for the mesh.
    /// </summary>
    /// <param name="names">The names the layer issues for the mesh, in the adapter's grammar.</param>
    /// <param name="node">The adapter's node: its resolved <see cref="AdapterNode.Route"/> and
    /// <see cref="AdapterNode.Credential"/>.</param>
    /// <param name="ct">Cancels the open.</param>
    Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct);

    /// <summary>Provisions <paramref name="queue"/> and starts handing its deliveries to <paramref name="sink"/>.</summary>
    /// <remarks>Bind may run concurrently for one node's groups, after <see cref="Open"/> has returned.</remarks>
    Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct);

    /// <summary>Publishes one encoded publication.</summary>
    ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct);

    /// <summary>Applies Koan's <paramref name="settlement"/> to <paramref name="delivery"/> natively.</summary>
    ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct);

    /// <summary>
    /// Stops taking deliveries and releases the connection. Koan has already drained the deliveries it was handed, within
    /// its bound; a handler still running is abandoned, and its delivery is the transport's to return.
    /// </summary>
    Task Close(CancellationToken ct);
}
