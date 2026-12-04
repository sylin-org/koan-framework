using Koan.AI.Contracts;
using Koan.AI.Catalog;
using Koan.AI.Limits;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Pipeline;

internal sealed class AdapterBackedEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly AiCategoryRouter _routing;
    private readonly ILogger<AdapterBackedEmbeddingGenerator> _logger;

    public AdapterBackedEmbeddingGenerator(AiCategoryRouter routing, ILogger<AdapterBackedEmbeddingGenerator> logger)
    {
        _routing = routing ?? throw new ArgumentNullException(nameof(routing));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));

        var request = ChatOptionsMapper.CreateEmbeddingRequest(values, options);
        var resolution = _routing.ResolveEmbeddings(request);

        var embedAdapter = resolution.Adapter as IEmbed
            ?? throw new InvalidOperationException(
                $"Adapter '{resolution.Adapter.Id}' does not implement IEmbed");

        request = request with { Model = AiModelCatalog.Resolve(resolution.Adapter, AiVerb.Embed, resolution.EffectiveModel ?? request.Model) };
        await AiTraceScope.EnsureReady(resolution.Adapter, "Embed", request.Model, resolution.ValidateModel, cancellationToken).ConfigureAwait(false);

        // A batch above the model's MaxBatch is split here (Ai§4 IEmbed): one adapter call, and one receipt, per part.
        var limit = (resolution.Slot is { } slot ? AiLimits.Of(slot, request.Model) : resolution.Adapter.Ai.DefaultLimits).MaxBatch;
        var parts = limit is > 0 && request.Input.Count > limit
            ? request.Input.Chunk(limit.Value).Select(static part => part.ToList()).ToList()
            : [request.Input];

        AiEmbeddingsResponse? response = null;
        foreach (var input in parts)
        {
            // The route is read once the call has met the source's node: the server that serves then.
            var part = request with { Input = input };
            var answer = await AiTraceScope.Call(
                resolution.Adapter, "Embed", request.Model,
                token => embedAdapter.Embed(part with { InternalConnectionString = resolution.Route }, token),
                static answer => (answer.Model, answer.TokensIn, (int?)null),
                cancellationToken, validateModel: resolution.ValidateModel).ConfigureAwait(false);
            response = response is null
                ? answer
                : response with
                {
                    Vectors = [.. response.Vectors, .. answer.Vectors],
                    TokensIn = response.TokensIn is null && answer.TokensIn is null
                        ? null
                        : (response.TokensIn ?? 0) + (answer.TokensIn ?? 0)
                };
        }

        _logger.LogInformation(
            "Generated embeddings via adapter {Adapter} ({Category}) for model {Model}",
            resolution.Adapter.Id,
            resolution.Category,
            response!.Model ?? resolution.EffectiveModel ?? "unknown");

        return ChatResponseMapper.FromAiEmbeddingsResponse(response!);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
        // Nothing to dispose.
    }
}
