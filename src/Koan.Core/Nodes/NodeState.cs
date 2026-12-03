namespace Koan.Core.Nodes;

/// <summary>
/// The five states every node has, in every family (ARCH-0151 §10, core layer 5.2). Why a node is in a state is the
/// <see cref="NodeStatus.Reason"/>, not a further state: a disabled provider and one draining at shutdown are both
/// <see cref="Inactive"/>.
/// </summary>
public enum NodeState
{
    /// <summary>Not in use: not configured while optional, disabled, or stopping.</summary>
    Inactive,

    /// <summary>Composed and waiting for its first run, or for one in flight.</summary>
    Pending,

    /// <summary>Every step it owes answered fine.</summary>
    Ready,

    /// <summary>It serves, with a limit a step reported.</summary>
    Degraded,

    /// <summary>It cannot serve: for now (a retry is scheduled) or until its configuration changes.</summary>
    Unavailable
}
