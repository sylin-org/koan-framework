using System.Runtime.CompilerServices;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Diagnostics;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs;

public sealed class AiMiddlewareAndReasoningOptionsSpec
{
    [Fact]
    public async Task AddAiMiddleware_Composes_In_Registration_Order()
    {
        var ct = TestContext.Current.CancellationToken;
        var trace = new List<string>();
        await using var host = await KoanTestHost.StartAsync(services =>
        {
            services.AddSingleton(trace);
            services.AddAiMiddleware<FirstOrderMiddleware>();
            services.AddAiMiddleware<SecondOrderMiddleware>();
            services.AddInMemoryAi(ai => ai.StubChat("ok"));
        }, ct: ct);

        (await Ai.Chat("hi", ct)).Should().Be("ok");
        await foreach (var _ in Ai.Stream("hi", ct)) { }
        (await Ai.Embed("hi", ct)).Should().NotBeEmpty();

        trace.Should().Equal(
            "first:prompt:in", "second:prompt:in", "second:prompt:out", "first:prompt:out",
            "first:stream:in", "second:stream:in", "second:stream:out", "first:stream:out",
            "first:embed:in", "second:embed:in", "second:embed:out", "first:embed:out");
    }

    [Fact]
    public async Task ChatOptions_Reasoning_Properties_Forward_To_AiPromptOptions()
    {
        var ct = TestContext.Current.CancellationToken;
        var capture = new CaptureMiddleware();
        await using var host = await KoanTestHost.StartAsync(services =>
        {
            services.AddSingleton(capture);
            services.AddSingleton<IAiMiddleware>(capture);
            services.AddInMemoryAi(ai => ai.StubChat("reasoned"));
        }, ct: ct);

        var reply = await Ai.Chat("solve", new ChatOptions
        {
            Effort = AiReasoningEffort.High,
            ThinkingBudgetTokens = 2048
        }, ct);

        reply.Should().Be("reasoned");
        capture.LastRequest?.Options?.Effort.Should().Be(AiReasoningEffort.High);
        capture.LastRequest?.Options?.ThinkingBudgetTokens.Should().Be(2048);
    }

    [Fact]
    public async Task Startup_Records_Capability_Election_Facts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanTestHost.StartAsync(
            services => services.AddInMemoryAi(),
            ct: ct);

        var facts = host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;
        facts.Should().Contain(f =>
            f.Code == "ai.elected.chat" && f.Kind == KoanFactKind.Election &&
            f.State == KoanFactState.Selected && f.Summary.Contains("inmemory-ai"));
        facts.Should().Contain(f =>
            f.Code == "ai.elected.embed" && f.Kind == KoanFactKind.Election &&
            f.State == KoanFactState.Selected && f.Summary.Contains("inmemory-ai"));
        facts.Should().Contain(f =>
            f.Code == "ai.elected.judge" && f.Kind == KoanFactKind.Election &&
            f.State == KoanFactState.Selected && f.Summary.Contains("inmemory-ai"));
    }

    [Fact]
    public async Task InMemoryAi_StrictSchemaStubs_Throws_On_Unstubbed_Schema_Request()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanTestHost.StartAsync(
            services => services.AddInMemoryAi(ai => ai.StrictSchemaStubs = true),
            ct: ct);

        (await Ai.Chat("plain hello", ct)).Should().Be("inmemory: plain hello");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Ai.Understand<SampleSchemaItem>("extract this", ct: ct));
        ex.Message.Should().Contain(nameof(SampleSchemaItem));
    }
}

public sealed record SampleSchemaItem(string Title);

file class OrderedMiddleware(List<string> trace, string tag) : IAiMiddleware
{
    public async Task<AiChatResponse> Prompt(
        AiChatRequest request, Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> next, CancellationToken ct = default)
    {
        trace.Add($"{tag}:prompt:in");
        var result = await next(request, ct).ConfigureAwait(false);
        trace.Add($"{tag}:prompt:out");
        return result;
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request, Func<AiChatRequest, CancellationToken, IAsyncEnumerable<AiChatChunk>> next, [EnumeratorCancellation] CancellationToken ct = default)
    {
        trace.Add($"{tag}:stream:in");
        await foreach (var chunk in next(request, ct).ConfigureAwait(false)) yield return chunk;
        trace.Add($"{tag}:stream:out");
    }

    public async Task<AiEmbeddingsResponse> Embed(
        AiEmbeddingsRequest request, Func<AiEmbeddingsRequest, CancellationToken, Task<AiEmbeddingsResponse>> next, CancellationToken ct = default)
    {
        trace.Add($"{tag}:embed:in");
        var result = await next(request, ct).ConfigureAwait(false);
        trace.Add($"{tag}:embed:out");
        return result;
    }
}

file sealed class FirstOrderMiddleware(List<string> trace) : OrderedMiddleware(trace, "first");
file sealed class SecondOrderMiddleware(List<string> trace) : OrderedMiddleware(trace, "second");

file sealed class CaptureMiddleware : IAiMiddleware
{
    public AiChatRequest? LastRequest { get; private set; }

    public Task<AiChatResponse> Prompt(
        AiChatRequest request, Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> next, CancellationToken ct = default)
    {
        LastRequest = request;
        return next(request, ct);
    }
}
