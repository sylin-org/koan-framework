using Koan.AI.Adapters;
using Koan.AI.Contracts.Models;

namespace Koan.Tests.AI.Unit.Specs.Adapters;

/// <summary>Ai§5 T8: a conversation as one labelled prompt, for a transport that takes text rather than messages.</summary>
[Trait("Category", "Unit")]
public sealed class AiTranscriptSpec
{
    [Fact]
    public void Each_turn_is_a_role_block_even_a_lone_user_turn()
        => AiTranscript.Render([new AiMessage("user", "Hello.")]).Should().Be("[user]\nHello.");

    [Fact]
    public void Turns_keep_their_order_and_roles_lowercase()
    {
        var prompt = AiTranscript.Render(
        [
            new AiMessage("User", "Which items are ready?"),
            new AiMessage("Assistant", "Lettuce."),
            new AiMessage("user", "And tomatoes?")
        ]);

        prompt.Should().Be("[user]\nWhich items are ready?\n\n[assistant]\nLettuce.\n\n[user]\nAnd tomatoes?");
    }

    [Fact]
    public void A_tool_result_is_labelled_with_its_tool_and_an_earlier_call_reads_as_called()
    {
        var call = new AiToolCall { Id = "call_1", Name = "produce_collection", ArgumentsJson = """{"ready":true}""" };
        var prompt = AiTranscript.Render(
        [
            new AiMessage("assistant", "") { Parts = [new AiMessagePart { Type = "tool-call", Data = call }] },
            new AiMessage("tool", """[{"name":"Crisp Lettuce"}]""") { Name = "produce_collection", ToolCallId = "call_1" },
            new AiMessage("tool", "42") { ToolCallId = "call_2" }
        ]);

        prompt.Should().Contain("[assistant]\n[called tool produce_collection with {\"ready\":true}]");
        prompt.Should().Contain("[tool:produce_collection]\n[{\"name\":\"Crisp Lettuce\"}]");
        prompt.Should().Contain("[tool:call_2]\n42");
    }

    [Fact]
    public void A_call_without_arguments_reads_as_an_empty_object()
    {
        var message = new AiMessage("assistant", "")
        {
            Parts = [new AiMessagePart { Type = "tool-call", Data = new AiToolCall { Id = "c", Name = "list", ArgumentsJson = "" } }]
        };

        AiTranscript.Text(message).Should().Be("[called tool list with {}]");
    }

    [Fact]
    public void Text_parts_win_over_content_and_empty_turns_are_left_out()
    {
        var prompt = AiTranscript.Render(
        [
            new AiMessage("user", "ignored content") { Parts = [new AiMessagePart { Type = "text", Text = "From the part." }] },
            new AiMessage("assistant", "   ")
        ]);

        prompt.Should().Be("[user]\nFrom the part.");
    }

    [Fact]
    public void Attachments_are_listed_last()
    {
        var prompt = AiTranscript.Render([new AiMessage("user", "Review both.")], ["@contract.pdf", "", "@signature.png"]);

        prompt.Should().Be("[user]\nReview both.\n\n[attachments]\n- @contract.pdf\n- @signature.png");
    }

    [Fact]
    public void System_text_is_read_apart_for_a_transport_with_its_own_system_channel()
    {
        AiMessage[] messages =
        [
            new AiMessage("system", "Be strict."),
            new AiMessage("user", "Go."),
            new AiMessage("SYSTEM", "Be brief.")
        ];

        AiTranscript.System(messages).Should().Be("Be strict.\n\nBe brief.");
        AiTranscript.System([new AiMessage("user", "Go.")]).Should().BeNull();
        messages.Count(AiTranscript.IsSystem).Should().Be(2);
    }
}
