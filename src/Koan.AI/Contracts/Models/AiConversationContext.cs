using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Koan.AI.Contracts.Models;

/// <summary>
/// Carries optional contextual metadata that can influence routing, augmentations, or
/// downstream adapters (profiles, budgets, tenant identifiers, etc.).
/// </summary>
public sealed record AiConversationContext
{
    /// <summary>
    /// Named conversation profile (e.g., "support", "sales") that adapters may use to select
    /// a default model or prompt template.
    /// </summary>
    public string? Profile { get; init; }

    /// <summary>
    /// Optional budget identifier or cost center.
    /// </summary>
    public string? Budget { get; init; }

    /// <summary>
    /// Arbitrary key/value metadata propagated alongside the conversation.
    /// </summary>
    public IDictionary<string, string>? Tags { get; init; }

    /// <summary>
    /// Optional references to external resources that augmentations may hydrate (e.g., document IDs).
    /// </summary>
    public IList<string>? GroundingReferences { get; init; }

    /// <summary>
    /// Who wrote the prompt (AI-0050); <see cref="AiAuthor.Application"/> by default. A projection that binds a request
    /// from the wire sets <see cref="AiAuthor.Caller"/> after binding. It is never read from a body: a caller cannot
    /// claim to be the application.
    /// </summary>
    [JsonIgnore]
    public AiAuthor Author { get; init; }
}
