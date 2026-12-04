using System.Text.Json;
using Koan.AI.Catalog;
using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// The Antigravity CLI, <c>agy</c>, as its own adapter beside the Gemini CLI (Ai§2): its argv, the one JSON document it
/// prints, its failures, and its place in the election. Agy answers whole, so it declares no <see cref="IChatStream"/>.
/// The scripted runner answers; no real <c>agy</c> runs and the home is a temporary directory.
/// </summary>
public sealed class AgyCliSpec : IDisposable
{
    private const string Answered = """{"conversation_id":"c-1","status":"SUCCESS","response":"Hello.","usage":{"input_tokens":11,"output_tokens":7}}""";

    private readonly CliPlaceholder _agy = new("agy");
    private readonly CliPlaceholder _gemini = new("gemini");
    private readonly CliHome _home = new();
    private readonly EnvironmentVariableScope _environment = new(("GEMINI_API_KEY", null), ("GOOGLE_API_KEY", null));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _home.Dispose();
        _environment.Dispose();
        _gemini.Dispose();
        _agy.Dispose();
    }

    [Fact]
    public async Task An_answer_is_the_document_agy_prints_after_anything_it_logged()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, "Loading workspace...\n" + Answered + "\n"));

        var response = await Adapter(runner).Chat(Request("gemini-3-pro"), Ct);

        response.Text.Should().Be("Hello.");
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.TokensIn.Should().Be(11);
        response.TokensOut.Should().Be(7);
        response.Model.Should().Be("gemini-3-pro");
        response.AdapterId.Should().Be("agy");

        var started = runner.Requests.Should().ContainSingle().Subject;
        started.Arguments.Should().ContainInOrder("--output-format", "json", "--sandbox", "--disable-slash-commands", "--print-timeout", "180s");
        started.Arguments.Should().ContainInOrder("--model", "gemini-3-pro");
        started.Arguments[^1].Should().Be("--print=[user]\nSay hello.");
        started.Arguments.Should().NotContain("--json-schema");
        started.StandardInput.Should().BeNull();
    }

    [Fact]
    public async Task A_schema_goes_by_flag_and_the_answer_is_the_structured_output()
    {
        var runner = new ScriptedCliRunner(new CliScript(0,
            """{"status":"SUCCESS","response":"Here it is.","structured_output":{"summary":"fine"},"usage":{"input_tokens":3,"output_tokens":2}}"""));
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}""");

        var response = await Adapter(runner).Chat(
            Request() with { Options = new AiPromptOptions { ResponseSchema = schema.RootElement.Clone() } }, Ct);

        response.Text.Should().Be("""{"summary":"fine"}""");
        var arguments = runner.Requests.Single().Arguments;
        arguments.Should().ContainInOrder("--json-schema", schema.RootElement.GetRawText());
        arguments[^1].Should().Be("--print=[user]\nSay hello.", "a native schema needs no instruction in the prompt");
    }

    [Fact]
    public async Task The_tool_envelope_goes_by_flag_and_is_read_into_complete_calls()
    {
        var runner = new ScriptedCliRunner(new CliScript(0,
            """{"status":"SUCCESS","response":"","structured_output":{"tool_calls":[{"name":"lookup_weather","arguments_json":"{\"city\":\"Seattle\"}"}],"text":""}}"""));
        var request = Request() with
        {
            Tools = [new AiToolDefinition("lookup_weather", "Look up weather", """{"type":"object","properties":{"city":{"type":"string"}}}""")]
        };

        var response = await Adapter(runner).Chat(request, Ct);

        response.Finish.Should().Be(AiFinishReason.ToolCalls);
        var call = response.ToolCalls.Should().ContainSingle().Subject;
        call.Name.Should().Be("lookup_weather");
        call.ArgumentsJson.Should().Be("""{"city":"Seattle"}""");
        runner.Requests.Single().Arguments.Should().Contain("--json-schema");
        runner.Requests.Single().Arguments[^1].Should().StartWith("--print=RUNTIME TOOL BRIDGE").And.Contain("lookup_weather");
    }

    [Fact]
    public async Task A_prompt_too_long_for_an_argument_goes_as_a_file_in_the_sandbox()
    {
        string? staged = null;
        var runner = new ScriptedCliRunner(request =>
        {
            staged = File.ReadAllText(Path.Combine(request.WorkingDirectory, "koan-prompt.txt"));
            return new CliScript(0, Answered);
        });
        var text = new string('x', 9000);

        await Adapter(runner).Chat(new AiChatRequest { Messages = [new AiMessage("user", text)] }, Ct);

        staged.Should().Be("[user]\n" + text);
        runner.Requests.Single().Arguments[^1].Should().StartWith("--print=Read koan-prompt.txt");
    }

    [Theory]
    [InlineData("""{"status":"ERROR"}""", 0, "status ERROR")]
    [InlineData("""{"status":"ERROR","error":{"message":"quota exhausted"}}""", 1, "quota exhausted")]
    [InlineData("""{"error":"not signed in"}""", 0, "not signed in")]
    public async Task A_failure_agy_reports_fails_the_call_with_what_it_said(string output, int exitCode, string said)
    {
        var failure = await Fail(new ScriptedCliRunner(new CliScript(exitCode, output)));

        failure.Message.Should().Contain(said);
        failure.NodeId.Should().Be("ai:agy");
    }

    [Fact]
    public async Task A_process_that_exits_non_zero_fails_with_its_exit_code_and_stderr()
    {
        var failure = await Fail(new ScriptedCliRunner(new CliScript(3, "", "agy: print timed out")));

        failure.NativeCode.Should().Be("3");
        failure.Message.Should().Contain("print timed out");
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

    [Theory]
    [InlineData("Hello.")]
    [InlineData("""{"status":"SUCCESS"}""")]
    public async Task A_clean_exit_without_an_answer_is_an_invalid_response(string output)
    {
        var failure = await Fail(new ScriptedCliRunner(new CliScript(0, output)));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public void Agy_takes_a_schema_and_declares_no_stream()
        => Adapter(new ScriptedCliRunner(new CliScript(0, ""))).Should().BeAssignableTo<INativeSchema>().And.NotBeAssignableTo<IChatStream>();

    /// <summary>Two sources on the one switchboard: both signed in, the Gemini CLI goes first; agy alone is elected as
    /// itself, never under the Gemini CLI's name.</summary>
    [Theory]
    [InlineData(true, "gemini-cli")]
    [InlineData(false, "agy")]
    public async Task Gemini_and_agy_are_two_sources_and_each_is_elected_as_itself(bool geminiSignedIn, string elected)
    {
        _home.SignIn(".gemini/antigravity");
        if (geminiSignedIn) _home.SignIn(".gemini/oauth_creds.json");
        var runner = new ScriptedCliRunner(request =>
            new CliScript(0, request.Arguments.Contains("--version") ? "1.0.0" : Answered));
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Ai:GeminiCli:Executable", _gemini.Path)
            .WithSetting("Koan:Ai:Agy:Executable", _agy.Path)
            // The cloud source must not reach the vendor.
            .WithSetting("Koan:Ai:Gemini:BaseUrl", $"http://127.0.0.1:{AdapterConformance.ClosedPort()}")
            .ConfigureServices(services => services.AddSingleton<ICliProcessRunner>(runner));
        builder.ConfigureServices(static services => services.AddKoan());
        await using var host = await builder.Start(Ct);

        var graph = host.Services.GetRequiredService<AdapterGraph>();
        AiSourceSlot.Of(graph, "gemini-cli").Should().NotBeNull();
        AiSourceSlot.Of(graph, "agy").Should().NotBeNull();
        var chat = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == "ai.elected.chat" && fact.Kind == KoanFactKind.Election).Subject;
        chat.Summary.Should().Contain($"'{elected}'");
        chat.ReasonCode.Should().Be("signed-in-cli");
        runner.Requests.Where(static request => !request.Arguments.SequenceEqual(["--version"]))
            .Should().BeEmpty("the host can reach a CLI after compose, before any model call");

        if (elected == "agy")
        {
            using var scope = host.Enter();
            var chunks = new List<AiChatChunk>();
            await foreach (var chunk in Ai.Conversation().Stream("Say hello.", Ct)) chunks.Add(chunk);
            chunks.Select(static chunk => chunk.DeltaText).Should().Equal("Hello.", null);
            chunks[^1].AdapterId.Should().Be("agy");
            chunks[^1].Finish.Should().Be(AiFinishReason.Stop);
            chunks[^1].TokensIn.Should().Be(11);
            chunks[^1].TokensOut.Should().Be(7);
        }
    }

    private AgyCliAdapter Adapter(ICliProcessRunner runner) => new(new AgyOptions { Executable = _agy.Path }, null, runner);

    private async Task<AdapterFailureException> Fail(ICliProcessRunner runner)
    {
        var adapter = Adapter(runner);
        var act = () => adapter.Chat(Request(), Ct);
        return (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
    }

    private static AiChatRequest Request(string? model = null) => new() { Model = model, Messages = [new AiMessage("user", "Say hello.")] };
}
