using System.Net;
using Koan.Core.Failures;

namespace Koan.Core.Routes;

/// <summary>
/// What a route answered to <see cref="IAdapterProbe.Probe"/>: reachable, or a reason with a message and a correction.
/// The message never carries a credential.
/// </summary>
public sealed class ProbeResult
{
    private const string GeneralCorrection = "Make the service reachable at this address, or configure one that is.";

    private ProbeResult(AdapterReason? reason, string message, string? correction)
    {
        Reason = reason;
        Message = message;
        Correction = correction;
    }

    /// <summary>Whether the route can serve.</summary>
    public bool Reachable => Reason is null;

    /// <summary>Why it cannot; null when it can.</summary>
    public AdapterReason? Reason { get; }

    /// <summary>What the route answered, without secrets.</summary>
    public string Message { get; }

    /// <summary>What to change so that it can serve; null when it can.</summary>
    public string? Correction { get; }

    /// <summary>The route can serve.</summary>
    /// <param name="message">What answered, in a few words.</param>
    public static ProbeResult Reached(string message)
        => new(null, Redactor.DeIdentify(message), null);

    /// <summary>The route cannot serve, for <paramref name="reason"/>.</summary>
    public static ProbeResult Failed(AdapterReason reason, string message, string correction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);
        return new(reason, Redactor.DeIdentify(message), correction);
    }

    /// <summary>
    /// The answer a failure stands for: a cancellation or timeout is <see cref="AdapterReason.Unreachable"/>; a classified
    /// <see cref="AdapterFailureException"/> is <c>AdapterReason.From(kind)</c>; an HTTP 401 or 403 is
    /// <see cref="AdapterReason.Unauthenticated"/>; anything else is <see cref="AdapterReason.Unreachable"/>.
    /// </summary>
    /// <param name="error">What the probe caught.</param>
    /// <param name="correction">What to change.</param>
    public static ProbeResult From(Exception error, string correction)
    {
        ArgumentNullException.ThrowIfNull(error);
        var reason = error switch
        {
            OperationCanceledException or TimeoutException => AdapterReason.Unreachable,
            AdapterFailureException failure => AdapterReason.From(failure.Kind),
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                => AdapterReason.Unauthenticated,
            _ => AdapterReason.Unreachable
        };
        var message = error is OperationCanceledException or TimeoutException
            ? "Nothing answered in the time given."
            : $"{error.GetType().Name}: {error.Message}";
        return Failed(reason, message, correction);
    }

    /// <summary>
    /// Runs <paramref name="probe"/> bounded by <paramref name="timeout"/> on <paramref name="time"/>, and returns its
    /// answer without throwing: a probe that does not answer in time is <see cref="AdapterReason.Unreachable"/>, and one
    /// that throws despite its contract is classified by <see cref="From"/>. Only the caller's own cancellation throws.
    /// </summary>
    public static async ValueTask<ProbeResult> Within(
        IAdapterProbe probe,
        string route,
        TimeSpan timeout,
        TimeProvider time,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ct.ThrowIfCancellationRequested();

        using var deadline = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        Task<ProbeResult> running;
        try
        {
            running = probe.Probe(route, linked.Token).AsTask();
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            return From(error, GeneralCorrection);
        }

        try
        {
            return await running.WaitAsync(timeout, time, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Abandon(linked, running);
            throw;
        }
        catch (TimeoutException) when (!running.IsCompleted)
        {
            Abandon(linked, running);
            return Failed(AdapterReason.Unreachable, $"Nothing answered within {timeout.TotalMilliseconds:0} ms.",
                GeneralCorrection);
        }
        catch (Exception error)
        {
            return From(error, GeneralCorrection);
        }
    }

    /// <inheritdoc />
    public override string ToString()
        => Reason is { } reason ? $"{reason}: {Message} {Correction}" : $"Reachable: {Message}";

    // An abandoned probe is told to stop before its token is disposed: the caller's cancellation or the deadline may not
    // have reached it yet, and a probe never told would run on to its own end.
    private static void Abandon(CancellationTokenSource probeToken, Task running)
    {
        probeToken.Cancel();
        Observe(running);
    }

    // A probe abandoned at its deadline still finishes; its failure is observed so it is not reported again.
    private static void Observe(Task task)
        => _ = task.ContinueWith(static finished => _ = finished.Exception,
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
