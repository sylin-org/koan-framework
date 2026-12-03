using System.Runtime.ExceptionServices;
using Koan.Core.Failures;

namespace Koan.Core.Nodes;

/// <summary>
/// What a step found: fine, degraded, or could not (ARCH-0151 §11). A "could not" is for now, and the pipeline
/// schedules a retry, unless the step says it holds until the configuration changes.
/// </summary>
public sealed class StepVerdict
{
    private StepVerdict(NodeState state, AdapterReason? reason, string message, string? correction, bool retryLater)
    {
        State = state;
        Reason = reason;
        Message = message;
        Correction = correction;
        RetryLater = retryLater;
    }

    /// <summary>Nothing to report.</summary>
    public static StepVerdict Fine { get; } = new(NodeState.Ready, null, string.Empty, null, retryLater: false);

    /// <summary>Nothing limits the node, with something worth showing: <see cref="NodeState.Ready"/>, no reason, and
    /// <paramref name="message"/> as the node's message (a background task in hand, a mode it runs in).</summary>
    public static StepVerdict FineWith(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(NodeState.Ready, null, Clean(message), null, retryLater: false);
    }

    /// <summary>The node serves with a limit.</summary>
    public static StepVerdict Degraded(AdapterReason reason, string message, string correction)
        => new(NodeState.Degraded, reason, Clean(message), Required(correction), retryLater: false);

    /// <summary>The node cannot serve.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="message">What was found.</param>
    /// <param name="correction">What to change.</param>
    /// <param name="untilChanged">True when waiting cannot help: no retry is scheduled, and first use fails at once
    /// until a recheck.</param>
    public static StepVerdict CouldNot(AdapterReason reason, string message, string correction, bool untilChanged = false)
        => new(NodeState.Unavailable, reason, Clean(message), Required(correction), retryLater: !untilChanged);

    /// <summary><see cref="NodeState.Ready"/>, <see cref="NodeState.Degraded"/> or
    /// <see cref="NodeState.Unavailable"/>.</summary>
    public NodeState State { get; }

    /// <summary>Why the node is not ready; null when fine.</summary>
    public AdapterReason? Reason { get; }

    /// <summary>What was found, de-identified.</summary>
    public string Message { get; }

    /// <summary>What to change; null when fine.</summary>
    public string? Correction { get; }

    /// <summary>Whether a later run may succeed without a change: a background retry is scheduled.</summary>
    public bool RetryLater { get; }

    /// <summary>The exception a failing step threw; first use rethrows it, since it names what to change in the step's
    /// own terms. Null for a verdict a step returned.</summary>
    internal ExceptionDispatchInfo? Error { get; private set; }

    internal StepVerdict Threw(Exception error)
    {
        Error = ExceptionDispatchInfo.Capture(error);
        return this;
    }

    private static string Clean(string message) => Redactor.DeIdentify(message ?? string.Empty);

    private static string Required(string correction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);
        return Redactor.DeIdentify(correction);
    }
}
