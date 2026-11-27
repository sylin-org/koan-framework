using System.Collections.Concurrent;

namespace Koan.AI;

/// <summary>
/// NativeAOT-friendly compiled metadata descriptor for <see cref="AiAgent"/> and <see cref="AiJudge"/> work types.
/// </summary>
public sealed record AiWorkDescriptor(
    string? PromptTemplate = null,
    Type[]? ToolEntityTypes = null,
    bool HasUnfilteredTools = false,
    double? PassAbove = null,
    double? RejectBelow = null,
    bool? EscalateUncertain = null,
    string? Source = null,
    string? Model = null);

/// <summary>
/// Registry of precompiled <see cref="AiWorkDescriptor"/> metadata consulted by <see cref="AiAgentRunner"/>
/// and <see cref="AiJudge"/> before falling back to reflection.
/// </summary>
public static class AiWorkRegistry
{
    private static readonly ConcurrentDictionary<Type, AiWorkDescriptor> Descriptors = new();

    public static void Register(Type workType, AiWorkDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(workType);
        ArgumentNullException.ThrowIfNull(descriptor);
        Descriptors[workType] = descriptor;
    }

    public static bool TryGet(Type workType, out AiWorkDescriptor? descriptor)
    {
        ArgumentNullException.ThrowIfNull(workType);
        return Descriptors.TryGetValue(workType, out descriptor);
    }
}
