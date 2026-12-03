using Koan.Communication.Adapters;
using Koan.Communication.Infrastructure;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;

namespace Koan.Communication.Runtime;

/// <summary>
/// The binding host (messaging T1): one elected adapter as a node in the host's graph, and the worker that runs its
/// queues. The node's provision step opens the adapter and binds each queue to the host's <see cref="Sink"/>. On stop
/// the node turns inactive with reason <c>stopping</c>: the sink returns every new arrival unhandled, the deliveries in
/// hand finish within the drain bound (the handler timeout), and the adapter is closed. A handler still running then is
/// cancelled and abandoned, its delivery failed.
/// </summary>
internal sealed class CommunicationBindingHost : AdapterWorker
{
    private readonly ICommunicationAdapter _adapter;
    private readonly string _mesh;
    private readonly IReadOnlyList<BoundQueue> _queues;
    private readonly bool _carries;
    private readonly Func<ICommunicationAdapter, Delivery, CancellationToken, Task<CommunicationDeliveryOutcome>> _dispatch;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _abort = new();
    private readonly Lock _gate = new();
    private TaskCompletionSource? _drained;
    private int _inFlight;
    private bool _stopping;
    private int _open;

    private CommunicationBindingHost(
        ICommunicationAdapter adapter,
        AdapterNode node,
        string mesh,
        IReadOnlyList<BoundQueue> queues,
        bool carries,
        Func<ICommunicationAdapter, Delivery, CancellationToken, Task<CommunicationDeliveryOutcome>> dispatch,
        TimeProvider time,
        TimeSpan drain,
        ILogger logger)
        : base(time, drain, node)
    {
        _adapter = adapter;
        _mesh = mesh;
        _queues = queues;
        _carries = carries;
        _dispatch = dispatch;
        _logger = logger;
        Sink = new DeliverySink(Deliver);
        Own(new Closer(this));
    }

    /// <summary>Where every queue of the adapter hands its deliveries.</summary>
    public DeliverySink Sink { get; }

    /// <summary>The adapter's node.</summary>
    public new AdapterNode Node => base.Node!;

    /// <summary>
    /// Declares <paramref name="adapter"/>'s node and returns its host. The node validates (a route that needs the mesh
    /// key and has none degrades it), then provisions: it opens the adapter and binds its queues, when at least one of
    /// its routes carries anything.
    /// </summary>
    public static CommunicationBindingHost Declare(
        AdapterGraph graph,
        ICommunicationAdapter adapter,
        string mesh,
        IReadOnlyList<CommunicationRouteDecision> routes,
        IReadOnlyList<BoundQueue> queues,
        Func<ICommunicationAdapter, Delivery, CancellationToken, Task<CommunicationDeliveryOutcome>> dispatch,
        TimeSpan drain,
        ILogger logger)
    {
        CommunicationBindingHost? host = null;
        var unkeyed = routes.Where(static route => route.Unavailable).ToArray();
        var node = graph.Declare(new NodeDeclaration(Constants.Node.IdFor(adapter.Profile.Id), Constants.Node.Family)
        {
            Required = true,
            Owner = adapter,
            Profile = new AdapterProfile { Timeout = Constants.Node.Timeout },
            Steps =
            [
                new Step(InitializationTier.Validate, Constants.Node.ValidateStep, (_, _) => ValueTask.FromResult(
                    unkeyed.Length == 0
                        ? StepVerdict.Fine
                        : StepVerdict.Degraded(
                            AdapterReason.NotConfigured,
                            $"{string.Join(", ", unkeyed.Select(static route => $"{route.Lane}/{route.Channel}"))} cannot be " +
                            "carried: the composed context requires authenticated ingress, and there is no mesh key to sign with.",
                            $"Set {Constants.Configuration.MeshKey} to a secret shared by every host of the mesh."))),
                new Step(InitializationTier.Provision, Constants.Node.ProvisionStep, async (_, ct) =>
                {
                    await host!.Provision(ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                })
            ]
        });
        host = new CommunicationBindingHost(
            adapter,
            node,
            mesh,
            queues,
            routes.Count > unkeyed.Length,
            dispatch,
            graph.Time,
            drain,
            logger);
        return host;
    }

    protected override async Task Work(CancellationToken stopping)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, Time, stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }

