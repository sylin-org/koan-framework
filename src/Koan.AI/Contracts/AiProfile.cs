using Koan.AI.Streaming;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Nodes;

namespace Koan.AI.Contracts;

/// <summary>
/// The AI part of an adapter's profile (Ai§2): declared data, no behaviour. The layer's compose step reads it to declare
/// the source's node, gate it and elect it (Ai§7); the adapter writes no activation code.
/// </summary>
public sealed record AiProfile
{
    /// <summary>How the source reaches its models: the class election orders by.</summary>
    public required AiTransport Transport { get; init; }

    /// <summary>The order among usable sources of one transport class; higher wins (Ai§7, election step 3).</summary>
    public int Priority { get; init; }

    /// <summary>
    /// What running this source risks outside development, for a transport that runs locally with a developer's
    /// credentials (Ai§6): compose passes it to <see cref="KoanEnv.Gate"/> and declares a refused source disabled. Null:
    /// nothing to gate.
    /// </summary>
    public KoanMagic? Gate { get; init; }

    /// <summary>
    /// Where the source is: an address, a path or an executable; <c>auto</c> to discover it, when discovery is allowed;
    /// null when nothing is configured. A source whose node has nothing to reach ignores it.
    /// </summary>
    public string? Route { get; init; }

    /// <summary>How many calls the source takes at once (Ai§5 T5); 0 means no limit. A stream holds its place until
    /// it ends.</summary>
    public int MaxConcurrent { get; init; }

    /// <summary>How the source reports token usage; <see cref="UsageShape.None"/> when it reports none.</summary>
    public UsageShape Usage { get; init; }

    /// <summary>What the source's node declares (core): the bound on its probe and first use, the credential it
    /// expects, the HTTP it speaks.</summary>
    public AdapterProfile Node { get; init; } = new();

    /// <summary>
    /// The limits of a model the adapter's catalog does not list (amended by consultant ruling, 2026-12-03): what the
    /// adapter states for any model it serves until a catalog entry says otherwise.
    /// </summary>
    public AiModelLimits DefaultLimits { get; init; } = AiModelLimits.Text;

    /// <summary>The model the adapter serves for each verb when a request names none. For a provider without a model
    /// route (no <c>IAiModelCatalog</c>) they are also its catalog, which is then not authoritative.</summary>
    public IReadOnlyDictionary<AiVerb, string> DefaultModels { get; init; } = new Dictionary<AiVerb, string>();
}
