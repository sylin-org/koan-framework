namespace Koan.AI.Contracts.Models;

public record AiChatRequest
{
    public List<AiMessage> Messages { get; init; } = new();
    public string? Model { get; init; }
    public AiPromptOptions? Options { get; init; }

    /// <summary>
    /// Functions the model may call natively. Adapters whose provider supports tool calling translate
    /// them to the wire format and surface requested invocations on <see cref="AiChatResponse.ToolCalls"/>;
    /// adapters without support ignore this member, leaving any text-protocol fallback to the caller.
    /// </summary>
    public IReadOnlyList<AiToolDefinition>? Tools { get; init; }
    public AiRouteHints? Route { get; init; }
    public AiConversationContext? Context { get; init; }
    public List<AiAugmentationInvocation> Augmentations { get; init; } = new();

    /// <summary>
    /// ADR-0015: Internal property set by router to inject the source route into adapter.
    /// Adapters use this to route to specific endpoints in singleton pattern.
    /// </summary>
    public string? InternalConnectionString { get; set; }

    /// <summary>
    /// AI-0050: the in-process URL pin set by <c>AiConversationBuilder.WithUrl</c>. Not public, so no serializer binds
    /// it from a request body; it is a member so a <c>with</c> copy keeps it.
    /// </summary>
    internal Koan.AI.Pipeline.AiUrlRoute? UrlRoute { get; init; }
}