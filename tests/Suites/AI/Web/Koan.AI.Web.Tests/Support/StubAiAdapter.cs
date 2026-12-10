using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Security;

namespace Koan.AI.Web.Tests.Support;

/// <summary>
/// A chat + embedding adapter (an unkeyed one cannot serve) that records every request the AI pipeline hands it (after routing stamped the member
/// connection string and the effective model) and answers through replaceable delegates. It declares the
/// <paramref name="reach"/> and <paramref name="callerPrompts"/> consent a connector's profile would (AI-0050).
/// </summary>
internal sealed class StubAiAdapter(
    string id,
    int priority = 50,
    bool keyed = true,
    AiReach reach = AiReach.Model,
    KoanMagic? callerPrompts = null) : IChatStream, IEmbed
{
    private readonly ConcurrentQueue<AiChatRequest> _chatRequests = new();
    private readonly ConcurrentQueue<AiChatRequest> _streamRequests = new();
    private readonly ConcurrentQueue<AiEmbeddingsRequest> _embedRequests = new();

    public string Id { get; } = id;
    public string Name => Id;
    public string Type => Id;

    // An unkeyed stub needs a credential nothing supplies, so compose leaves its node not in use and says why.
    public AiProfile Ai { get; } = new()
    {
        Transport = AiTransport.Local,
        Priority = priority,
        Reach = reach,
        CallerPrompts = callerPrompts,
        Routes = [AiWebTestSources.MemberUrl(id)],
        DefaultModels = new Dictionary<AiVerb, string>
        {
            [AiVerb.Chat] = AiWebTestSources.ModelFor(id, AiWebTestSources.Chat),
            [AiVerb.Embed] = AiWebTestSources.ModelFor(id, AiWebTestSources.Embedding)
        },
        Node = keyed ? new() : new() { Credential = new CredentialResolver().FromOptions($"Koan:Ai:{id}:ApiKey", null) }
    };

    public Func<AiChatRequest, CancellationToken, Task<AiChatResponse>>? OnChat { get; set; }

    public Func<AiChatRequest, CancellationToken, IAsyncEnumerable<AiChatChunk>>? OnStream { get; set; }

    public Func<AiEmbeddingsRequest, CancellationToken, Task<AiEmbeddingsResponse>>? OnEmbed { get; set; }

    public IReadOnlyList<AiChatRequest> ChatRequests => _chatRequests.ToArray();

    public IReadOnlyList<AiChatRequest> StreamRequests => _streamRequests.ToArray();

    public IReadOnlyList<AiEmbeddingsRequest> EmbedRequests => _embedRequests.ToArray();

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

    public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        _chatRequests.Enqueue(request);
        return OnChat is { } answer
            ? answer(request, ct)
            : Task.FromResult(new AiChatResponse { Text = "ok", Finish = AiFinishReason.Stop, Model = request.Model, AdapterId = Id });
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        _streamRequests.Enqueue(request);
        var source = OnStream ?? DefaultStream;
        await foreach (var chunk in source(request, ct).WithCancellation(ct))
        {
            yield return chunk;
        }
    }

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        _embedRequests.Enqueue(request);
        return OnEmbed is { } answer
            ? answer(request, ct)
            : Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = request.Input.Select(_ => new[] { 1f, 0f }).ToList(),
                Model = request.Model,
                Dimension = 2
            });
    }

    private async IAsyncEnumerable<AiChatChunk> DefaultStream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        yield return new AiChatChunk { DeltaText = "ok", Index = 0, Model = request.Model, AdapterId = Id };
    }
}
