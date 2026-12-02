using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Pipeline;

/// <summary>
/// Composes registered <see cref="IAiMiddleware"/> instances in registration order
/// (first registered is outermost) around an inner <see cref="IAiPipeline"/>.
/// </summary>
internal sealed class MiddlewareAiPipeline : IAiPipeline
{
    private readonly Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> _promptChain;
    private readonly Func<AiChatRequest, CancellationToken, IAsyncEnumerable<AiChatChunk>> _streamChain;
    private readonly Func<AiEmbeddingsRequest, CancellationToken, Task<AiEmbeddingsResponse>> _embedChain;

    public MiddlewareAiPipeline(IAiPipeline inner, IReadOnlyList<IAiMiddleware> middlewares)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(middlewares);

        Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> promptNext = inner.Prompt;
        Func<AiChatRequest, CancellationToken, IAsyncEnumerable<AiChatChunk>> streamNext = inner.Stream;
        Func<AiEmbeddingsRequest, CancellationToken, Task<AiEmbeddingsResponse>> embedNext = inner.Embed;

        for (var i = middlewares.Count - 1; i >= 0; i--)
        {
            var middleware = middlewares[i];
            var currentPromptNext = promptNext;
            promptNext = (req, ct) => middleware.Prompt(req, currentPromptNext, ct);

            var currentStreamNext = streamNext;
            streamNext = (req, ct) => middleware.Stream(req, currentStreamNext, ct);

            var currentEmbedNext = embedNext;
            embedNext = (req, ct) => middleware.Embed(req, currentEmbedNext, ct);
        }

        _promptChain = promptNext;
        _streamChain = streamNext;
        _embedChain = embedNext;
    }

    public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
        => _promptChain(request, ct);

    public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default)
        => _streamChain(request, ct);

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        => _embedChain(request, ct);

    public async Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
    {
        var response = await Prompt(new AiChatRequest
        {
            Messages = [new("user", message)],
            Model = model,
            Options = opts,
        }, ct).ConfigureAwait(false);
        return response.Text;
    }

    public IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
        => Stream(new AiChatRequest
        {
            Messages = [new("user", message)],
            Model = model,
            Options = opts,
        }, ct);
}
