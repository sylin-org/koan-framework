using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// A chat provider that streams its answer natively (Ai§4, a mechanism). The stream carries what a chat response
/// carries: text deltas, then a final chunk with complete tool calls, the finish reason and usage (Ai§3 Stream parity).
/// A provider without it is streamed by the layer as one chunk.
/// </summary>
public interface IChatStream : IChat
{
    /// <summary>Stream the answer to a chat request.</summary>
    IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default);
}
