using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Hosting.App;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Client;

/// <summary>
/// Dogfood #9a: <see cref="ChatOptions.VendorOptions"/> reaches the adapter request as
/// <see cref="AiPromptOptions.VendorOptions"/> instead of being dropped by <c>Ai.Chat</c>.
/// Revert proof: remove the <c>VendorOptions = ToVendorElements(options.VendorOptions)</c> line from
/// <c>Ai.BuildChatRequest</c> and both specs fail (the captured request carries no vendor options).
/// </summary>
[Trait("Category", "Unit")]
public sealed class ChatVendorOptionsSpec : IDisposable
{
    private const string ReasoningEffortKey = "reasoning_effort";
    private const string ReasoningEffortValue = "high";
    private const string NumCtxKey = "num_ctx";
    private const int NumCtxValue = 8192;
    private const string NestedKey = "provider";
    private const string NestedName = "fast-lane";
    private const string PreparsedKey = "logit_bias";
    private const string PreparsedJson = "{\"50256\":-100}";

    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public ChatVendorOptionsSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
    }

    [Fact]
    public async Task Chat_forwards_vendor_options_to_the_adapter_request()
    {
        AiChatRequest? captured = null;
        var pipeline = new CapturingPipeline(request => captured = request);
        using var preparsed = JsonDocument.Parse(PreparsedJson);

        using (Koan.AI.Ai.With(pipeline))
        {
            await Koan.AI.Ai.Chat("Hello", new ChatOptions
            {
                VendorOptions = new Dictionary<string, object>
                {
                    [ReasoningEffortKey] = ReasoningEffortValue,
                    [NumCtxKey] = NumCtxValue,
                    [NestedKey] = new VendorRoute(NestedName),
                    [PreparsedKey] = preparsed.RootElement,
                },
            });
        }

        captured.Should().NotBeNull();
        var vendor = captured!.Options?.VendorOptions;
        vendor.Should().NotBeNull("ChatOptions.VendorOptions must reach the adapter (dogfood #9a)");
        vendor!.Keys.Should().BeEquivalentTo(new[] { ReasoningEffortKey, NumCtxKey, NestedKey, PreparsedKey });
        vendor[ReasoningEffortKey].GetString().Should().Be(ReasoningEffortValue);
        vendor[NumCtxKey].GetInt32().Should().Be(NumCtxValue);
        vendor[NestedKey].ValueKind.Should().Be(JsonValueKind.Object);
        vendor[NestedKey].EnumerateObject().Single().Value.GetString().Should().Be(NestedName);
        vendor[PreparsedKey].GetRawText().Should().Be(PreparsedJson);
    }

    [Fact]
    public async Task ChatResult_forwards_vendor_options_and_leaves_them_null_when_absent()
    {
        var captured = new List<AiChatRequest>();
        var pipeline = new CapturingPipeline(captured.Add);

        using (Koan.AI.Ai.With(pipeline))
        {
            await Koan.AI.Ai.ChatResult("With vendor", new ChatOptions
            {
                VendorOptions = new Dictionary<string, object> { [ReasoningEffortKey] = ReasoningEffortValue },
            });
            await Koan.AI.Ai.ChatResult("Without vendor", new ChatOptions { Temperature = 0.1 });
        }

        captured.Should().HaveCount(2);
        captured[0].Options!.VendorOptions.Should().NotBeNull();
        captured[0].Options!.VendorOptions![ReasoningEffortKey].GetString().Should().Be(ReasoningEffortValue);
        captured[1].Options!.VendorOptions.Should().BeNull();
    }

    private sealed record VendorRoute(string Name);

    private sealed class CapturingPipeline(Action<AiChatRequest> onPrompt) : IAiPipeline
    {
        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
        {
            onPrompt(request);
            return Task.FromResult(new AiChatResponse { Text = "OK", Model = "fake", AdapterId = "fake" });
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            onPrompt(request);
            await Task.CompletedTask;
            yield return new AiChatChunk { DeltaText = "OK", Index = 0, Model = "fake" };
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
            => Task.FromResult("OK");

        public async IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield return new AiChatChunk { DeltaText = "OK", Index = 0, Model = "fake" };
        }
    }
}