        Task drained;
        lock (_gate)
        {
            _stopping = true;
            _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inFlight == 0) _drained.TrySetResult();
            drained = _drained.Task;
        }

        await drained.ConfigureAwait(false);
    }

    private async Task Provision(CancellationToken ct)
    {
        if (Volatile.Read(ref _open) == 1 || !_carries) return;
        try
        {
            await _adapter.Open(_mesh, ct).ConfigureAwait(false);
            foreach (var queue in _queues)
                await _adapter.Bind(queue, Sink, ct).ConfigureAwait(false);
            Volatile.Write(ref _open, 1);
        }
        catch
        {
            try { await _adapter.Close(CancellationToken.None).ConfigureAwait(false); }
            catch { /* the provisioning failure is the node's verdict */ }
            throw;
        }
    }

    private async Task<Settlement> Deliver(Delivery delivery, CancellationToken ct)
    {
        bool admitted;
        lock (_gate)
        {
            admitted = !_stopping;
            if (admitted) _inFlight++;
        }

        if (!admitted)
        {
            delivery.Interrupted = true;
            if (delivery.Claim()) delivery.Operation?.MarkFailed();
            return await Settle(delivery, Settlement.Requeue).ConfigureAwait(false);
        }

        try
        {
            using var handler = CancellationTokenSource.CreateLinkedTokenSource(ct, _abort.Token);
            var outcome = await _dispatch(_adapter, delivery, handler.Token).ConfigureAwait(false);
            if (delivery.Claim()) delivery.Operation?.Mark(outcome);

            bool stopping;
            lock (_gate) stopping = _stopping;
            var settlement = Decide(outcome, delivery.Queue, stopping);
            if (stopping && settlement == Settlement.Requeue) delivery.Interrupted = true;
            return await Settle(delivery, settlement).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (--_inFlight == 0 && _stopping) _drained?.TrySetResult();
            }
        }
    }

    /// <summary>
    /// The settlement policy (T3): a handled or filtered delivery is acknowledged; one whose envelope fails the mesh
    /// signature is dead-lettered, since redelivery cannot make it valid; a failed one is returned to its queue, unless
    /// the queue is a node's own (a broadcast), whose failures are dropped. A delivery that fails because the host is
    /// stopping is always returned.
    /// </summary>
    internal static Settlement Decide(CommunicationDeliveryOutcome outcome, BoundQueue queue, bool stopping)
        => outcome switch
        {
            CommunicationDeliveryOutcome.Delivered or CommunicationDeliveryOutcome.Filtered => Settlement.Ack,
            CommunicationDeliveryOutcome.IngressRejected => Settlement.DeadLetter,
            _ when stopping => Settlement.Requeue,
            _ when queue.Scope == CommunicationBindingScope.Node => Settlement.Drop,
            _ => Settlement.Requeue
        };

    private async Task<Settlement> Settle(Delivery delivery, Settlement settlement)
    {
        try
        {
            await _adapter.Settle(delivery, settlement, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _logger.LogError(
                "Communication provider '{Provider}' could not apply {Settlement} to a delivery of binding {BindingId}: {Error}",
                _adapter.Profile.Id,
                settlement,
                delivery.Queue.Id,
                Koan.Core.Redactor.DeIdentify(error.Message));
        }

        return settlement;
    }

    /// <summary>Taken first, so disposed last: cancels the handlers still running, then closes the adapter.</summary>
    private sealed class Closer(CommunicationBindingHost host) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            host._abort.Cancel();
            if (Interlocked.Exchange(ref host._open, 0) == 1)
            {
                try { await host._adapter.Close(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception error)
                {
                    host._logger.LogWarning(
                        "Communication provider '{Provider}' did not close cleanly: {Error}",
                        host._adapter.Profile.Id,
                        Koan.Core.Redactor.DeIdentify(error.Message));
                }
            }
        }
    }

    private sealed class Step(
        InitializationTier tier,
        string id,
        Func<AdapterNode, CancellationToken, ValueTask<StepVerdict>> run) : IInitializationStep
    {
        public InitializationTier Tier => tier;
        public int Order => 0;
        public string Id => id;
        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => run(node, ct);
    }
}
