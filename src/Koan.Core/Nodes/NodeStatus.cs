using Koan.Core.Failures;

namespace Koan.Core.Nodes;

/// <summary>
/// A node's state as one immutable value. A change swaps the whole value, so a reader sees one consistent state
/// without taking a lock. The message never carries a credential.
/// </summary>
/// <param name="State">Where the node stands.</param>
/// <param name="Reason">Why it is not ready; null when it is ready, or pending with nothing yet to say.</param>
/// <param name="Message">What was found, in a few words, de-identified.</param>
/// <param name="Correction">What to change so that it can serve; null when nothing needs changing.</param>
/// <param name="At">When the pipeline set this state, on the host's <see cref="TimeProvider"/>.</param>
public sealed record NodeStatus(
    NodeState State,
    AdapterReason? Reason,
    string Message,
    string? Correction,
    DateTimeOffset At)
{
    /// <summary>Whether a call may go through the node: it is ready or degraded.</summary>
    public bool Serves => State is NodeState.Ready or NodeState.Degraded;
}
