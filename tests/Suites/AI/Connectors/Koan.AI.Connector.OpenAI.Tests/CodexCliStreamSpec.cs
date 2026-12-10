using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Koan.Core.Failures;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// Ai§3 Stream parity on the Codex CLI: <c>codex exec --json</c> lines, in codex's own event names, replayed through
/// the scripted runner. Text arrives in order, the final chunk carries the finish and the turn's usage, a cancelled
/// stream throws, a failed turn after the first piece fails the stream while what was yielded stands, and an
/// <c>error</c> line codex recovers from fails nothing.
/// </summary>
public sealed class CodexCliStreamSpec : IDisposable
{
    private const string Model = "gpt-5-codex";

    private const string Started = """{"type":"thread.started","thread_id":"t-1"}""";
    private const string Turn = """{"type":"turn.started"}""";
    private const string First = """{"type":"item.delta","delta":"Hel"}""";
    private const string Second = """{"type":"agent_message_delta","delta":{"text":"lo."}}""";
    private const string Whole = """{"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"Hello."}}""";
    private const string Completed = """{"type":"turn.completed","usage":{"input_tokens":11,"cached_input_tokens":4,"output_tokens":7}}""";

    private readonly CliPlaceholder _codex = new("codex");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _codex.Dispose();

    [Fact]
    public async Task Pieces_arrive_in_order_and_the_final_chunk_carries_finish_usage_and_model()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, Lines(Started, Turn, First, Second, Whole, Completed)));

        var chunks = await Collect(Adapter(runner).Stream(Request(), Ct));

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText).Should().Equal("Hel", "lo.");
        var last = chunks[^1];
        last.DeltaText.Should().BeNullOrEmpty();
        last.Finish.Should().Be(AiFinishReason.Stop);
        last.TokensIn.Should().Be(11);
        last.TokensOut.Should().Be(7);
        last.Model.Should().Be(Model);
        last.AdapterId.Should().Be("openai-cli");
        last.ToolCalls.Should().BeNull();
        chunks.Count(static c => c.Finish is not null).Should().Be(1);

        var started = runner.Requests.Should().ContainSingle().Subject;
        started.Arguments.Should().ContainInOrder("exec", "-", "--sandbox", "read-only");
        started.Arguments.Should().ContainInOrder("--json", "-m", Model);
        started.StandardInput.Should().Be("[user]\nSay hello.");
    }

    [Fact]
    public async Task A_whole_answer_is_the_same_run_read_to_its_end_and_messages_join_with_a_newline()
    {
        var script = Lines(
            Started,
            """{"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"Hello."}}""",
            """{"type":"item.completed","item":{"id":"item_1","type":"agent_message","content":[{"type":"text","text":"Good"},{"type":"text","text":"bye."}]}}""",
            Completed);

        var response = await Adapter(new ScriptedCliRunner(new CliScript(0, script))).Chat(Request(), Ct);

        response.Text.Should().Be("Hello.\nGoodbye.");
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.TokensIn.Should().Be(11);
        response.TokensOut.Should().Be(7);
        response.AdapterId.Should().Be("openai-cli");
    }

    [Fact]
    public async Task A_cancelled_stream_throws()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var adapter = Adapter(new ScriptedCliRunner(new CliScript(0, Lines(Started, First, Second, Whole, Completed))));

        var act = async () =>
        {
            await foreach (var _ in adapter.Stream(Request(), cts.Token))
            {
                await cts.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_failed_turn_after_a_piece_fails_the_stream_and_the_piece_stands()
    {
        var script = Lines(Started, First, """{"type":"turn.failed","error":{"message":"The model is overloaded."}}""");

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(1, script)));

        yielded.Should().Equal("Hel");
        failure.Message.Should().Contain("The model is overloaded.");
        failure.NodeId.Should().Be("ai:openai-cli");
    }

    [Fact]
    public async Task An_error_line_codex_recovers_from_fails_nothing()
    {
        var script = Lines(Started, """{"type":"error","message":"Reconnecting... 1/5"}""", Whole, Completed);

        var response = await Adapter(new ScriptedCliRunner(new CliScript(0, script))).Chat(Request(), Ct);

        response.Text.Should().Be("Hello.");
    }

    [Fact]
    public async Task A_fatal_error_event_after_a_piece_fails_even_if_the_process_would_complete()
    {
        var script = Lines(Started, First, """{"type":"error","message":"stream disconnected before completion"}""", Second, Whole, Completed);

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        yielded.Should().Equal("Hel");
        failure.Message.Should().Contain("stream disconnected before completion");
    }

    [Fact]
    public async Task A_process_that_exits_non_zero_fails_with_its_exit_code_and_stderr()
    {
        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(2, Lines(Started), "codex: not signed in")));

        failure.NativeCode.Should().Be("2");
        failure.Message.Should().Contain("not signed in");
    }

    [Fact]
    public async Task A_reconnect_requires_a_completed_turn()
    {
        var script = Lines(Started, Whole, """{"type":"error","message":"Reconnecting... 1/5"}""");

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        yielded.Should().Equal("Hello.");
        failure.Message.Should().Contain("Reconnecting");
    }

    [Fact]
    public async Task A_generated_image_cannot_mask_a_failed_process()
    {
        var runner = new ScriptedCliRunner(request =>
        {
            File.WriteAllBytes(Path.Combine(request.WorkingDirectory, "poster.png"), [0x89, 0x50, 0x4e, 0x47]);
            return new CliScript(7, Lines(Started, Whole, Completed));
        });
        var act = () => Adapter(runner).Imagine(new ImagineRequest { Prompt = "A poster" }, Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NativeCode.Should().Be("7");
    }

    [Fact]
    public async Task A_clean_exit_without_an_answer_is_an_empty_answer()
    {
        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, Lines(Started, Turn, Completed))));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task A_line_that_is_not_json_fails_the_stream()
    {
        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, Lines(Started, "warming up", Whole))));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task The_tool_envelope_is_read_whole_into_complete_calls_on_the_final_chunk()
    {
        var envelope = """{"tool_calls":[{"name":"lookup_weather","arguments_json":"{\"city\":\"Seattle\"}"}],"text":""}""";
        var runner = new ScriptedCliRunner(request => new CliScript(0, Lines(
            Started,
            """{"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":""" + System.Text.Json.JsonSerializer.Serialize(envelope) + "}}",
            Completed)));
        var request = Request() with
        {
            Tools = [new AiToolDefinition("lookup_weather", "Look up weather", """{"type":"object","properties":{"city":{"type":"string"}}}""")]
        };

        var chunks = await Collect(Adapter(runner).Stream(request, Ct));

        chunks.Should().NotContain(static c => c.DeltaText != null && c.DeltaText.Contains("tool_calls"), "an envelope is never streamed as raw JSON");
        var last = chunks[^1];
        last.Finish.Should().Be(AiFinishReason.ToolCalls);
        var call = last.ToolCalls.Should().ContainSingle().Subject;
        call.Name.Should().Be("lookup_weather");
        call.ArgumentsJson.Should().Be("""{"city":"Seattle"}""");
        runner.Requests.Single().Arguments.Should().Contain("--output-schema");
        runner.Requests.Single().StandardInput.Should().Contain("lookup_weather").And.EndWith("[user]\nSay hello.");
    }

    [Fact]
    public void Codex_streams_and_takes_a_schema()
        => Adapter(new ScriptedCliRunner(new CliScript(0, ""))).Should().BeAssignableTo<IChatStream>().And.BeAssignableTo<INativeSchema>();

    private OpenAiCliAdapter Adapter(ICliProcessRunner runner)
        => new(new OpenAiCliOptions { Executable = _codex.Path, AllowImagine = true }, processRunner: runner);

    private async Task<(List<string> Yielded, AdapterFailureException Failure)> Fail(ICliProcessRunner runner)
    {
        var yielded = new List<string>();
        var adapter = Adapter(runner);
        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(Request(), Ct))
            {
                if (!string.IsNullOrEmpty(chunk.DeltaText)) yielded.Add(chunk.DeltaText);
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        return (yielded, failure);
    }

    private static AiChatRequest Request() => new() { Model = Model, Messages = [new AiMessage("user", "Say hello.")] };

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private static async Task<List<AiChatChunk>> Collect(IAsyncEnumerable<AiChatChunk> stream)
    {
        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        return chunks;
    }
}
