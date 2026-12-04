using Koan.AI.Contracts;
using Koan.AI.Catalog;
using Koan.AI.Streaming;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Limits;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Pipeline;

internal sealed class AdapterBackedChatClient : IChatClient
{
    private readonly AiCategoryRouter _routing;
    private readonly ILogger<AdapterBackedChatClient> _logger;

    public AdapterBackedChatClient(AiCategoryRouter routing, ILogger<AdapterBackedChatClient> logger)
    {
        _routing = routing ?? throw new ArgumentNullException(nameof(routing));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (messages is null) throw new ArgumentNullException(nameof(messages));

        var request = ChatOptionsMapper.CreateChatRequest(messages, options);
        var resolution = _routing.ResolveChat(request);

        var chatAdapter = resolution.Adapter as IChat
            ?? throw new InvalidOperationException(
                $"Adapter '{resolution.Adapter.Id}' does not implement IChat");

        request = request with { Model = AiModelCatalog.Resolve(resolution.Adapter, AiVerb.Chat, resolution.EffectiveModel ?? request.Model) };

        // The route is read once the call has met the source's node: the server that serves then.
        string? route = null;
        var response = await AiTraceScope.Call(
            resolution.Adapter, "Chat", request.Model,
            token => chatAdapter.Chat(request with { InternalConnectionString = route = resolution.Route }, token),
            static answer => (answer.Model, answer.TokensIn, answer.TokensOut),
            cancellationToken, validateModel: resolution.ValidateModel,
            prepare: () =>
            {
                var result = ChatOptionsMapper.RestrictSampling(
                    resolution.Slot is { } slot ? AiLimits.Of(slot, request.Model) : resolution.Adapter.Ai.DefaultLimits,
                    request);
                request = result.Request;
                return result.Note;
            }).ConfigureAwait(false);

        _logger.LogInformation(
            "AI prompt served by adapter {Adapter} ({Category}) via {Source} at {Route}",
            resolution.Adapter.Id,
            resolution.Category,
            resolution.Source,
            route);

        return ChatResponseMapper.FromAiChatResponse(response with { AdapterId = resolution.Adapter.Id });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (messages is null) throw new ArgumentNullException(nameof(messages));

        var request = ChatOptionsMapper.CreateChatRequest(messages, options);
        var resolution = _routing.ResolveChat(request);

        var chatAdapter = resolution.Adapter as IChat
            ?? throw new InvalidOperationException(
                $"Adapter '{resolution.Adapter.Id}' does not implement IChat");

        request = request with { Model = AiModelCatalog.Resolve(resolution.Adapter, AiVerb.Chat, resolution.EffectiveModel ?? request.Model) };

        // A provider that does not stream natively answers once; the layer yields that answer as the stream (Ai§4).
        // The route is read once the call has met the source's node: the server that serves then.
        var chunks = AiTraceScope.CallStream(
            resolution.Adapter, "Stream", request.Model,
            token => chatAdapter is IChatStream streaming
                ? streaming.Stream(request with { InternalConnectionString = resolution.Route }, token)
                : Answered(chatAdapter, request with { InternalConnectionString = resolution.Route }, token),
            static chunk => (chunk.Model, chunk.TokensIn, chunk.TokensOut),
            cancellationToken, validateModel: resolution.ValidateModel,
            prepare: () =>
            {
                var result = ChatOptionsMapper.RestrictSampling(
                    resolution.Slot is { } slot ? AiLimits.Of(slot, request.Model) : resolution.Adapter.Ai.DefaultLimits,
                    request);
                request = result.Request;
                return result.Note;
            });

        var index = 0;
        await foreach (var chunk in chunks.ConfigureAwait(false))
        {
            _logger.LogDebug(
                "Streaming chunk {ChunkIndex} from adapter {Adapter}",
                index++,
                resolution.Adapter.Id);
            yield return ChatResponseMapper.FromAiChatChunk(chunk with { AdapterId = resolution.Adapter.Id });
        }
    }

    private static async IAsyncEnumerable<AiChatChunk> Answered(
        IChat chat, AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chunk in AiStreamAssembler.Single(await chat.Chat(request, ct).ConfigureAwait(false), ct).ConfigureAwait(false))
            yield return chunk;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
        // No managed resources.
    }
}
