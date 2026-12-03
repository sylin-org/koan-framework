using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Koan.Core.Failures;
using Koan.Core;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Ai§3 Stream parity on the Claude CLI: a recorded <c>--output-format stream-json --include-partial-messages</c>
/// transcript replayed through the scripted runner. Deltas arrive in order, the final chunk carries the finish, the
/// result's usage (cache tokens counted in) and its model, a cancelled stream throws, and a failure after the first
/// delta fails the stream while what was yielded stands.
/// </summary>
public sealed class ClaudeCliStreamSpec : IDisposable
{
    private const string Key = "sk-ant-cli-stream-spec-key";
    private const string Model = "claude-sonnet-4-5-20250929";

    // Recorded from claude 2.x, ids and timings trimmed.
    private static readonly string[] Recorded =
    [
        """{"type":"system","subtype":"init","cwd":"/sandbox","session_id":"s-1","tools":[],"mcp_servers":[],"model":"claude-sonnet-4-5-20250929","permissionMode":"default","apiKeySource":"none","output_style":"default","uuid":"u-0"}""",
        """{"type":"stream_event","event":{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-4-5-20250929","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":3,"cache_creation_input_tokens":100,"cache_read_input_tokens":20,"output_tokens":1}}},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-1"}""",
        """{"type":"stream_event","event":{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-2"}""",
        """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-3"}""",
        """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"lo."}},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-4"}""",
        """{"type":"assistant","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-4-5-20250929","content":[{"type":"text","text":"Hello."}],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":3,"output_tokens":1}},"parent_tool_use_id":null,"session_id":"s-1","uuid":"u-5"}""",
        """{"type":"stream_event","event":{"type":"content_block_stop","index":0},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-6"}""",
        """{"type":"stream_event","event":{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":4}},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-7"}""",
        """{"type":"stream_event","event":{"type":"message_stop"},"session_id":"s-1","parent_tool_use_id":null,"uuid":"u-8"}""",
        """{"type":"result","subtype":"success","is_error":false,"duration_ms":1210,"duration_api_ms":1150,"num_turns":1,"result":"Hello.","session_id":"s-1","total_cost_usd":0.0012,"usage":{"input_tokens":3,"cache_creation_input_tokens":100,"cache_read_input_tokens":20,"output_tokens":4},"modelUsage":{"claude-sonnet-4-5-20250929":{"inputTokens":3,"outputTokens":4,"cacheReadInputTokens":20,"cacheCreationInputTokens":100,"costUSD":0.0012}},"permission_denials":[],"uuid":"u-9"}"""
    ];

    private readonly ClaudeExecutable _claude = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _claude.Dispose();

    [Fact]
    public async Task Deltas_arrive_in_order_and_the_final_chunk_carries_finish_usage_and_model()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, Lines(Recorded)));

        var chunks = await Collect(Adapter(runner).Stream(Request(), Ct));

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText).Should().Equal("Hel", "lo.");
        var last = chunks[^1];
        last.DeltaText.Should().BeNullOrEmpty();
        last.Finish.Should().Be(AiFinishReason.Stop);
        last.TokensIn.Should().Be(123, "the uncached, cache-written and cache-read input all count");
        last.TokensOut.Should().Be(4);
        last.Model.Should().Be(Model);
        last.AdapterId.Should().Be("anthropic-cli");
        last.ToolCalls.Should().BeNull();
        chunks.Count(static c => c.Finish is not null).Should().Be(1);

        var started = runner.Requests.Should().ContainSingle().Subject;
        started.Arguments.Should().ContainInOrder("--output-format", "stream-json", "--verbose", "--include-partial-messages");
        started.StandardInput.Should().Be("[user]\nSay hello.");
    }

    [Fact]
    public async Task A_whole_answer_is_the_same_run_read_to_its_end()
    {
        var response = await Adapter(new ScriptedCliRunner(new CliScript(0, Lines(Recorded)))).Chat(Request(), Ct);

        response.Text.Should().Be("Hello.");
        response.TokensIn.Should().Be(123);
        response.TokensOut.Should().Be(4);
        response.Model.Should().Be(Model);
    }

    [Fact]
    public async Task A_cancelled_stream_throws()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var adapter = Adapter(new ScriptedCliRunner(new CliScript(0, Lines(Recorded))));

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
    public async Task An_error_event_after_a_delta_fails_with_its_meaning_and_the_delta_stands()
    {
        var script = Lines(
            Recorded[0], Recorded[1], Recorded[2], Recorded[3],
            """{"type":"stream_event","event":{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}},"session_id":"s-1"}""");

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(1, script)));

        yielded.Should().Equal("Hel");
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.NodeId.Should().Be("ai:anthropic-cli");
    }

    [Fact]
    public async Task An_error_result_after_a_delta_fails_the_stream()
    {
        var script = Lines(
            Recorded[0], Recorded[1], Recorded[3],
            """{"type":"result","subtype":"error_max_turns","is_error":true,"result":"Reached maximum number of turns","session_id":"s-1"}""");

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        yielded.Should().Equal("Hel");
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
    }

    [Fact]
    public async Task A_process_that_exits_non_zero_after_a_delta_fails_the_stream_with_its_stderr()
    {
        var script = Lines(Recorded[0], Recorded[1], Recorded[3]);

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(2, script, "claude: session ended unexpectedly")));

        yielded.Should().Equal("Hel");
        failure.NativeCode.Should().Be("2");
        failure.Message.Should().Contain("session ended unexpectedly");
    }

    [Fact]
    public async Task A_clean_exit_without_a_result_is_an_empty_answer()
    {
        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, Lines(Recorded[0], Recorded[1]))));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    /// <summary>
    /// A child's stderr is the vendor's text: it carries the key the child was given and can be any length. The
    /// failure holds it redacted and bounded, and the adapter writes nothing to a log.
    /// </summary>
    [Fact]
    public async Task A_childs_stderr_is_redacted_and_bounded_and_nothing_is_logged()
    {
        var stderr = $"fatal: request rejected for key {Key}\n" + new string('x', 20_000) + $"\nretry with {Key}";
        var runner = new ScriptedCliRunner(new CliScript(1, "", stderr));

        var (_, failure) = await Fail(runner);

        failure.Message.Should().NotContain(Key);
        failure.Message.Should().Contain("[redacted]");
        failure.Message.Length.Should().BeLessThanOrEqualTo(Redactor.CaptureLimit + 256);
        failure.ToString().Should().NotContain(Key);
        runner.Requests.Single().EnvironmentVariables.Should().ContainKey("ANTHROPIC_API_KEY", "the child is given the key it then echoes");
    }

    private AnthropicCliAdapter Adapter(ICliProcessRunner runner)
        => new(new AnthropicCliOptions { Executable = _claude.Path }, Key, runner);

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

    private static AiChatRequest Request() => new() { Messages = [new AiMessage("user", "Say hello.")] };

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private static async Task<List<AiChatChunk>> Collect(IAsyncEnumerable<AiChatChunk> stream)
    {
        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        return chunks;
    }
}
