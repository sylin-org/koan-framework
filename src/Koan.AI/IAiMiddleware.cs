using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts.Models;

namespace Koan.AI;

/// <summary>
/// Intercepts AI pipeline operations (<c>Prompt</c>, <c>Stream</c>, and <c>Embed</c>) around the inner
/// <see cref="Contracts.IAiPipeline"/> without displacing built-in caching, telemetry, or routing.
/// </summary>
public interface IAiMiddleware
{
    Task<AiChatResponse> Prompt(
        AiChatRequest request,
        Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> next,
        CancellationToken ct = default)
        => next(request, ct);

    IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        Func<AiChatRequest, CancellationToken, IAsyncEnumerable<AiChatChunk>> next,
        CancellationToken ct = default)
        => next(request, ct);

    Task<AiEmbeddingsResponse> Embed(
        AiEmbeddingsRequest request,
        Func<AiEmbeddingsRequest, CancellationToken, Task<AiEmbeddingsResponse>> next,
        CancellationToken ct = default)
        => next(request, ct);
}
