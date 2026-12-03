using Koan.Core.Failures;

namespace Koan.Core.Nodes;

/// <summary>
/// What first use throws when a node cannot serve, or did not finish its run within its timeout: the node, its state,
/// its reason and the correction.
/// </summary>
public sealed class NodeNotReadyException : InvalidOperationException
{
    internal NodeNotReadyException(string nodeId, NodeStatus status, TimeSpan? waited)
        : base(Describe(nodeId, status, waited))
    {
        NodeId = nodeId;
        State = status.State;
        Reason = status.Reason;
        Correction = status.Correction;
    }

    /// <summary>The node that was asked for.</summary>
    public string NodeId { get; }

    /// <summary>Its state when the wait ended.</summary>
    public NodeState State { get; }

    /// <summary>Why it cannot serve.</summary>
    public AdapterReason? Reason { get; }

    /// <summary>What to change.</summary>
    public string? Correction { get; }

    private static string Describe(string nodeId, NodeStatus status, TimeSpan? waited)
    {
        var lead = waited is { } time && status.State == NodeState.Pending
            ? $"Node '{nodeId}' did not finish initializing within {time.TotalSeconds:0.###} s."
            : $"Node '{nodeId}' is {status.State.ToString().ToLowerInvariant()}"
              + (status.Reason is { } reason ? $" ({reason})" : string.Empty) + ".";
        var message = string.IsNullOrWhiteSpace(status.Message) ? string.Empty : $" {status.Message}";
        var correction = status.Correction is null ? string.Empty : $" {status.Correction}";
        return lead + message + correction;
    }
}
