using Koan.Core.Failures;
using System.Runtime.CompilerServices;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Testing.Integration;

namespace Koan.Tests.AI.Unit.Specs.Usage;

/// <summary>
/// Ai§5 T4 and T5, Ai§3 Usage, ruling Q4: the layer records one receipt around every adapter call, plain chat and
/// stream included; a source that reports no usage says so instead of reporting zero; a failed call's receipt carries
/// its failure kind; a source's gate admits <c>MaxConcurrent</c> calls, and a stream holds its place until it ends.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiUsageAndGateSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UsageReported_a_source_without_usage_says_so_instead_of_reporting_zero()
    {
        await using var host = await Start(new Stub("silent", UsageShape.None, maxConcurrent: 0));
        var quiet = await Ai.Traced(() => Ai.Chat("hello", Ct));

        var step = quiet.Receipt.Steps.Should().ContainSingle().Subject;
        step.Kind.Should().Be("Chat");
        step.Provider.Should().Be("silent");
        step.UsageReported.Should().BeFalse();
        step.TokensIn.Should().BeNull("a source that reports no usage is not reported as zero");
        step.TokensOut.Should().BeNull();
    }

    [Fact]
    public async Task UsageReported_a_reporting_source_counts_on_chat_and_on_the_stream()
    {
        await using var host = await Start(new Stub("counting", UsageShape.Cumulative, maxConcurrent: 0));

        var chat = await Ai.Traced(() => Ai.Chat("hello", Ct));
        var step = chat.Receipt.Steps.Should().ContainSingle().Subject;
        (step.TokensIn, step.TokensOut, step.UsageReported).Should().Be((5, 7, true));

        var streamed = await Ai.Traced(async () =>
        {
            await foreach (var _ in Ai.Stream("hello", Ct)) { }
            return 0;
        });
        var streamStep = streamed.Receipt.Steps.Should().ContainSingle().Subject;
        streamStep.Kind.Should().Be("Stream");
        (streamStep.TokensIn, streamStep.TokensOut).Should().Be((5, 7));
    }

    [Fact]
    public async Task A_failed_call_records_its_failure_kind_and_rethrows()
    {
        await using var host = await Start(new Stub("failing", UsageShape.Cumulative, maxConcurrent: 0) { Fails = true });

        var events = new List<AiTraceEvent>();
        await foreach (var trace in Ai.StreamTrace(token => Ai.Chat("hello", token), Ct)) events.Add(trace);

        var step = events.Where(static e => e.Type == "step.completed").Should().ContainSingle().Subject.Step!;
        step.Provider.Should().Be("failing");
        step.Failure.Should().Be(nameof(AiFailureKind.Truncated));
        events.Should().Contain(static e => e.Type == "error");
    }

    [Fact]
    public async Task The_gate_admits_MaxConcurrent_calls_and_a_stream_holds_its_place_until_it_ends()
    {
        var stub = new Stub("gated", UsageShape.Cumulative, maxConcurrent: 1);
        await using var host = await Start(stub);

        await using var stream = Ai.Stream("first", Ct).GetAsyncEnumerator(Ct);
        (await stream.MoveNextAsync()).Should().BeTrue("the stream started and holds the only place");

        var second = Ai.Chat("second", Ct);
        await Task.Delay(200, Ct);
        second.IsCompleted.Should().BeFalse("the stream still holds the gate's only place");

        stub.Release.TrySetResult();
        while (await stream.MoveNextAsync()) { }

        (await second.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Should().Be("answer");
    }

    private static Task<KoanTestHost> Start(Stub stub)
        => KoanTestHost.Start(
            services => services.AddAiProvider(_ => stub),
            host =>
            {
                host.WithSetting("Koan:Providers:Ai", stub.Id);
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
                    host.WithSetting(key, "koan-spec-missing-cli");
            },
            ct: Ct);

    private sealed class Stub(string id, UsageShape usage, int maxConcurrent) : IChatStream
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fails { get; init; }
        public string Id => id;
        public string Name => id;
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Usage = usage, MaxConcurrent = maxConcurrent };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Fails
                ? throw new AdapterFailureException(AiFailure.Meaning(AiFailureKind.Truncated), null, false, "The answer was cut off.")
                : Task.FromResult(new AiChatResponse { Text = "answer", AdapterId = id, Model = "stub-1", TokensIn = 5, TokensOut = 7 });

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new AiChatChunk { DeltaText = "a", Model = "stub-1" };
            if (maxConcurrent > 0) await Release.Task.WaitAsync(ct).ConfigureAwait(false);
            yield return new AiChatChunk { DeltaText = "b", Model = "stub-1", TokensIn = 5, TokensOut = 7, Finish = AiFinishReason.Stop };
        }
    }
}
