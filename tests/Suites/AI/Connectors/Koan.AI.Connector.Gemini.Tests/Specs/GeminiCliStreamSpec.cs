using System.Text.Json;
using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Ai§3 Stream parity on the Gemini CLI: <c>--output-format stream-json</c> lines, in gemini's own event names,
/// replayed through the scripted runner. Text arrives in order, the final chunk carries the finish, the result's usage
/// and the model, a cancelled stream throws, and a result that reports an error after the first piece fails the stream
/// while what was yielded stands. Gemini takes no schema flag: a schema and the tool envelope are instructions in the
/// prompt, and the answer is read out of its fences.
/// </summary>
public sealed class GeminiCliStreamSpec : IDisposable
{
    private const string Key = "gemini-cli-stream-spec-key";
    private const string Model = "gemini-2.5-pro";

    private const string Init = """{"type":"init","timestamp":"2026-01-01T00:00:00Z","session_id":"s-1","model":"gemini-2.5-pro"}""";
    private const string Asked = """{"type":"message","role":"user","content":"[user]\nSay hello."}""";
    private const string First = """{"type":"message","role":"assistant","content":"Hel","delta":true}""";
    private const string Second = """{"type":"message","role":"assistant","content":"lo.","delta":true}""";
    private const string Result = """{"type":"result","status":"success","stats":{"total_tokens":18,"input_tokens":11,"output_tokens":7,"duration_ms":900,"tool_calls":0}}""";

    private readonly CliPlaceholder _gemini = new("gemini");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _gemini.Dispose();

