namespace Koan.AI.Contracts.Models;

public record AiChatResponse
{
    public string Text { get; init; } = "";
    /// <summary>Why the model stopped, in the words every provider shares; null when the provider gave none it maps.</summary>
    public AiFinishReason? Finish { get; init; }
    /// <summary>The provider's own finish string, as it sent it.</summary>
    public string? NativeFinish { get; init; }
    public int? TokensIn { get; init; }
    public int? TokensOut { get; init; }
    public string? Model { get; init; }
    public string? AdapterId { get; init; }

    /// <summary>Tool invocations requested by the model via native function calling, when any.</summary>
    public IReadOnlyList<AiToolCall>? ToolCalls { get; init; }
}