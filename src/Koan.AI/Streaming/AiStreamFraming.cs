namespace Koan.AI.Streaming;

/// <summary>How a provider frames the events of a streamed answer (Ai§5 T1).</summary>
public enum AiStreamFraming
{
    /// <summary>Server-sent events: <c>event:</c> and <c>data:</c> fields, a blank line between events, comments
    /// starting with <c>:</c>, and a <c>data: [DONE]</c> sentinel that ends the stream.</summary>
    ServerSentEvents,

    /// <summary>One JSON document per line (NDJSON, JSON lines), as Ollama's API and a CLI's stdout write it.
    /// Blank lines are skipped.</summary>
    JsonLines
}
