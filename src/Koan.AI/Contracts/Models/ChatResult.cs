using System;

namespace Koan.AI.Contracts.Models;

/// <summary>
/// Rich result from a chat operation, returned by <c>Ai.ChatResult()</c>.
/// </summary>
public sealed record ChatResult
{
    /// <summary>Generated text response.</summary>
    public string Text { get; init; } = "";

    /// <summary>Model that served the request.</summary>
    public string? Model { get; init; }

    /// <summary>Total tokens consumed (input + output).</summary>
    public int? TokensUsed { get; init; }

    /// <summary>Input token count.</summary>
    public int? TokensIn { get; init; }

    /// <summary>Output token count.</summary>
    public int? TokensOut { get; init; }

    /// <summary>End-to-end latency.</summary>
    public TimeSpan? Latency { get; init; }

    /// <summary>Adapter that handled the request.</summary>
    public string? AdapterId { get; init; }

    /// <summary>Why generation stopped, in the words every provider shares.</summary>
    public AiFinishReason? Finish { get; init; }

    /// <summary>The provider's own finish string (e.g., "end_turn", "MAX_TOKENS").</summary>
    public string? NativeFinish { get; init; }

    /// <summary>Tool calls requested by the model via native function calling, when any.</summary>
    public IReadOnlyList<AiToolCall>? ToolCalls { get; init; }
}