    [Fact]
    public async Task Pieces_arrive_in_order_and_the_final_chunk_carries_finish_usage_and_model()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, Lines(Init, Asked, First, Second, Result)));

        var chunks = await Collect(Adapter(runner).Stream(Request(), Ct));

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText).Should().Equal("Hel", "lo.");
        var last = chunks[^1];
        last.DeltaText.Should().BeNullOrEmpty();
        last.Finish.Should().Be(AiFinishReason.Stop);
        last.TokensIn.Should().Be(11);
        last.TokensOut.Should().Be(7);
        last.Model.Should().Be(Model);
        last.AdapterId.Should().Be("gemini-cli");
        last.ToolCalls.Should().BeNull();
        chunks.Count(static c => c.Finish is not null).Should().Be(1);

        var started = runner.Requests.Should().ContainSingle().Subject;
        started.Arguments.Should().Equal("-p", "", "--output-format", "stream-json", "-m", Model);
        started.StandardInput.Should().Be("[user]\nSay hello.");
        started.EnvironmentVariables.Should().ContainKey("GEMINI_API_KEY");
    }

    [Fact]
    public async Task A_whole_answer_is_the_same_run_read_to_its_end()
    {
        // Without the delta flag a message carries the text so far.
        var script = Lines(
            Init,
            """{"type":"message","role":"assistant","content":"Hel"}""",
            """{"type":"message","role":"assistant","content":"Hello."}""",
            Result);

        var response = await Adapter(new ScriptedCliRunner(new CliScript(0, script))).Chat(Request(), Ct);

        response.Text.Should().Be("Hello.");
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.TokensIn.Should().Be(11);
        response.TokensOut.Should().Be(7);
        response.Model.Should().Be(Model);
    }

    [Fact]
    public async Task A_cancelled_stream_throws()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var adapter = Adapter(new ScriptedCliRunner(new CliScript(0, Lines(Init, First, Second, Result))));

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
    public async Task An_error_result_after_a_piece_fails_the_stream_and_the_piece_stands()
    {
        var script = Lines(Init, First,
            """{"type":"result","status":"error","error":{"type":"FatalTurnLimitedError","message":"Reached max session turns."}}""");

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        yielded.Should().Equal("Hel");
        failure.NativeCode.Should().Be("FatalTurnLimitedError");
        failure.Message.Should().Contain("Reached max session turns.");
        failure.NodeId.Should().Be("ai:gemini-cli");
    }

    [Fact]
    public async Task An_error_line_gemini_recovers_from_fails_nothing_and_is_what_a_failed_run_says()
    {
        const string notice = """{"type":"error","severity":"warning","message":"Loop detected, stopping execution"}""";

        var response = await Adapter(new ScriptedCliRunner(new CliScript(0, Lines(Init, notice, First, Second, Result)))).Chat(Request(), Ct);
        response.Text.Should().Be("Hello.");

        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(1, Lines(Init, notice), "gemini: exiting")));
        failure.Message.Should().Contain("Loop detected");
    }

    [Fact]
    public async Task A_fatal_error_event_after_a_piece_fails_even_if_the_process_would_complete()
    {
        var error = $$$"""{"type":"error","severity":"error","error":{"type":"{{{Key}}}","message":"Credential refused: {{{Key}}}"}}""";
        var script = Lines(Init, First, error, Second, Result);

        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        yielded.Should().Equal("Hel");
        failure.Message.Should().Contain("Credential refused").And.NotContain(Key);
        failure.NativeCode.Should().NotBe(Key);
    }

    [Fact]
    public async Task A_generated_image_cannot_mask_a_failed_process()
    {
        var runner = new ScriptedCliRunner(request =>
        {
            File.WriteAllBytes(Path.Combine(request.WorkingDirectory, "poster.png"), [0x89, 0x50, 0x4e, 0x47]);
            return new CliScript(7, "");
        });
        var act = () => Adapter(runner).Imagine(new ImagineRequest { Prompt = "A poster" }, Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NativeCode.Should().Be("7");
    }

    [Fact]
    public async Task A_process_that_exits_non_zero_fails_with_its_exit_code_and_redacted_stderr()
    {
        var (yielded, failure) = await Fail(new ScriptedCliRunner(new CliScript(41, Lines(Init, First), $"gemini: key {Key} was refused")));

        yielded.Should().Equal("Hel");
        failure.NativeCode.Should().Be("41");
        failure.Message.Should().Contain("was refused").And.NotContain(Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_clean_exit_without_an_answer_is_an_empty_answer(bool completed)
    {
        var script = completed ? Lines(Init, Asked, Result) : Lines(Init, Asked);
        var (_, failure) = await Fail(new ScriptedCliRunner(new CliScript(0, script)));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task A_schema_is_an_instruction_and_the_answer_is_read_out_of_its_fences()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, Lines(
            Init,
            """{"type":"message","role":"assistant","content":"```json\n{\"summary\":","delta":true}""",
            """{"type":"message","role":"assistant","content":"\"fine\"}\n```","delta":true}""",
            Result)));
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}""");
        var request = Request() with { Options = new AiPromptOptions { ResponseSchema = schema.RootElement.Clone(), ResponseSchemaName = "reply" } };

        var chunks = await Collect(Adapter(runner).Stream(request, Ct));

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText)
            .Should().Equal(["""{"summary":"fine"}"""], "a structured answer is read whole, never streamed as raw pieces");
        var started = runner.Requests.Single();
        started.Arguments.Should().NotContain("--json-schema");
        started.StandardInput.Should().StartWith("[output_schema]").And.Contain("Schema name: reply").And.EndWith("[user]\nSay hello.");
    }

    [Fact]
    public async Task The_tool_envelope_is_an_instruction_and_is_read_into_complete_calls_on_the_final_chunk()
    {
        var envelope = """{"tool_calls":[{"name":"lookup_weather","arguments_json":"{\"city\":\"Seattle\"}"}],"text":""}""";
        var runner = new ScriptedCliRunner(new CliScript(0, Lines(
            Init,
            """{"type":"message","role":"assistant","delta":true,"content":""" + JsonSerializer.Serialize("Here you go:\n" + envelope) + "}",
            Result)));
        var request = Request() with
        {
            Tools = [new AiToolDefinition("lookup_weather", "Look up weather", """{"type":"object","properties":{"city":{"type":"string"}}}""")]
        };

        var response = await Adapter(runner).Chat(request, Ct);

        response.Finish.Should().Be(AiFinishReason.ToolCalls);
        var call = response.ToolCalls.Should().ContainSingle().Subject;
        call.Name.Should().Be("lookup_weather");
        call.ArgumentsJson.Should().Be("""{"city":"Seattle"}""");
        runner.Requests.Single().StandardInput.Should().Contain("lookup_weather").And.Contain("\"tool_calls\"");
    }

    [Fact]
    public void Gemini_streams_and_declares_no_native_schema()
        => Adapter(new ScriptedCliRunner(new CliScript(0, ""))).Should().BeAssignableTo<IChatStream>().And.NotBeAssignableTo<INativeSchema>();

    private GeminiCliAdapter Adapter(ICliProcessRunner runner)
        => new(new GeminiCliOptions { Executable = _gemini.Path, AllowImagine = true }, Key, runner);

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
