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

    /// <summary>What the source can reach besides its answer (AI-0050); <see cref="AiReach.Model"/> unless the adapter
    /// declares otherwise.</summary>
    public AiReach Reach { get; init; }

    /// <summary>
    /// For a <see cref="AiReach.HostAgent"/> source, what taking a prompt a remote caller wrote risks, and its options'
    /// consent to it (<c>AllowCallerPrompts</c>; AI-0050). Unlike <see cref="Gate"/> it is off in every environment until
    /// <see cref="KoanMagic.Consent"/> is given: the router reads the consent alone. Null: the source takes no caller's
    /// prompt.
    /// </summary>
    public KoanMagic? CallerPrompts { get; init; }

    /// <summary>
    /// Where the source is, in the order a call tries its servers: each an address, a path or an executable. One route
    /// is the common case; <c>auto</c> discovers it, when discovery is allowed, and is allowed only alone. Empty when
    /// nothing is configured. Compose reads it to declare the source's node (core's <c>Route</c> for one, <c>Routes</c>
    /// for several); a source whose node has nothing to reach ignores it.
    /// </summary>
    public IReadOnlyList<string> Routes { get; init; } = [];

    /// <summary>
    /// The configuration key that sets <see cref="Routes"/> (for Ollama, <c>Koan:Ai:Ollama:Endpoints</c>): the setting a
    /// correction names when a route is configured somewhere the adapter does not read.
    /// </summary>
    public string? RouteSetting { get; init; }

    /// <summary>
    /// A configuration problem the adapter found while resolving <see cref="Routes"/> (two placements, or more servers
    /// than its setting takes), with its correction. Compose makes it the source node's Misconfigured verdict instead of
    /// throwing; null when the routes resolved.
    /// </summary>
    public (string Message, string Correction)? Misconfigured { get; init; }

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
