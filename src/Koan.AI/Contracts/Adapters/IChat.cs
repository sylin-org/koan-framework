using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// Chat/text-generation verb (Ai§4). Whether a provider streams natively is <see cref="IChatStream"/>; without it the
/// layer runs <see cref="Chat"/> and yields the answer as one chunk and the final chunk.
/// </summary>
public interface IChat : IAiProvider
{
    /// <summary>Send a chat request and return the complete response.</summary>
    Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default);
}
