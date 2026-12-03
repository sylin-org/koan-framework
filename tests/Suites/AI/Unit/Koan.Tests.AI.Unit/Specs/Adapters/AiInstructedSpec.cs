using System.Text.Json;
using Koan.AI.Adapters;
using Koan.AI.Contracts.Models;

namespace Koan.Tests.AI.Unit.Specs.Adapters;

/// <summary>Ai§5 T9: the instructed tool envelope and its one parser, the schema instruction, and JSON read out of text.</summary>
[Trait("Category", "Unit")]
public sealed class AiInstructedSpec
{
    [Fact]
    public void The_arguments_json_envelope_reads_its_calls_and_text()
    {
        const string answer = """{"tool_calls":[{"name":"produce_collection","arguments_json":"{\"ready\":true}"},{"name":"weather","arguments_json":""}],"text":""}""";

        AiInstructed.TryReadToolCalls(answer, out var text, out var calls).Should().BeTrue();

        text.Should().BeEmpty();
        calls.Should().HaveCount(2);
        calls![0].Should().BeEquivalentTo(new AiToolCall { Id = "call_1", Name = "produce_collection", ArgumentsJson = """{"ready":true}""" });
        calls[1].ArgumentsJson.Should().Be("{}");
        calls[1].Id.Should().Be("call_2");
    }

    [Fact]
    public void The_arguments_object_envelope_keeps_a_given_id()
    {
        const string answer = """{"tool_calls":[{"id":"toolu_9","name":"weather","arguments":{"city":"Seattle"}}]}""";

        AiInstructed.TryReadToolCalls(answer, out _, out var calls).Should().BeTrue();

        calls.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new AiToolCall { Id = "toolu_9", Name = "weather", ArgumentsJson = """{"city":"Seattle"}""" });
    }

    [Fact]
    public void A_fenced_envelope_after_prose_is_read()
    {
        const string answer = "Sure, calling it now:\n```json\n{\"tool_calls\":[{\"name\":\"list\",\"arguments\":{}}],\"text\":\"\"}\n```";

        AiInstructed.TryReadToolCalls(answer, out _, out var calls).Should().BeTrue();

        calls.Should().ContainSingle(call => call.Name == "list" && call.ArgumentsJson == "{}");
    }

    [Fact]
    public void An_envelope_with_no_calls_answers_with_its_text()
    {
        AiInstructed.TryReadToolCalls("""{"tool_calls":[],"text":"Lettuce is ready."}""", out var text, out var calls).Should().BeTrue();

        text.Should().Be("Lettuce is ready.");
        calls.Should().BeNull();
    }

    [Theory]
    [InlineData("Lettuce is ready.")]
    [InlineData("""{"verdict":"ok"}""")]
    [InlineData("{not json")]
    [InlineData("")]
    public void An_answer_that_is_not_an_envelope_is_left_as_text(string answer)
    {
        AiInstructed.TryReadToolCalls(answer, out var text, out var calls).Should().BeFalse();

        text.Should().Be(answer);
        calls.Should().BeNull();
    }

    [Fact]
    public void Calls_without_a_name_are_skipped()
    {
        AiInstructed.TryReadToolCalls("""{"tool_calls":[{"arguments":{}},{"name":" "},{"name":"ok"}]}""", out _, out var calls)
            .Should().BeTrue();

        calls.Should().ContainSingle(call => call.Name == "ok" && call.Id == "call_1");
    }

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("Here it is: {\"a\":{\"b\":2}} — done.", "{\"a\":{\"b\":2}}")]
    [InlineData("[1,2]", "[1,2]")]
    [InlineData("no json here", "no json here")]
    [InlineData("  ", "")]
    public void Json_is_read_out_of_a_text_answer(string answer, string expected)
        => AiInstructed.Json(answer).Should().Be(expected);

    [Fact]
    public void The_catalog_lists_each_tool_and_appends_the_envelope_schema_only_when_asked()
    {
        AiToolDefinition[] tools =
        [
            new("produce_collection", "List harvest produce", """{"type":"object"}"""),
            new("ping", "", "")
        ];

        var plain = AiInstructed.ToolCatalog(tools);
        plain.Should().Contain("- produce_collection: List harvest produce | parameters: {\"type\":\"object\"}");
        plain.Should().Contain("- ping");
        plain.Should().NotContain("arguments_json");

        AiInstructed.ToolCatalog(tools, withSchema: true).Should().Contain(AiInstructed.ToolEnvelopeSchema);
    }

    [Fact]
    public void The_envelope_schema_parses_and_requires_both_members()
    {
        using var schema = JsonDocument.Parse(AiInstructed.ToolEnvelopeSchema);

        schema.RootElement.GetProperty("required").EnumerateArray().Select(static e => e.GetString())
            .Should().BeEquivalentTo(["tool_calls", "text"]);
    }

    [Fact]
    public void The_schema_instruction_carries_the_name_and_the_schema()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"verdict":{"type":"string"}}}""");

        var instruction = AiInstructed.Schema(schema.RootElement, "Verdict");

        instruction.Should().StartWith("[output_schema]\nSchema name: Verdict\n");
        instruction.Should().EndWith(schema.RootElement.GetRawText());
        AiInstructed.Schema(schema.RootElement).Should().NotContain("Schema name");
    }
}
