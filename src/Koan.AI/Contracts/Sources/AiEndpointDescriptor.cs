using Koan.Core.Nodes;

namespace Koan.AI.Contracts.Sources;

/// <summary>
/// What a composed AI source looks like when it is read: projected from its node and slot at the moment of the read,
/// never stored. <paramref name="Status"/> is the node's own status, so its reason, message and correction are the
/// source's. <paramref name="Routes"/> are its servers in the order a call tries them; for a source with several, each
/// carries its route child's status, and for one its status is null (the source's own is <paramref name="Status"/>).
/// </summary>
public sealed record AiEndpointDescriptor(
    string Id,
    string Name,
    string ProviderFamily,
    string Transport,
    NodeStatus Status,
    string? Version,
    IReadOnlyCollection<string> Capabilities,
    int BaselinePriority,
    IReadOnlyList<(string Route, NodeStatus? Status)> Routes);
