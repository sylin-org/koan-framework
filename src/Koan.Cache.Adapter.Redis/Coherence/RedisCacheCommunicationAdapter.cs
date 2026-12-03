using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Koan.Cache.Adapter.Redis.Options;
using Koan.Cache.Adapter.Redis.Stores;
using Koan.Cache.Adapter.Redis.Infrastructure;
using Koan.Cache.Options;
using Koan.Cache.Topology;
using Koan.Communication.Adapters;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Cache.Adapter.Redis.Coherence;

/// <summary>
/// Layered Redis capability for Communication's every-node framework-broadcast route. It remains dormant unless
/// Redis is the active remote cache tier and Cache coherence is enabled.
/// </summary>
[ProviderPriority(Constants.ProviderPriority)]
internal sealed class RedisCacheCommunicationAdapter : ICommunicationAdapter
{
    private readonly CommunicationProfile _profile;
    private readonly RedisCacheBroadcastOptions _options;
    private readonly ILogger<RedisCacheCommunicationAdapter> _logger;
    private readonly ISubscriber _subscriber;
    private readonly CancellationTokenSource _abort = new();
    private readonly SemaphoreSlim _binding = new(1, 1);
    private readonly List<ChannelMessageQueue> _subscriptions = [];
    private readonly List<Channel<RedisValue>> _inboxes = [];
    private readonly List<Task> _workers = [];
    private readonly Dictionary<string, List<(BoundQueue Queue, DeliverySink Sink)>> _routes = new(StringComparer.Ordinal);
    private string? _meshId;
    private int _state;

    public RedisCacheCommunicationAdapter(
        CacheTopology topology,
        IConnectionMultiplexer multiplexer,
        IOptions<RedisCacheBroadcastOptions> options,
        IOptions<CacheOptions> cacheOptions,
        ILogger<RedisCacheCommunicationAdapter> logger)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(multiplexer);
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _subscriber = multiplexer.GetSubscriber();

        var active = topology.Remote is RedisCacheStore
                     && cacheOptions.Value.CoherenceMode != Koan.Cache.Abstractions.Coherence.CoherenceMode.Disabled;
        _profile = new CommunicationProfile(
            Constants.BroadcastProviderId,
            active ? [CommunicationLane.FrameworkBroadcasts] : [],
            CommunicationDeliveryAssurance.BestEffort,
            ContextIngressTrust.Unverified)
        {
            Election = CommunicationElection.Layered,
            References = [Constants.ReferenceIdentity]
        };
    }

    public CommunicationProfile Profile => _profile;

    public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct)
    {
        var mesh = names.Mesh;
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
            throw new InvalidOperationException("The Redis Cache Communication provider cannot be started more than once.");

        _meshId = mesh;
        _logger.LogInformation(
            "Koan Cache Redis broadcast: active, mesh={Mesh}, delivery=every-active-node.",
            mesh);
        return Task.CompletedTask;
    }

    public async Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(sink);
        if (queue.Lane != CommunicationLane.FrameworkBroadcasts) return;
        await _binding.WaitAsync(ct).ConfigureAwait(false);
        try { await BindOne(queue, sink).ConfigureAwait(false); }
        finally { _binding.Release(); }
    }

    private async Task BindOne(BoundQueue queue, DeliverySink sink)
    {
        if (_routes.TryGetValue(queue.ContractId, out var bound))
        {
            bound.Add((queue, sink));
            return;
        }

        bound = [(queue, sink)];
        _routes.Add(queue.ContractId, bound);
        var subscription = await _subscriber.SubscribeAsync(Channel(queue.Mesh, queue.ContractId)).ConfigureAwait(false);
        _subscriptions.Add(subscription);
        var inbox = System.Threading.Channels.Channel.CreateBounded<RedisValue>(new BoundedChannelOptions(Constants.BroadcastIngressCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _inboxes.Add(inbox);
        subscription.OnMessage(message =>
        {
            if (!inbox.Writer.TryWrite(message.Message))
                _logger.LogDebug("Koan Cache Redis broadcast ingress is full; L1 TTL remains the staleness bound.");
        });
        _workers.Add(Pump(inbox.Reader, bound, _abort.Token));
    }

    public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct)
        => ValueTask.CompletedTask;

    public async ValueTask<CommunicationAdapterAcceptance> Publish(
        CommunicationAdapterPublication publication,
        CancellationToken ct)
    {
        if (publication.Lane != CommunicationLane.FrameworkBroadcasts)
            throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                null,
                false,
                $"The Redis Cache provider does not claim {publication.Lane}.");
        if (Volatile.Read(ref _state) != 1 || _meshId is null)
            throw new AdapterFailureException(
                AdapterFailureKind.Unreachable,
                null,
                false,
                "The Redis Cache broadcast provider is not ready.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.PublishTimeout);
        try
        {
            var subscribers = await _subscriber.PublishAsync(
                    Channel(_meshId, publication.ContractId),
                    publication.Payload.ToArray(),
                    CommandFlags.None)
                .WaitAsync(timeout.Token)
                .ConfigureAwait(false);
            var targets = subscribers > int.MaxValue ? int.MaxValue : (int)subscribers;
            return new CommunicationAdapterAcceptance(targets, SettlementObservable: false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Timeout,
                null,
                false,
                "Redis did not accept the Cache broadcast before the configured timeout.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (AdapterFailureException)
        {
            throw;
        }
        catch (Exception error)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Unreachable,
                null,
                false,
                "Redis could not publish the Cache broadcast.",
                innerException: error);
        }
    }

    public async Task Close(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _state, 2) == 0) return;
        _abort.Cancel();
        await StopSubscriptions().ConfigureAwait(false);
        if (_workers.Count > 0)
        {
            try { await Task.WhenAll(_workers).WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _state, 2);
        _abort.Cancel();
        await StopSubscriptions().ConfigureAwait(false);
        if (_workers.Count > 0)
        {
            try { await Task.WhenAll(_workers).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _abort.Dispose();
    }

    private async Task Pump(
        ChannelReader<RedisValue> inbox,
        IReadOnlyList<(BoundQueue Queue, DeliverySink Sink)> bindings,
        CancellationToken ct)
    {
        try
        {
            await foreach (var message in inbox.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var payload = (byte[]?)message;
                if (payload is null) continue;
                foreach (var (queue, sink) in bindings)
                {
                    await sink.Deliver(new Delivery(queue, payload), ct)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        catch (Exception error)
        {
            _logger.LogError(error, "Koan Cache Redis broadcast receiver stopped unexpectedly.");
            Interlocked.Exchange(ref _state, 2);
        }
    }

    private async Task StopSubscriptions()
    {
        foreach (var subscription in _subscriptions)
        {
            try { await subscription.UnsubscribeAsync().ConfigureAwait(false); }
            catch (Exception error) { _logger.LogDebug(error, "Koan Cache Redis broadcast unsubscribe failed."); }
        }
        _subscriptions.Clear();
        foreach (var inbox in _inboxes) inbox.Writer.TryComplete();
        _inboxes.Clear();
    }

    private RedisChannel Channel(string meshId, string contractId)
    {
        var prefix = string.IsNullOrWhiteSpace(_options.ChannelName) ? Constants.DefaultChannelName : _options.ChannelName.Trim();
        return new RedisChannel(
            $"{prefix}:{Hash(meshId)}:{Hash(contractId)}",
            RedisChannel.PatternMode.Literal);
    }

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24].ToLowerInvariant();
}
