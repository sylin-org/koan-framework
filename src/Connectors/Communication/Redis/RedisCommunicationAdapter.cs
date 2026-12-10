using Koan.Communication.Adapters;
using Koan.Communication.Runtime;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Redis;
using Koan.Redis.Options;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Communication.Connector.Redis;

/// <summary>
/// FrameworkBroadcasts over Redis pub/sub on the shared Redis backend (messaging 7): every subscribed node gets its own
/// copy, held in one <see cref="BoundedInbox"/> per bound queue. It offers the lane only while the backend has a route;
/// without one it offers nothing and the built-in floor carries broadcasts. Its node reaches the route with the
/// backend's own probe, and its channels are the layer's names.
/// </summary>
[ProviderPriority(Priority)]
internal sealed class RedisCommunicationAdapter : ICommunicationAdapter, IAdapterProbe
{
    internal const string ProviderId = "redis";
    internal const string Section = "Koan:Communication:Redis";

    /// <summary>Its rank among the layered broadcast candidates; a directly referenced provider still wins the lane by
    /// intent.</summary>
    private const int Priority = 200;

    private readonly RedisAdapter _backend;
    private readonly IServiceProvider _services;
    private readonly long _backlog;
    private readonly ILogger<RedisCommunicationAdapter> _logger;
    private readonly List<(ChannelMessageQueue Subscription, BoundedInbox Inbox)> _bound = [];
    private CommunicationNames? _names;
    private ISubscriber? _subscriber;
    private int _advised;

    public RedisCommunicationAdapter(
        IOptions<RedisOptions> redis,
        IOptions<RedisCommunicationOptions> options,
        RedisAdapter backend,
        IServiceProvider services,
        ILogger<RedisCommunicationAdapter> logger)
    {
        _backend = backend;
        _services = services;
        _backlog = options.Value.BacklogBytes;
        _logger = logger;
        var node = backend.Declare(redis.Value.ConnectionString);
        var routed = !string.Equals(node.Route, "auto", StringComparison.Ordinal);
        if (!routed)
            logger.LogWarning(
                "Koan Communication Redis offers no broadcasts: the Redis backend has no route, so the built-in floor " +
                "carries them. Configure ConnectionStrings:Redis or start Redis where discovery looks.");
        Profile = new CommunicationProfile(
            ProviderId,
            routed ? [CommunicationLane.FrameworkBroadcasts] : [],
            CommunicationDeliveryAssurance.BestEffort,
            ContextIngressTrust.Unverified)
        {
            Election = CommunicationElection.Layered,
            References = ["Koan.Communication.Connector.Redis", "Sylin.Koan.Communication.Connector.Redis"],
            Failures = RedisAdapter.Failures,
            Route = routed ? node.Route : null,
            Credential = node.Profile.Credential
        };
    }

    public CommunicationProfile Profile { get; }

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => _backend.Probe(route, ct);

    public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct)
    {
        _names = names;
        Advise(node.Route);
        // Resolved here, not injected: the backend's connections exist only once it has a route, which an elected node has.
        _subscriber = _services.GetRequiredService<IRedisConnectionProvider>().GetDefault().GetSubscriber();
        return Task.CompletedTask;
    }

    /// <summary>In Production, names the Redis endpoint host once when its connection is not TLS (<c>ssl=true</c>).</summary>
    private void Advise(string? route)
    {
        if (string.IsNullOrWhiteSpace(route) || Interlocked.Exchange(ref _advised, 1) != 0) return;
        ConfigurationOptions options;
        try
        {
            options = ConfigurationOptions.Parse(route);
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        {
            return;
        }

        var host = options.EndPoints.FirstOrDefault() switch
        {
            DnsEndPoint dns => dns.Host,
            IPEndPoint ip => ip.Address.ToString(),
            _ => "unknown"
        };
        BrokerTransportSecurity.Advise(
            "Redis", host, options.Ssl,
            _services.GetService<IHostEnvironment>(), _services.GetService<IConfiguration>(), _logger);
    }

    public async Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct)
    {
        var inbox = new BoundedInbox(queue, sink, _backlog, Section + ":BacklogBytes", _logger);
        var subscription = await _subscriber!.SubscribeAsync(Channel(queue.Lane, queue.Channel, queue.ContractId))
            .ConfigureAwait(false);
        subscription.OnMessage(message =>
        {
            if ((byte[]?)message.Message is { } payload) inbox.Offer(new Delivery(queue, payload, inbox));
        });
        lock (_bound) _bound.Add((subscription, inbox));
    }

    public async ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        await _subscriber!.PublishAsync(
                Channel(publication.Lane, publication.Channel, publication.ContractId),
                publication.Payload.ToArray())
            .WaitAsync(ct)
            .ConfigureAwait(false);
        return new CommunicationAdapterAcceptance(null, SettlementObservable: false);
    }

    public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
    {
        ((BoundedInbox)delivery.Native!).Settle(delivery, settlement);
        return ValueTask.CompletedTask;
    }

    public async Task Close(CancellationToken ct)
    {
        (ChannelMessageQueue Subscription, BoundedInbox Inbox)[] bound;
        lock (_bound)
        {
            bound = [.. _bound];
            _bound.Clear();
        }

        foreach (var (subscription, inbox) in bound)
        {
            try { await subscription.UnsubscribeAsync().ConfigureAwait(false); }
            catch (Exception error) { _logger.LogDebug(error, "Koan Communication Redis could not unsubscribe."); }
            await inbox.Close().ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => new(Close(CancellationToken.None));

    private RedisChannel Channel(CommunicationLane lane, string channel, string contractId)
        => new(_names!.Root + "." + _names.Route(lane, channel, contractId), RedisChannel.PatternMode.Literal);
}
