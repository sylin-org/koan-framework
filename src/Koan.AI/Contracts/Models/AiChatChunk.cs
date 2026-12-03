namespace Koan.AI.Contracts.Models;

public record AiChatChunk
{
    public string? DeltaText { get; init; }
    public int Index { get; init; }
    public string? Model { get; init; }
    public string? AdapterId { get; init; }
    public int? TokensOutInc { get; init; }

    /// <summary>Complete tool calls, on the final chunk of a stream that asks for them (Ai§3 Stream parity).</summary>
    public IReadOnlyList<AiToolCall>? ToolCalls { get; init; }

    /// <summary>Why the model stopped, on the final chunk.</summary>
    public AiFinishReason? Finish { get; init; }

    /// <summary>The provider's own finish string, on the final chunk.</summary>
    public string? NativeFinish { get; init; }

    /// <summary>Input tokens for the whole call, on the final chunk when the provider reports them.</summary>
    public int? TokensIn { get; init; }

    /// <summary>Output tokens for the whole call, on the final chunk when the provider reports them.</summary>
    public int? TokensOut { get; init; }
}