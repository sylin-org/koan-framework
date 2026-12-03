using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.AI.Pipeline;
using Microsoft.Extensions.AI;

namespace Koan.Tests.AI.Unit.Specs.Pipeline;

/// <summary>
/// Ai§3 Finish reason: an adapter declares a <see cref="FinishMap"/> from its native finish strings to
/// <see cref="AiFinishReason"/>; the response carries both, and the Microsoft.Extensions.AI bridge keeps the word.
/// </summary>
public sealed class FinishReasonMapSpec
{
    [Fact]
    public void A_map_answers_its_strings_ignoring_case_and_space_and_nothing_for_an_unknown_one()
    {
        var map = new FinishMap(("end_turn", AiFinishReason.Stop), ("max_tokens", AiFinishReason.Length));

        map.Map(" END_TURN ").Should().Be(AiFinishReason.Stop);
        map.Map("max_tokens").Should().Be(AiFinishReason.Length);
        map.Map("pause_turn").Should().BeNull("a string the provider sends that the map does not know means nothing");
        map.Map(null).Should().BeNull();
    }

    [Fact]
    public void A_string_mapped_twice_is_refused_when_the_map_is_built()
    {
        var act = () => new FinishMap(("stop", AiFinishReason.Stop), ("STOP", AiFinishReason.Length));

        act.Should().Throw<ArgumentException>().WithMessage("*mapped twice*");
    }

    [Theory]
    [InlineData("stop", AiFinishReason.Stop)]
    [InlineData("length", AiFinishReason.Length)]
    [InlineData("tool_calls", AiFinishReason.ToolCalls)]
    [InlineData("function_call", AiFinishReason.ToolCalls)]
    [InlineData("content_filter", AiFinishReason.Blocked)]
    public void The_openai_wire_maps_its_finish_strings(string native, AiFinishReason expected)
        => OpenAiCompatibleAdapterBase.WireFinish.Map(native).Should().Be(expected);

    [Theory]
    [InlineData(AiFinishReason.Stop, "stop")]
    [InlineData(AiFinishReason.Length, "length")]
    [InlineData(AiFinishReason.ToolCalls, "tool_calls")]
    [InlineData(AiFinishReason.Blocked, "content_filter")]
    public void The_extensions_bridge_keeps_the_finish_word_both_ways(AiFinishReason finish, string native)
    {
        var bridged = ChatResponseMapper.FromAiChatResponse(new AiChatResponse { Text = "x", Finish = finish, NativeFinish = native });
        var back = ChatResponseMapper.ToAiChatResponse(bridged);

        back.Finish.Should().Be(finish);
    }

    [Fact]
    public void A_refusal_crosses_the_extensions_bridge_as_its_native_string()
    {
        var bridged = ChatResponseMapper.FromAiChatResponse(new AiChatResponse { Text = "", Finish = AiFinishReason.Refused, NativeFinish = "refusal" });

        bridged.FinishReason.Should().Be(new ChatFinishReason("refusal"));
        var back = ChatResponseMapper.ToAiChatResponse(bridged);
        back.Finish.Should().Be(AiFinishReason.Refused);
        back.NativeFinish.Should().Be("refusal");
    }

    [Fact]
    public void The_provider_string_survives_the_bridge_beside_the_shared_word()
    {
        var bridged = ChatResponseMapper.FromAiChatResponse(new AiChatResponse { Text = "x", Finish = AiFinishReason.Stop, NativeFinish = "end_turn" });

        ChatResponseMapper.ToAiChatResponse(bridged).NativeFinish.Should().Be("end_turn");
    }
}
