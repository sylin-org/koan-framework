namespace Koan.AI.Streaming;

/// <summary>How a provider reports token usage (Ai§3 Usage, Ai§5 T2): while it streams, and whether it reports any.</summary>
public enum UsageShape
{
    /// <summary>Each report is the running total so far (Gemini, Anthropic's <c>message_delta</c>, the OpenAI wire's
    /// final usage chunk); the last report is the call's usage.</summary>
    Cumulative,

    /// <summary>Each report counts only what arrived since the previous one; the call's usage is their sum.</summary>
    Incremental,

    /// <summary>The provider reports no usage (Ai§3 Usage): a receipt says so and leaves the counts empty, never 0.</summary>
    None
}
