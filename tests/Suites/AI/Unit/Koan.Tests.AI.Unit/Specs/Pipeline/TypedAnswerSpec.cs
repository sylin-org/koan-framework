using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Pipeline;

/// <summary>
/// Ai§3 Typed output: the layer checks a typed call's answer once. An answer that finished <c>Refused</c>,
/// <c>Blocked</c> or <c>Length</c> fails with that AI kind (<c>Length</c> is <see cref="AiFailureKind.Truncated"/>)
/// and is not repaired; one that finished normally but does not read as the type is core's
/// <see cref="AdapterFailureKind.InvalidResponse"/> after the one repair. None is retry-safe.
/// </summary>
public sealed class TypedAnswerSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AiFinishReason.Refused, "refusal", AiFailureKind.Refused)]
    [InlineData(AiFinishReason.Blocked, "content_filter", AiFailureKind.Blocked)]
    [InlineData(AiFinishReason.Length, "max_tokens", AiFailureKind.Truncated)]
    public async Task A_typed_answer_that_did_not_finish_normally_fails_with_its_kind_and_is_not_repaired(
        AiFinishReason finish, string native, AiFailureKind expected)
    {
        var answers = new ScriptedAnswers(new AiChatResponse { Text = """{"Title":""", Finish = finish, NativeFinish = native, AdapterId = "spec" });
        await using var host = await Start(answers);

        var act = () => Ai.Understand<TypedItem>("extract this", ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Meaning.FamilyKind.Should().Be(expected);
        failure.NativeCode.Should().Be(native);
        failure.RetrySafe.Should().BeFalse();
        failure.NodeId.Should().Be("ai:spec");
        failure.Message.Should().NotContain("{\"Title\"", "the message never carries the model's text");
        answers.Calls.Should().Be(1, "a refused, blocked or truncated answer is not sent back for repair");
    }

    [Fact]
    public async Task A_truncated_answer_names_the_fix()
    {
        var answers = new ScriptedAnswers(new AiChatResponse { Text = "{", Finish = AiFinishReason.Length });
        await using var host = await Start(answers);

        var act = () => Ai.Chat<TypedItem>("extract this", Ct);

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Message.Should().Contain("MaxTokens");
    }

    [Fact]
    public async Task An_answer_that_finished_normally_but_does_not_read_is_an_invalid_response_after_one_repair()
    {
        var answers = new ScriptedAnswers(
            new AiChatResponse { Text = "not json", Finish = AiFinishReason.Stop },
            new AiChatResponse { Text = "still not json", Finish = AiFinishReason.Stop });
        await using var host = await Start(answers);

        var act = () => Ai.Understand<TypedItem>("extract this", ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.Meaning.FamilyKind.Should().BeNull("a parse failure is core's kind, not a family kind");
        failure.RetrySafe.Should().BeFalse();
        answers.Calls.Should().Be(2);
    }

    [Fact]
    public async Task A_typed_chat_whose_answer_does_not_read_is_an_invalid_response()
    {
        var answers = new ScriptedAnswers(new AiChatResponse { Text = "not json", Finish = AiFinishReason.Stop });
        await using var host = await Start(answers);

        var act = () => Ai.Chat<TypedItem>("extract this", Ct);

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task An_answer_that_finished_normally_and_reads_is_returned()
    {
        var answers = new ScriptedAnswers(new AiChatResponse { Text = """{"Title":"ok"}""", Finish = AiFinishReason.Stop });
        await using var host = await Start(answers);

        (await Ai.Understand<TypedItem>("extract this", ct: Ct)).Title.Should().Be("ok");
    }

    private static Task<KoanTestHost> Start(ScriptedAnswers answers)
        => KoanTestHost.Start(services =>
        {
            services.AddSingleton<IAiMiddleware>(answers);
            services.AddInMemoryAi();
        }, ct: Ct);

    public sealed record TypedItem(string Title);

    /// <summary>Answers each prompt with the next scripted response, the last one repeating; never calls the adapter.</summary>
    private sealed class ScriptedAnswers(params AiChatResponse[] responses) : IAiMiddleware
    {
        public int Calls { get; private set; }

        public Task<AiChatResponse> Prompt(
            AiChatRequest request, Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> next, CancellationToken ct = default)
            => Task.FromResult(responses[Math.Min(Calls++, responses.Length - 1)]);
    }
}
