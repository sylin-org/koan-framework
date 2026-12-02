using System.Runtime.CompilerServices;
using Koan.AI;
using Koan.AI.Caching;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

namespace Koan.Tests.AI.Unit.Specs.Caching;

[Trait("Category", "Unit")]
public sealed class AiCacheBoundedEvictionSpec
{
    [Fact]
    public async Task Unexpiring_entries_are_bounded_and_oldest_evicted_in_batches()
    {
        var ct = TestContext.Current.CancellationToken;
        using var _ = Ai.With(new IsolatedPipeline());

        AiCache.TryGetPolicy(typeof(UnexpiringItem), out var policy).Should().BeTrue();
        policy.Ttl.Should().BeNull();

        for (var i = 0; i < 4200; i++)
        {
            await AiCache.SetAsync($"bounded:{i}", new UnexpiringItem(i), policy, ct);
        }

        AiCache.GetInProcessEntryCount().Should().BeLessThanOrEqualTo(4096);
        AiCache.GetInProcessEntryCount().Should().Be(3176);

        var oldest = await AiCache.TryGetAsync<UnexpiringItem>("bounded:0", ct);
        oldest.Hit.Should().BeFalse("oldest entries should be evicted once the 4096-entry cap is hit");

        var evictedBoundary = await AiCache.TryGetAsync<UnexpiringItem>("bounded:1023", ct);
        evictedBoundary.Hit.Should().BeFalse();

        var survivingBoundary = await AiCache.TryGetAsync<UnexpiringItem>("bounded:1024", ct);
        survivingBoundary.Hit.Should().BeTrue();

        var newest = await AiCache.TryGetAsync<UnexpiringItem>("bounded:4199", ct);
        newest.Hit.Should().BeTrue();
        newest.Value.Should().Be(new UnexpiringItem(4199));
    }

    [Fact]
    public async Task Canceled_token_throws_OperationCanceledException_from_TryGetAsync_and_SetAsync()
    {
        using var _ = Ai.With(new IsolatedPipeline());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> getAct = () => AiCache.TryGetAsync<UnexpiringItem>("cancel:key", cts.Token);
        Func<Task> setAct = () => AiCache.SetAsync("cancel:key", new UnexpiringItem(1), new AiCachePolicy(null), cts.Token);

        await getAct.Should().ThrowAsync<OperationCanceledException>();
        await setAct.Should().ThrowAsync<OperationCanceledException>();
    }

    [AiCache(Seconds = 0)]
    private sealed record UnexpiringItem(int Id);

    private sealed class IsolatedPipeline : IAiPipeline
    {
        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
