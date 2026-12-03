using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Koan.Communication.Adapters;
using Microsoft.Extensions.Logging;

namespace Koan.Communication.Runtime;

/// <summary>
/// One bound queue's inbox (messaging T4), for a transport that hands deliveries to the process rather than holding
/// them itself: a backlog bounded by bytes, never by a count, and one sequential reader that hands each delivery to the
/// queue's <see cref="DeliverySink"/> and takes the next only once it returns. An offer never waits. A slow or hung
/// handler holds only its own inbox.
/// </summary>
/// <remarks>
/// <para>
/// Every delivery the inbox admits is waiting, in hand, or settled; on <see cref="Close"/> the waiting ones and one a
/// handler still holds are failed. A delivery is admitted while the waiting bytes are below the budget, so the backlog
/// exceeds it by at most one delivery; an inbox with nothing waiting always admits.
/// </para>
/// <para>
/// An arrival to a full inbox is refused: it settles failed as overflowed where the publisher observes settlement, and
/// is otherwise dropped and counted in <see cref="Dropped"/>. Each overflow episode logs one warning when it begins and
/// one note, with its count, when the inbox admits again.
/// </para>
/// </remarks>
public sealed class BoundedInbox
{
    private readonly Channel<Delivery> _waiting = Channel.CreateUnbounded<Delivery>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false });

    private readonly DeliverySink _sink;
    private readonly long _budget;
    private readonly string _setting;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _abort = new();
    private readonly Lock _admission = new();
    private readonly Task _reader;
    private long _waitingBytes;
    private long _episode;
    private long _dropped;
    private bool _closed;

    /// <summary>Creates the inbox and starts its reader.</summary>
    /// <param name="queue">The queue it holds deliveries for.</param>
    /// <param name="sink">Where its reader hands each delivery.</param>
    /// <param name="budget">The most bytes of waiting deliveries it admits.</param>
    /// <param name="setting">The setting that sets <paramref name="budget"/>, named when the inbox overflows.</param>
    /// <param name="logger">Where overflow and abandonment are logged.</param>
    public BoundedInbox(BoundQueue queue, DeliverySink sink, long budget, string setting, ILogger logger)
    {
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        _budget = budget;
        _setting = setting;
        _logger = logger;
        _reader = Task.Run(Read);
    }

    /// <summary>The queue it holds deliveries for.</summary>
    public BoundQueue Queue { get; }

    /// <summary>Arrivals refused because the inbox was full and their settlement was not observable.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Admits <paramref name="delivery"/>, or refuses it by the overload rule; never waits.</summary>
    /// <returns>Whether it was admitted.</returns>
    public bool Offer(Delivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        long waiting;
        long recovered = 0;
        bool admitted, begins = false, closed;
        lock (_admission)
        {
            waiting = Volatile.Read(ref _waitingBytes);
            closed = _closed;
            admitted = !closed && waiting < _budget && Write(delivery);
            if (admitted)
            {
                recovered = _episode;
                _episode = 0;
            }
            else if (!closed)
            {
                begins = _episode++ == 0;
            }
        }

        if (admitted)
        {
            if (recovered > 0)
            {
                _logger.LogInformation(
                    "Koan Communication inbox {BindingId} admits deliveries again; {Overflowed} were refused while its " +
                    "backlog was over budget.",
                    Queue.Id,
                    recovered);
            }

            return true;
        }

        if (closed)
        {
            Abandon(delivery);
            return false;
        }

        if (delivery.Operation is not { } operation) Interlocked.Increment(ref _dropped);
        else if (delivery.Claim()) operation.MarkOverflowed();
        if (begins)
        {
            _logger.LogWarning(
                "Koan Communication inbox {BindingId} holds {WaitingBytes} bytes of waiting deliveries, its " +
                "{BacklogBytes}-byte budget ({Setting}); further arrivals are refused until its handler catches up. " +
                "Publishers and every other inbox are unaffected.",
                Queue.Id,
                waiting,
                _budget,
                _setting);
        }

        return false;
    }

    /// <summary>
    /// Applies Koan's settlement to a delivery of this inbox: <see cref="Settlement.Requeue"/> puts it back to be
    /// delivered again, past the budget since it was already admitted, unless Koan returned it because the host is
    /// stopping, which fails it. Every other settlement is final and needs nothing more.
    /// </summary>
    public void Settle(Delivery delivery, Settlement settlement)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (settlement != Settlement.Requeue) return;
        bool returned;
        lock (_admission) returned = !delivery.Interrupted && !_closed && Write(delivery);
        if (!returned) Abandon(delivery);
    }

    /// <summary>
    /// Admits nothing more and ends the reader: a delivery still waiting fails, and a handler still running is abandoned,
    /// its delivery failed.
    /// </summary>
    public Task Close()
    {
        lock (_admission)
        {
            _closed = true;
            _waiting.Writer.TryComplete();
        }

        _abort.Cancel();
        return _reader;
    }

    private bool Write(Delivery delivery)
    {
        if (!_waiting.Writer.TryWrite(delivery)) return false;
        Interlocked.Add(ref _waitingBytes, delivery.Payload.Length);
        return true;
    }

    private bool TryTake([MaybeNullWhen(false)] out Delivery delivery)
    {
        if (!_waiting.Reader.TryRead(out delivery)) return false;
        Interlocked.Add(ref _waitingBytes, -delivery.Payload.Length);
        return true;
    }

    private async Task Read()
    {
        var abort = _abort.Token;
        try
        {
            while (await _waiting.Reader.WaitToReadAsync(abort).ConfigureAwait(false))
            {
                while (!abort.IsCancellationRequested && TryTake(out var delivery))
                    await Deliver(delivery, abort).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Closed; waiting deliveries fail below.
        }
        catch (Exception error)
        {
            _logger.LogCritical(
                error,
                "Koan Communication inbox {BindingId} stopped unexpectedly; its deliveries fail while every other inbox " +
                "continues.",
                Queue.Id);
        }
        finally
        {
            lock (_admission)
            {
                _closed = true;
                _waiting.Writer.TryComplete();
            }

            while (TryTake(out var abandoned)) Abandon(abandoned);
        }
    }

    /// <summary>
    /// Hands one delivery to the sink off the reader's thread and waits for it, so a host-forced stop always reaches the
    /// wait below and abandons a handler that ignores cancellation.
    /// </summary>
    private async Task Deliver(Delivery delivery, CancellationToken abort)
    {
        var handling = Task.Run(() => _sink.Deliver(delivery, abort), abort);
        try
        {
            await handling.WaitAsync(abort).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            if (!handling.IsCompleted)
            {
                _logger.LogWarning(
                    "Koan Communication stopped waiting for inbox {BindingId}, whose handler did not honor the host's " +
                    "cancellation; its delivery failed.",
                    Queue.Id);
            }

            Abandon(delivery);
        }
        catch (Exception error)
        {
            _logger.LogError(
                error,
                "Koan Communication dispatch for inbox {BindingId} failed outside its handler; the delivery failed.",
                Queue.Id);
            Abandon(delivery);
        }
    }

    private static void Abandon(Delivery delivery)
    {
        if (delivery.Claim()) delivery.Operation?.MarkFailed();
    }
}
