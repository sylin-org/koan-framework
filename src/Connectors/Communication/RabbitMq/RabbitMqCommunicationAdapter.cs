using System.Security.Cryptography;
using System.Text;
using Koan.Communication.Adapters;
using Koan.Communication.Connector.RabbitMq.Publishing;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Constants = Koan.Communication.Connector.RabbitMq.Infrastructure.Constants;

namespace Koan.Communication.Connector.RabbitMq;

/// <summary>
/// RabbitMQ carriage for Transport and the framework routes. Publications share one confirm-tracking channel, and up
/// to <see cref="Constants.Broker.OutstandingConfirms"/> of them await their confirms together rather than one round
/// trip at a time; the adapter's <see cref="PublisherConfirmWindow"/> holds that bound across each awaited confirm. Every receiver group consumes on its own
/// channel, so a slow or hung group never holds another. A durable group's failed delivery is redelivered a bounded
/// number of times and then dead-lettered to that group's own dead-letter queue.
/// </summary>
[ProviderPriority(100)]
internal sealed class RabbitMqCommunicationAdapter(
    IOptions<RabbitMqCommunicationOptions> options,
    IServiceDiscoveryCoordinator discovery,
    ILogger<RabbitMqCommunicationAdapter> logger)
    : ICommunicationAdapter
{
    private static readonly CommunicationLane[] ClaimedLanes =
    [
        CommunicationLane.Transport,
        CommunicationLane.FrameworkSignals,
        CommunicationLane.FrameworkBroadcasts
    ];

    private IConnection? _connection;
    private IChannel? _publisher;
    private PublisherConfirmWindow? _confirms;
    private ConsumerRegistration[] _consumers = [];
    private string? _mesh;
    private string? _exchange;
    private string? _deadLetterExchange;
    private string? _userId;

    private CommunicationProfile? _profile;

    public CommunicationProfile Profile => _profile ??= new(
        Constants.ProviderId,
        ClaimedLanes,
        CommunicationDeliveryAssurance.DurablyAcknowledged,
        ContextIngressTrust.Unverified)
    {
        References = [Constants.ProjectReference, Constants.PackageReference],
        MaxPayloadBytes = options.Value.MaxMessageBytes,
        Failures = Failures
    };

    /// <summary>
    /// What the client's failures mean: a returned mandatory publication has no bound group; a confirm that did not
    /// arrive within the publish timeout timed out; a broker that cannot be reached or a connection that closed is
    /// unreachable.
    /// </summary>
    internal static FailureMap Failures { get; } = new FailureMap()
        .For<PublishException>(
            static error => error.IsReturn ? [Constants.Broker.ReturnedCode] : [],
            (Constants.Broker.ReturnedCode, CommunicationFailure.NoRoute))
        .For<BrokerUnreachableException>(AdapterFailureKind.Unreachable)
        .For<AlreadyClosedException>(AdapterFailureKind.Unreachable)
        .For<OperationCanceledException>(AdapterFailureKind.Timeout);

    public async Task Open(string mesh, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mesh);
        var endpoint = await ResolveEndpoint(ct).ConfigureAwait(false);
        var factory = new ConnectionFactory
        {
            Uri = new Uri(endpoint),
            ClientProvidedName = $"{Constants.Broker.ClientNamePrefix}.{Topology.Slug(mesh)}",
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = Constants.Broker.NetworkRecoveryInterval,
            ConsumerDispatchConcurrency = 1
        };
        _userId = factory.UserName;
        _mesh = mesh;
        _exchange = Topology.Exchange(mesh);
        _deadLetterExchange = Topology.DeadLetterExchange(mesh);

        _connection = await factory.CreateConnectionAsync(ct).ConfigureAwait(false);
        _confirms = new PublisherConfirmWindow(Constants.Broker.OutstandingConfirms);
        // The client's own outstanding-confirmation limiter is off: it releases its lease once the frame is
        // written, before the confirm, so it cannot bound outstanding confirms. The confirm window does.
        _publisher = await _connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true,
                    outstandingPublisherConfirmationsRateLimiter: null,
                    consumerDispatchConcurrency: null),
                ct)
            .ConfigureAwait(false);

        await _publisher.ExchangeDeclareAsync(
                _exchange,
                ExchangeType.Direct,
                durable: true,
                autoDelete: false,
                cancellationToken: ct)
            .ConfigureAwait(false);
        await _publisher.ExchangeDeclareAsync(
                _deadLetterExchange,
                ExchangeType.Direct,
                durable: true,
                autoDelete: false,
                cancellationToken: ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        var publisher = _publisher ?? throw NotOpen();
        var confirms = _confirms ?? throw NotOpen();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Value.PublishTimeout);
        var body = publication.Payload;
        var properties = new BasicProperties
        {
            AppId = _exchange,
            ContentType = Constants.Broker.ContentType,
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = publication.MessageId,
            Type = Topology.MessageType(publication.Lane),
            UserId = _userId
        };

        await confirms.Publish(
                () => publisher.BasicPublishAsync(
                    _exchange!,
                    Topology.Route(publication.Lane, publication.Channel, publication.ContractId),
                    mandatory: true,
                    properties,
                    body,
                    timeout.Token),
                timeout.Token)
            .ConfigureAwait(false);

        return new CommunicationAdapterAcceptance(TargetGroups: null, SettlementObservable: false);
    }

    /// <summary>Cancels every consumer, then closes the channels and the connection.</summary>
    public async Task Close(CancellationToken ct)
    {
        foreach (var registration in Volatile.Read(ref _consumers))
        {
            var consumerTag = Volatile.Read(ref registration.ConsumerTag);
            if (string.IsNullOrEmpty(consumerTag) || !registration.Channel.IsOpen) continue;
            try
            {
                await registration.Channel.BasicCancelAsync(consumerTag, noWait: false, ct).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                logger.LogDebug(error, "RabbitMQ could not cancel consumer {ConsumerTag} during stop.", consumerTag);
            }
        }

        await DisposeBrokerObjects(ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => new(DisposeBrokerObjects());

    /// <summary>
    /// Declares the group's queue and consumes it on a channel of its own. A durable group's queue is a quorum queue
    /// that counts failed deliveries and dead-letters past <see cref="Constants.Broker.DeliveryLimit"/>; a node
    /// broadcast's queue is ephemeral and its failures are dropped, because its owning module keeps a correctness
    /// fallback.
    /// </summary>
    public async Task Bind(BoundQueue binding, DeliverySink sink, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(sink);
        var channel = await (_connection ?? throw NotOpen()).CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: false,
                    publisherConfirmationTrackingEnabled: false,
                    outstandingPublisherConfirmationsRateLimiter: null,
                    consumerDispatchConcurrency: 1),
                ct)
            .ConfigureAwait(false);
        var registration = new ConsumerRegistration(channel);
        Volatile.Write(ref _consumers, [.. Volatile.Read(ref _consumers), registration]);
        await channel.BasicQosAsync(0, options.Value.Prefetch, global: false, ct).ConfigureAwait(false);

        var queue = Topology.Queue(_mesh!, binding);
        var nodeScoped = binding.Scope == CommunicationBindingScope.Node;
        if (nodeScoped)
        {
            await channel.QueueDeclareAsync(
                    queue,
                    durable: false,
                    exclusive: true,
                    autoDelete: true,
                    cancellationToken: ct)
                .ConfigureAwait(false);
        }
        else
        {
            var deadLetters = Topology.DeadLetterQueue(_mesh!, binding);
            await channel.QueueDeclareAsync(
                    deadLetters,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: Topology.DeadLetterQueueArguments(),
                    cancellationToken: ct)
                .ConfigureAwait(false);
            await channel.QueueBindAsync(deadLetters, _deadLetterExchange!, queue, cancellationToken: ct)
                .ConfigureAwait(false);
            await channel.QueueDeclareAsync(
                    queue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: Topology.GroupQueueArguments(_deadLetterExchange!, queue),
                    cancellationToken: ct)
                .ConfigureAwait(false);
        }

        await channel.QueueBindAsync(
                queue,
                _exchange!,
                Topology.Route(binding.Lane, binding.Channel, binding.ContractId),
                cancellationToken: ct)
            .ConfigureAwait(false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => Receive(sink, binding, channel, delivery);
        var consumerTag = await channel.BasicConsumeAsync(queue, autoAck: false, consumer, ct).ConfigureAwait(false);
        Volatile.Write(ref registration.ConsumerTag, consumerTag);
    }

    private async Task Receive(
        DeliverySink sink,
        BoundQueue binding,
        IChannel channel,
        BasicDeliverEventArgs delivery)
    {
        try
        {
            await sink.Deliver(new Delivery(binding, delivery.Body.ToArray(), new Received(channel, delivery.DeliveryTag)))
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            logger.LogError(
                "RabbitMQ Communication receiver group {BindingId} failed: {Error}",
                binding.Id,
                Koan.Core.Redactor.DeIdentify(error.Message));
        }
    }

    /// <summary>
    /// Applies Koan's settlement with the broker. A requeue is a reject the quorum queue counts toward its delivery
    /// limit, except for a delivery Koan returned unhandled because the host is stopping, which is a nack the broker
    /// returns without counting; a dead letter and a drop are rejects without requeue, which the group queue's
    /// dead-letter exchange routes and a node queue discards.
    /// </summary>
    public async ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
    {
        var (channel, tag) = delivery.Native as Received
                             ?? throw new ArgumentException("The delivery was not received by RabbitMQ.", nameof(delivery));
        switch (settlement)
        {
            case Settlement.Ack:
                await channel.BasicAckAsync(tag, multiple: false, ct).ConfigureAwait(false);
                break;
            case Settlement.Requeue when delivery.Interrupted:
                await channel.BasicNackAsync(tag, multiple: false, requeue: true, ct).ConfigureAwait(false);
                break;
            case Settlement.Requeue:
                await channel.BasicRejectAsync(tag, requeue: true, ct).ConfigureAwait(false);
                break;
            default:
                await channel.BasicRejectAsync(tag, requeue: false, ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task<string> ResolveEndpoint(CancellationToken ct)
    {
        var result = await discovery.DiscoverService(
                Constants.Broker.ServiceName,
                new DiscoveryContext
                {
                    OrchestrationMode = KoanEnv.OrchestrationMode,
                    RequireHealthValidation = true,
                    HealthCheckTimeout = Constants.Broker.DiscoveryHealthTimeout
                },
                ct)
            .ConfigureAwait(false);
        if (!result.IsSuccessful || string.IsNullOrWhiteSpace(result.ServiceUrl))
            throw new InvalidOperationException("RabbitMQ service discovery found no reachable endpoint.");
        return result.ServiceUrl;
    }

    private static InvalidOperationException NotOpen()
        => new("RabbitMQ Communication is not open; Koan opens it before it binds or publishes.");

    private async Task DisposeBrokerObjects(CancellationToken ct = default)
    {
        var consumers = Interlocked.Exchange(ref _consumers, Array.Empty<ConsumerRegistration>());
        var publisher = Interlocked.Exchange(ref _publisher, null);
        var connection = Interlocked.Exchange(ref _connection, null);
        var confirms = Interlocked.Exchange(ref _confirms, null);
        foreach (var consumer in consumers) await Close(consumer.Channel, ct).ConfigureAwait(false);
        if (publisher is not null) await Close(publisher, ct).ConfigureAwait(false);
        if (connection is not null)
        {
            try { if (connection.IsOpen) await connection.CloseAsync(ct).ConfigureAwait(false); }
            catch { }
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        if (confirms is not null) await confirms.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task Close(IChannel channel, CancellationToken ct)
    {
        try { if (channel.IsOpen) await channel.CloseAsync(ct).ConfigureAwait(false); }
        catch { }
        await channel.DisposeAsync().ConfigureAwait(false);
    }

    private sealed record Received(IChannel Channel, ulong Tag);

    private sealed class ConsumerRegistration(IChannel channel)
    {
        public IChannel Channel { get; } = channel;
        public string? ConsumerTag;
    }

    internal static class Topology
    {
        internal static string Exchange(string meshId)
            => $"{Constants.Broker.ExchangePrefix}.{Slug(meshId)}.{Constants.Broker.ExchangeGeneration}";

        internal static string DeadLetterExchange(string meshId)
            => $"{Exchange(meshId)}.{Constants.Broker.DeadLetterSuffix}";

        internal static string Queue(string meshId, BoundQueue binding)
            => $"{Exchange(meshId)}.{Lane(binding.Lane)}.channel.{Hash(binding.Channel)}.group." +
               $"{Hash(binding.GroupId)}.{Hash(binding.ContractId)}";

        /// <summary>The receiver group's own dead-letter queue, bound to the mesh's dead-letter exchange by the group queue's name.</summary>
        internal static string DeadLetterQueue(string meshId, BoundQueue binding)
            => $"{Queue(meshId, binding)}.{Constants.Broker.DeadLetterSuffix}";

        internal static Dictionary<string, object?> GroupQueueArguments(string deadLetterExchange, string queue)
            => new(StringComparer.Ordinal)
            {
                [Constants.Broker.QueueArguments.Type] = Constants.Broker.QueueArguments.Quorum,
                [Constants.Broker.QueueArguments.DeliveryLimit] = Constants.Broker.DeliveryLimit,
                [Constants.Broker.QueueArguments.DeadLetterExchange] = deadLetterExchange,
                [Constants.Broker.QueueArguments.DeadLetterRoutingKey] = queue,
                [Constants.Broker.QueueArguments.DeadLetterStrategy] = Constants.Broker.QueueArguments.AtLeastOnce,
                [Constants.Broker.QueueArguments.Overflow] = Constants.Broker.QueueArguments.RejectPublish
            };

        internal static Dictionary<string, object?> DeadLetterQueueArguments()
            => new(StringComparer.Ordinal)
            {
                [Constants.Broker.QueueArguments.Type] = Constants.Broker.QueueArguments.Quorum
            };

        internal static string Route(CommunicationLane lane, string channel, string contractId)
            => $"{Lane(lane)}.channel.{Hash(channel)}.contract.{Hash(contractId)}";

        internal static string MessageType(CommunicationLane lane)
            => $"{Constants.Broker.MessageTypePrefix}.{Lane(lane)}.{Constants.Broker.MessageGeneration}";

        private static string Lane(CommunicationLane lane) => lane.ToString().ToLowerInvariant();

        internal static string Slug(string value)
        {
            var chars = value.ToLowerInvariant()
                .Select(static ch => char.IsLetterOrDigit(ch) ? ch : '-')
                .ToArray();
            var normalized = new string(chars).Trim('-');
            return string.IsNullOrWhiteSpace(normalized) ? Constants.Broker.DefaultApplicationSlug : normalized;
        }

        private static string Hash(string value)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24].ToLowerInvariant();
    }
}
