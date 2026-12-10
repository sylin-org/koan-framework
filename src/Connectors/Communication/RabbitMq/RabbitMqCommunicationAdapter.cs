using System.Net.Security;
using System.Net.Sockets;
using Koan.Communication.Adapters;
using Koan.Communication.Connector.RabbitMq.Publishing;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Constants = Koan.Communication.Connector.RabbitMq.Infrastructure.Constants;

namespace Koan.Communication.Connector.RabbitMq;

/// <summary>
/// RabbitMQ carriage for Transport and the framework routes. Its node connects on its route
/// (<c>ConnectionStrings:RabbitMq</c> without the password, or <c>auto</c> for discovery) with the password as its
/// credential, after one AMQP handshake proves a broker is there. Publications share one confirm-tracking channel, and up
/// to <see cref="Constants.Broker.OutstandingConfirms"/> of them await their confirms together; the
/// <see cref="PublisherConfirmWindow"/> holds that bound. Every receiver group consumes on its own channel, so a slow or
/// hung group never holds another. The broker counts a group's failed deliveries (<see cref="IBrokerRedelivery"/>) and
/// keeps its dead letters in the group's own dead-letter queue (<see cref="IBrokerDeadLetter"/>).
/// </summary>
[ProviderPriority(100)]
internal sealed class RabbitMqCommunicationAdapter(
    IOptions<RabbitMqCommunicationOptions> options,
    IConfiguration configuration,
    IHostEnvironment environment,
    AdapterGraph graph,
    ILogger<RabbitMqCommunicationAdapter> logger)
    : ICommunicationAdapter, IAdapterProbe, IBrokerRedelivery, IBrokerDeadLetter
{
    private const string Correction = "Start RabbitMQ at this address, or configure ConnectionStrings:RabbitMq.";
    private static readonly byte[] ProtocolHeader = "AMQP\0\0\u0009\u0001"u8.ToArray();

    private static readonly CommunicationLane[] ClaimedLanes =
    [
        CommunicationLane.Transport,
        CommunicationLane.FrameworkSignals,
        CommunicationLane.FrameworkBroadcasts
    ];

    private IConnection? _connection;
    private IChannel? _publisher;
    private PublisherConfirmWindow? _confirms;
    private readonly Lock _binding = new();
    private ConsumerRegistration[] _consumers = [];
    private CommunicationNames? _names;
    private bool _provision;
    private int _advised;
    private string? _userId;
    private CommunicationProfile? _profile;

    public CommunicationProfile Profile => _profile ??= Describe();

    /// <summary>
    /// What the client's failures mean: a returned mandatory publication has no bound group; a confirm that did not
    /// arrive within the publish timeout timed out; refused credentials are unauthenticated; a broker that cannot be
    /// reached or a connection that closed is unreachable.
    /// </summary>
    internal static FailureMap Failures { get; } = new FailureMap()
        .For<PublishException>(
            static error => error.IsReturn ? [Constants.Broker.ReturnedCode] : [],
            (Constants.Broker.ReturnedCode, CommunicationFailure.NoRoute))
        .For<AuthenticationFailureException>(AdapterFailureKind.Unauthenticated)
        .For<BrokerUnreachableException>(AdapterFailureKind.Unreachable)
        .For<AlreadyClosedException>(AdapterFailureKind.Unreachable)
        .For<OperationCanceledException>(AdapterFailureKind.Timeout);

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => Ask(route, ct);

    /// <summary>
    /// The one RabbitMQ probe, for the node and for discovery: the AMQP 0-9-1 protocol header on the route's endpoint,
    /// answered by a broker's first frame. It never presents the credential.
    /// </summary>
    internal static async ValueTask<ProbeResult> Ask(string route, CancellationToken ct)
    {
        if (!Uri.TryCreate(route, UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps"))
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, "The RabbitMQ route is not an amqp:// or amqps:// URI.",
                "Use a URI such as 'amqp://user@localhost:5672/'.");
        }

        var secure = uri.Scheme == "amqps";
        var port = uri.IsDefaultPort || uri.Port <= 0 ? secure ? 5671 : Constants.Broker.AmqpPort : uri.Port;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, port, ct).ConfigureAwait(false);
            Stream stream = client.GetStream();
            if (secure)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = uri.Host }, ct)
                    .ConfigureAwait(false);
                stream = ssl;
            }

            await using var session = stream;
            await session.WriteAsync(ProtocolHeader, ct).ConfigureAwait(false);
            var first = new byte[1];
            var read = await session.ReadAsync(first, ct).ConfigureAwait(false);
            return read == 1 && first[0] == 1
                ? ProbeResult.Reached("RabbitMQ answered the AMQP handshake.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "The server at this address did not answer as AMQP 0-9-1.",
                    Correction);
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, Correction);
        }
    }

    public async Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(node);
        var endpoint = new UriBuilder(node.Route ?? throw new InvalidOperationException("The RabbitMQ node has no route."));
        if (string.IsNullOrEmpty(endpoint.UserName) && options.Value.Username is { Length: > 0 } user)
            endpoint.UserName = user;
        if (Interlocked.Exchange(ref _advised, 1) == 0)
            BrokerTransportSecurity.Advise(
                "RabbitMQ", endpoint.Host, string.Equals(endpoint.Scheme, "amqps", StringComparison.OrdinalIgnoreCase),
                environment, configuration, logger);
        var factory = new ConnectionFactory
        {
            Uri = endpoint.Uri,
            ClientProvidedName = names.Root,
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = Constants.Broker.NetworkRecoveryInterval,
            ConsumerDispatchConcurrency = 1
        };
        if (node.Credential is { } password) factory.Password = password.Reveal();
        _userId = factory.UserName;
        _names = names;
        _provision = ProvisioningGate.Allows(graph, consent: false);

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

        await Exchange(_publisher, names.Root, ct).ConfigureAwait(false);
        await Exchange(_publisher, names.DeadLetterRoot, ct).ConfigureAwait(false);
    }

    public async ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        var publisher = _publisher ?? throw NotOpen();
        var confirms = _confirms ?? throw NotOpen();
        var names = _names!;

        using var timeout = new CancellationTokenSource(options.Value.PublishTimeout, graph.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var body = publication.Payload;
        var properties = new BasicProperties
        {
            AppId = names.Root,
            ContentType = Constants.Broker.ContentType,
            DeliveryMode = DeliveryModes.Persistent,
            Type = $"{Constants.Broker.MessageTypePrefix}.{publication.Lane.ToString().ToLowerInvariant()}." +
                   Constants.Broker.MessageGeneration,
            UserId = _userId
        };

        await confirms.Publish(
                () => publisher.BasicPublishAsync(
                    names.Root,
                    names.Route(publication.Lane, publication.Channel, publication.ContractId),
                    mandatory: true,
                    properties,
                    body,
                    linked.Token),
                linked.Token)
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
    /// that counts failed deliveries and dead-letters to the group's own queue; a node broadcast's queue is ephemeral
    /// and its failures are dropped, because its owning module keeps a correctness fallback. Where the host may not
    /// provision, a durable group's queues must already exist.
    /// </summary>
    public async Task Bind(BoundQueue binding, DeliverySink sink, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(sink);
        var names = _names ?? throw NotOpen();
        var channel = await (_connection ?? throw NotOpen()).CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: false,
                    publisherConfirmationTrackingEnabled: false,
                    outstandingPublisherConfirmationsRateLimiter: null,
                    consumerDispatchConcurrency: 1),
                ct)
            .ConfigureAwait(false);
        var registration = new ConsumerRegistration(channel);
        lock (_binding) Volatile.Write(ref _consumers, [.. _consumers, registration]);
        await channel.BasicQosAsync(0, options.Value.Prefetch, global: false, ct).ConfigureAwait(false);

        var queue = names.Queue(binding);
        if (binding.Scope == CommunicationBindingScope.Node)
        {
            await channel.QueueDeclareAsync(queue, durable: false, exclusive: true, autoDelete: true, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        else
        {
            var deadLetters = DeadLetterName(binding);
            await Queue(channel, deadLetters, DeadLetterQueueArguments(), ct).ConfigureAwait(false);
            await Queue(channel, queue, GroupQueueArguments(names.DeadLetterRoot, queue), ct).ConfigureAwait(false);
            if (_provision)
            {
                await channel.QueueBindAsync(deadLetters, names.DeadLetterRoot, queue, cancellationToken: ct)
                    .ConfigureAwait(false);
            }
        }

        await channel.QueueBindAsync(
                queue,
                names.Root,
                names.Route(binding.Lane, binding.Channel, binding.ContractId),
                cancellationToken: ct)
            .ConfigureAwait(false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => Receive(sink, binding, channel, delivery);
        var consumerTag = await channel.BasicConsumeAsync(queue, autoAck: false, consumer, ct).ConfigureAwait(false);
        Volatile.Write(ref registration.ConsumerTag, consumerTag);
    }

    /// <summary>How many times the quorum queue returned the message before this delivery (<c>x-delivery-count</c>).</summary>
    public int DeliveryCount(Delivery delivery) => Received(delivery).Count;

    /// <summary>A dead-lettered delivery goes to its group's own dead-letter queue.</summary>
    public string DeadLetterName(BoundQueue queue) => (_names ?? throw NotOpen()).DeadLetter(queue);

    /// <summary>
    /// Applies Koan's settlement with the broker. A requeue is a reject the quorum queue counts, except for a delivery
    /// Koan returned unhandled because the host is stopping, which is a nack the broker returns without counting; a dead
    /// letter and a drop are rejects without requeue, which the group queue's dead-letter exchange routes and a node
    /// queue discards.
    /// </summary>
    public async ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
    {
        var (channel, tag, _) = Received(delivery);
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

    internal static Dictionary<string, object?> GroupQueueArguments(string deadLetterExchange, string queue)
        => new(StringComparer.Ordinal)
        {
            [Constants.Broker.QueueArguments.Type] = Constants.Broker.QueueArguments.Quorum,
            // A backstop only: Koan dead-letters past the redelivery limit before the queue's own limit applies.
            [Constants.Broker.QueueArguments.DeliveryLimit] = CommunicationRedelivery.Limit,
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

    private CommunicationProfile Describe()
    {
        var (route, password) = Split(configuration.GetConnectionString(Constants.Configuration.ConnectionStringName));
        return new CommunicationProfile(
            Constants.ProviderId,
            ClaimedLanes,
            CommunicationDeliveryAssurance.DurablyAcknowledged,
            ContextIngressTrust.Unverified)
        {
            References = [Constants.ProjectReference, Constants.PackageReference],
            MaxPayloadBytes = options.Value.MaxMessageBytes,
            Failures = Failures,
            Names = new NameGrammar { MaxBytes = Constants.Broker.MaxNameBytes },
            Route = route,
            DiscoveryService = Constants.Broker.ServiceName,
            Credential = CredentialResolver.Optional
                .FromOptions(Constants.Configuration.ConnectionStringPassword, password)
                .FromOptions(Constants.Configuration.Password, options.Value.Password)
        };
    }

    /// <summary>The connection string as a route without its password, and the password; <c>auto</c> when there is none.</summary>
    internal static (string Route, string? Password) Split(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
        {
            return ("auto", null);
        }

        if (!Uri.TryCreate(connectionString.Trim(), UriKind.Absolute, out var uri)) return (connectionString.Trim(), null);
        var builder = new UriBuilder(uri);
        var password = string.IsNullOrEmpty(builder.Password) ? null : Uri.UnescapeDataString(builder.Password);
        builder.Password = string.Empty;
        return (builder.Uri.ToString(), password);
    }

    private async Task Exchange(IChannel channel, string name, CancellationToken ct)
    {
        if (_provision)
        {
            await channel.ExchangeDeclareAsync(name, ExchangeType.Direct, durable: true, autoDelete: false,
                cancellationToken: ct).ConfigureAwait(false);
            return;
        }

        await Passively(() => channel.ExchangeDeclarePassiveAsync(name, ct), "exchange", name).ConfigureAwait(false);
    }

    private async Task Queue(IChannel channel, string name, Dictionary<string, object?> arguments, CancellationToken ct)
    {
        if (_provision)
        {
            await channel.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false,
                arguments: arguments, cancellationToken: ct).ConfigureAwait(false);
            return;
        }

        await Passively(() => channel.QueueDeclarePassiveAsync(name, ct), "queue", name).ConfigureAwait(false);
    }

    private static async Task Passively(Func<Task> check, string kind, string name)
    {
        try
        {
            await check().ConfigureAwait(false);
        }
        catch (OperationInterruptedException error) when (error.ShutdownReason?.ReplyCode == 404)
        {
            throw new InvalidOperationException(
                $"RabbitMQ {kind} '{name}' does not exist, and this host may not create it. {ProvisioningGate.Refusal}",
                error);
        }
    }

    private async Task Receive(
        DeliverySink sink,
        BoundQueue binding,
        IChannel channel,
        BasicDeliverEventArgs delivery)
    {
        try
        {
            var count = delivery.BasicProperties.Headers?.TryGetValue(Constants.Broker.DeliveryCountHeader, out var value) == true
                ? Convert.ToInt32(value)
                : 0;
            await sink.Deliver(new Delivery(binding, delivery.Body.ToArray(), new Arrival(channel, delivery.DeliveryTag, count)))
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

    private static Arrival Received(Delivery delivery)
        => delivery.Native as Arrival
           ?? throw new ArgumentException("The delivery was not received by RabbitMQ.", nameof(delivery));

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

    /// <summary>One delivery's channel, tag, and the broker's count of its earlier returns.</summary>
    private sealed record Arrival(IChannel Channel, ulong Tag, int Count);

    private sealed class ConsumerRegistration(IChannel channel)
    {
        public IChannel Channel { get; } = channel;
        public string? ConsumerTag;
    }
}
