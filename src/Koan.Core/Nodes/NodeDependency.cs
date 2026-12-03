namespace Koan.Core.Nodes;

/// <summary>
/// An edge "needs" from one node to another (ARCH-0151 §10). It names a node, or a capability: an interface that
/// the owner of some node implements, in any family. A required dependency that is not ready keeps the node from
/// being ready; an optional one degrades it.
/// </summary>
public readonly record struct NodeDependency
{
    private NodeDependency(string? nodeId, Type? capability, bool required)
    {
        NodeId = nodeId;
        Capability = capability;
        Required = required;
    }

    /// <summary>The node needed, by id; null for a capability.</summary>
    public string? NodeId { get; }

    /// <summary>The interface needed; null for a node id.</summary>
    public Type? Capability { get; }

    /// <summary>Whether the dependent cannot serve without it.</summary>
    public bool Required { get; }

    /// <summary>Needs the node <paramref name="nodeId"/>.</summary>
    public static NodeDependency On(string nodeId, bool required = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        return new(nodeId, null, required);
    }

    /// <summary>Needs a node whose owner implements <typeparamref name="TCapability"/>.</summary>
    public static NodeDependency OnCapability<TCapability>(bool required = true) where TCapability : class
        => new(null, typeof(TCapability), required);

    /// <inheritdoc />
    public override string ToString() => NodeId ?? Capability!.Name;
}
