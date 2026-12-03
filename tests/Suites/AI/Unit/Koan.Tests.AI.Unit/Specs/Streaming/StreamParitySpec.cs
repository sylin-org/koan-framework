using Koan.AI.Contracts.Models;
using Koan.AI.Pipeline;
using Koan.AI.Streaming;
using Koan.Core.Failures;

namespace Koan.Tests.AI.Unit.Specs.Streaming;

/// <summary>
/// Ai§5 T1 and T2, Ai§3 Stream parity and Cancellation: the reader frames server-sent events and JSON lines and owns
/// the loop, a malformed event fails rather than skips, and the assembler ends a stream with one chunk that carries
/// complete tool calls, the finish reason and usage, which cross the Extensions.AI bridge intact.
/// </summary>
public sealed class StreamParitySpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Server_sent_events_join_data_lines_keep_event_names_skip_comments_and_stop_at_done()
    {
        var events = await Read(AiStreamFraming.ServerSentEvents,
            ": keep-alive",
            "event: message_delta",
            "data: {\"a\":",
            "data: 1}",
            "id: 7",
            "",
            "data: {\"b\":2}",
            "",
            "data: [DONE]",
            "",
            "data: {\"never\":true}",
            "");

        events.Should().Equal(new AiStreamEvent("message_delta", "{\"a\":\n1}"), new AiStreamEvent(null, "{\"b\":2}"));
    }

    [Fact]
    public async Task An_event_at_the_end_of_the_body_without_a_blank_line_is_still_read()
        => (await Read(AiStreamFraming.ServerSentEvents, "data: {\"last\":true}"))
            .Should().ContainSingle().Which.Data.Should().Be("{\"last\":true}");

    [Fact]
    public async Task Json_lines_are_one_event_each_and_blank_lines_are_skipped()
        => (await Read(AiStreamFraming.JsonLines, "{\"a\":1}", "", "  {\"b\":2}  "))
            .Select(item => item.Data).Should().Equal("{\"a\":1}", "{\"b\":2}");

    [Fact]
    public async Task A_cancelled_read_throws_rather_than_ending_quietly()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = async () =>
        {
            await foreach (var _ in AiStreamReader.Read(new StringReader("data: {}\n\n"), AiStreamFraming.ServerSentEvents, cts.Token))
            {
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void An_event_that_is_not_the_expected_json_is_an_invalid_response_naming_the_node()
    {
        var act = () => new AiStreamEvent(null, "{not-json").Read<Dictionary<string, int>>("spec", new System.Text.Json.JsonSerializerOptions());

        var failure = act.Should().Throw<AdapterFailureException>().Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.NodeId.Should().Be("ai:spec");
        failure.RetrySafe.Should().BeFalse();
    }

    [Fact]
    public void Cumulative_usage_becomes_increments_that_add_up_to_the_final_count()
    {
        var assembler = new AiStreamAssembler("spec", UsageShape.Cumulative);

        assembler.Usage(10, 2);
        var first = assembler.Text("a");
        assembler.Usage(null, 5);
        var second = assembler.Text("b");
        assembler.Usage(null, 9);
        var final = assembler.Final();

        first!.TokensOutInc.Should().Be(2);
        second!.TokensOutInc.Should().Be(3);
        final.TokensOutInc.Should().Be(4);
        final.TokensIn.Should().Be(10, "a report that leaves a count out keeps what is known");
        final.TokensOut.Should().Be(9);
    }

    [Fact]
    public void Incremental_usage_is_summed()
    {
        var assembler = new AiStreamAssembler("spec", UsageShape.Incremental);

        assembler.Usage(4, 1);
        assembler.Usage(null, 2);

        assembler.Final().TokensOut.Should().Be(3);
    }

    [Fact]
    public void Calls_arrive_complete_in_their_index_order_and_a_stream_with_calls_finishes_tool_calls()
    {
        var assembler = new AiStreamAssembler("spec", UsageShape.Cumulative);

        assembler.ToolCallDelta(1, "c2", "second", "{}");
        assembler.ToolCallDelta(0, "c1", "first", "{\"q\":");
        assembler.ToolCallDelta(0, null, null, "1}");
        var final = assembler.Final();

        final.ToolCalls!.Select(call => (call.Id, call.Name, call.ArgumentsJson))
            .Should().Equal(("c1", "first", "{\"q\":1}"), ("c2", "second", "{}"));
        final.Finish.Should().Be(AiFinishReason.ToolCalls);
    }

    [Fact]
    public void A_text_chunk_has_no_tail_and_an_empty_delta_is_no_chunk()
    {
        var assembler = new AiStreamAssembler("spec", UsageShape.Cumulative);

        assembler.Text("").Should().BeNull();
        var text = assembler.Text("hi", "model-1")!;

        text.ToolCalls.Should().BeNull();
        text.Finish.Should().BeNull();
        text.Model.Should().Be("model-1");
        assembler.Final().Model.Should().Be("model-1", "the model the provider named is kept");
    }

    [Fact]
    public async Task A_provider_that_answers_only_whole_is_streamed_as_its_text_and_then_the_final_chunk()
    {
        var whole = new AiChatResponse
        {
            Text = "answer",
            AdapterId = "spec",
            Model = "m",
            Finish = AiFinishReason.ToolCalls,
            NativeFinish = "tool_use",
            ToolCalls = [new AiToolCall { Id = "c1", Name = "lookup", ArgumentsJson = "{}" }],
            TokensIn = 3,
            TokensOut = 4
        };

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in AiStreamAssembler.Single(whole, Ct))
        {
            chunks.Add(chunk);
        }

        chunks.Should().HaveCount(2);
        chunks[0].DeltaText.Should().Be("answer");
        chunks[1].ToolCalls.Should().ContainSingle().Which.Name.Should().Be("lookup");
        chunks[1].Finish.Should().Be(AiFinishReason.ToolCalls);
        chunks[1].NativeFinish.Should().Be("tool_use");
        (chunks[1].TokensIn, chunks[1].TokensOut).Should().Be((3, 4));
        chunks.Sum(chunk => chunk.TokensOutInc ?? 0).Should().Be(4);
    }

    [Fact]
    public void The_final_chunk_crosses_the_extensions_bridge_with_its_tail()
    {
        var final = new AiChatChunk
        {
            Index = 3,
            AdapterId = "spec",
            ToolCalls = [new AiToolCall { Id = "c1", Name = "lookup", ArgumentsJson = "{\"q\":1}" }],
            Finish = AiFinishReason.ToolCalls,
            NativeFinish = "tool_calls",
            TokensIn = 7,
            TokensOut = 5,
            TokensOutInc = 2
        };

        var back = ChatResponseMapper.ToAiChatChunk(ChatResponseMapper.FromAiChatChunk(final), 3);

        back.Should().BeEquivalentTo(final);
    }

    private static async Task<List<AiStreamEvent>> Read(AiStreamFraming framing, params string[] lines)
    {
        var events = new List<AiStreamEvent>();
        await foreach (var item in AiStreamReader.Read(new StringReader(string.Join("\n", lines)), framing, Ct))
        {
            events.Add(item);
        }

        return events;
    }
}
