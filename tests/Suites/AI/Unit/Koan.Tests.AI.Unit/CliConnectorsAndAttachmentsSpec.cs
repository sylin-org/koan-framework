using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Koan.AI;
using Koan.AI.Adapters;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connector.Gemini;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connector.OpenAI;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Tests.AI.Unit;

[Trait("Category", "Unit")]
public sealed class CliConnectorsAndAttachmentsSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;
    private readonly List<string> _tempDirs = [];

    public CliConnectorsAndAttachmentsSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp test artifacts.
            }
        }
    }

    private sealed record StructuredVerdict(
        [property: Description("Short verdict label")] string Verdict,
        [property: Description("Confidence between 0 and 1")] double Confidence);

    private sealed class RecordingCliProcessRunner(Func<CliProcessRequest, CliProcessResult> handler) : ICliProcessRunner
    {
        public CliProcessRequest? LastRequest { get; private set; }
        public Dictionary<string, byte[]> ObservedSandboxFiles { get; } = new(StringComparer.Ordinal);
        public string? ObservedSchemaJson { get; private set; }

        public Task<CliProcessResult> Run(CliProcessRequest request, CancellationToken ct = default)
        {
            LastRequest = request;

            if (!string.IsNullOrWhiteSpace(request.WorkingDirectory) && Directory.Exists(request.WorkingDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(request.WorkingDirectory))
                {
                    var name = Path.GetFileName(file);
                    ObservedSandboxFiles[name] = File.ReadAllBytes(file);
                    if (name.EndsWith("-schema.json", StringComparison.OrdinalIgnoreCase))
                    {
                        ObservedSchemaJson = File.ReadAllText(file, Encoding.UTF8);
                    }
                }
            }

            return Task.FromResult(handler(request));
        }
    }

    private string CreateDummyExecutable(string toolName)
    {
        var dir = Path.Combine(Path.GetTempPath(), "koan-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);

        var fileName = OperatingSystem.IsWindows() ? $"{toolName}.exe" : toolName;
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, "dummy-binary"u8.ToArray());

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    [Fact]
    public async Task OpenAiCliAdapter_stages_image_and_schema_files_invokes_codex_exec_and_cleans_sandbox()
    {
        var exe = CreateDummyExecutable("codex");
        var imageBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var runner = new RecordingCliProcessRunner(_ => new CliProcessResult(
            ExitCode: 0,
            StandardOutput: """
                {"type":"item.completed","item":{"type":"agent_message","text":"{\"verdict\":\"passed\",\"confidence\":0.94}"}}
                {"type":"usage","usage":{"input_tokens":18,"output_tokens":7}}
                """,
            StandardError: string.Empty));

        using var adapter = new OpenAiCliAdapter(
            NullLogger<OpenAiCliAdapter>.Instance,
            new OpenAiOptions { CliExecutable = exe, CliModel = "gpt-5-codex" },
            runner);

        var request = new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Inspect the diagram.")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Inspect the diagram." },
                        new AiMessagePart { Type = "image", Data = imageBytes, MimeType = "image/png", FileName = "diagram.png" }
                    ]
                }
            ],
            Options = new AiPromptOptions
            {
                ResponseSchema = AiShape<StructuredVerdict>.Schema,
                ResponseSchemaName = AiShape<StructuredVerdict>.SchemaName
            }
        };

        var response = await adapter.Chat(request, TestContext.Current.CancellationToken);

        response.Text.Should().Be("""{"verdict":"passed","confidence":0.94}""");
        response.TokensIn.Should().Be(18);
        response.TokensOut.Should().Be(7);

        var captured = runner.LastRequest!;
        captured.FileName.Should().Be(exe);
        captured.Arguments.Should().ContainInOrder("exec", "-");
        captured.Arguments.Should().Contain("--output-schema");
        captured.Arguments.Should().Contain("-i");

        var schemaIdx = captured.Arguments.ToList().IndexOf("--output-schema");
        var schemaArgPath = captured.Arguments[schemaIdx + 1];
        Path.GetDirectoryName(schemaArgPath).Should().Be(captured.WorkingDirectory);

        var imageIdx = captured.Arguments.ToList().IndexOf("-i");
        var stagedImagePath = captured.Arguments[imageIdx + 1];
        Path.GetDirectoryName(stagedImagePath).Should().Be(captured.WorkingDirectory);

        runner.ObservedSandboxFiles.Should().ContainKey(Path.GetFileName(stagedImagePath));
        runner.ObservedSandboxFiles[Path.GetFileName(stagedImagePath)].Should().Equal(imageBytes);
        runner.ObservedSchemaJson.Should().NotBeNullOrWhiteSpace();
        using (var doc = JsonDocument.Parse(runner.ObservedSchemaJson!))
        {
            doc.RootElement.GetProperty("properties").TryGetProperty("verdict", out _).Should().BeTrue();
        }

        Directory.Exists(captured.WorkingDirectory).Should().BeFalse("CLI sandbox must be cleaned up after execution");
    }

    [Fact]
    public async Task AnthropicCliAdapter_passes_claude_flags_json_schema_and_stages_pdf_and_image_attachments()
    {
        var exe = CreateDummyExecutable("claude");
        var pdfBytes = "%PDF-1.4\n%test\n"u8.ToArray();
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        var runner = new RecordingCliProcessRunner(_ => new CliProcessResult(
            ExitCode: 0,
            StandardOutput: """
                {"type":"result","structured_output":{"verdict":"verified","confidence":0.91},"usage":{"input_tokens":32,"output_tokens":11}}
                """,
            StandardError: string.Empty));

        using var adapter = new AnthropicCliAdapter(
            NullLogger<AnthropicCliAdapter>.Instance,
            new AnthropicOptions { CliExecutable = exe, CliModel = "claude-sonnet-4-5" },
            runner);

        var request = new AiChatRequest
        {
            Messages =
            [
                new AiMessage("system", "Be strict."),
                new AiMessage("user", "Review both files.")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Review both files." },
                        new AiMessagePart { Type = "pdf", Data = pdfBytes, MimeType = "application/pdf", FileName = "contract.pdf" },
                        new AiMessagePart { Type = "image", Data = pngBytes, MimeType = "image/png", FileName = "signature.png" }
                    ]
                }
            ],
            Options = new AiPromptOptions
            {
                ResponseSchema = AiShape<StructuredVerdict>.Schema,
                ResponseSchemaName = AiShape<StructuredVerdict>.SchemaName
            }
        };

        var response = await adapter.Chat(request, TestContext.Current.CancellationToken);

        response.Text.Should().Contain("\"verdict\":\"verified\"");
        response.TokensIn.Should().Be(32);
        response.TokensOut.Should().Be(11);

        var captured = runner.LastRequest!;
        captured.FileName.Should().Be(exe);
        captured.Arguments.Should().Contain("-p");
        captured.Arguments.Should().ContainInOrder("--tools", "");
        captured.Arguments.Should().Contain("--json-schema");
        captured.Arguments.Should().ContainInOrder("--system-prompt", "Be strict.");

        var jsonSchemaIdx = captured.Arguments.ToList().IndexOf("--json-schema");
        captured.Arguments[jsonSchemaIdx + 1].Should().Contain("\"verdict\"");

        captured.StandardInput.Should().Contain("@contract.pdf");
        captured.StandardInput.Should().Contain("@signature.png");
        captured.StandardInput.Should().Contain("Review both files.");

        runner.ObservedSandboxFiles.Should().ContainKey("contract.pdf");
        runner.ObservedSandboxFiles["contract.pdf"].Should().Equal(pdfBytes);
        runner.ObservedSandboxFiles.Should().ContainKey("signature.png");
        runner.ObservedSandboxFiles["signature.png"].Should().Equal(pngBytes);

        Directory.Exists(captured.WorkingDirectory).Should().BeFalse("CLI sandbox must be cleaned up after execution");
    }

    [Fact]
    public async Task AnthropicCliAdapter_executes_multi_turn_host_tool_envelope_preserving_assistant_tool_call_parts_and_modelUsage()
    {
        var exe = CreateDummyExecutable("claude");
        var capturedRequests = new List<CliProcessRequest>();
        var callCount = 0;

        var runner = new RecordingCliProcessRunner(req =>
        {
            capturedRequests.Add(req);
            callCount++;
            if (callCount == 1)
            {
                return new CliProcessResult(
                    ExitCode: 0,
                    StandardOutput: """
                        {"type":"result","structured_output":{"tool_calls":[{"name":"produce_collection","arguments_json":"{}"}],"text":""},"usage":{"input_tokens":4,"cache_creation_input_tokens":120,"cache_read_input_tokens":30,"output_tokens":28},"modelUsage":{"claude-haiku-5-5":{"inputTokens":4,"outputTokens":28}}}
                        """,
                    StandardError: string.Empty);
            }

            return new CliProcessResult(
                ExitCode: 0,
                StandardOutput: """
                    {"type":"result","structured_output":{"tool_calls":[],"text":"Crisp Lettuce and Sungold Tomatoes are ready for Market Day."},"usage":{"input_tokens":6,"cache_read_input_tokens":150,"output_tokens":19},"modelUsage":{"claude-haiku-5-5":{"inputTokens":6,"outputTokens":19}}}
                    """,
                StandardError: string.Empty);
        });

        using var adapter = new AnthropicCliAdapter(
            NullLogger<AnthropicCliAdapter>.Instance,
            new AnthropicOptions { CliExecutable = exe },
            runner);

        var tools = new[]
        {
            new AiToolDefinition(
                "produce_collection",
                "List harvest produce in the active co-op",
                """{"type":"object","properties":{}}""")
        };

        var turn1 = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("system", "You are the Garden Steward."),
                new AiMessage("user", "Which harvest items are ready?")
            ],
            Tools = tools
        }, TestContext.Current.CancellationToken);

        turn1.FinishReason.Should().Be("tool_calls");
        turn1.ToolCalls.Should().ContainSingle(c => c.Name == "produce_collection" && c.ArgumentsJson == "{}");
        turn1.Model.Should().Be("claude-haiku-5-5");
        turn1.TokensIn.Should().Be(154);
        turn1.TokensOut.Should().Be(28);

        capturedRequests[0].Arguments.Should().Contain(["--safe-mode", "--strict-mcp-config", "--no-chrome"]);
        var sysIdx = capturedRequests[0].Arguments.ToList().IndexOf("--system-prompt");
        capturedRequests[0].Arguments[sysIdx + 1].Should().Contain("RUNTIME TOOL BRIDGE");
        capturedRequests[0].StandardInput.Should().Contain("produce_collection");

        // Turn 2 mirrors AiAgentRunner: assistant message has empty Content and a "tool-call" part, followed by "tool" result.
        var assistantToolCallMsg = new AiMessage("assistant", string.Empty)
        {
            Parts =
            [
                new AiMessagePart
                {
                    Type = "tool-call",
                    Text = "{}",
                    Data = turn1.ToolCalls![0],
                    MimeType = "application/json"
                }
            ]
        };

        var turn2 = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("system", "You are the Garden Steward."),
                new AiMessage("user", "Which harvest items are ready?"),
                assistantToolCallMsg,
                new AiMessage("tool", """[{"id":"crisp-lettuce","name":"Crisp Lettuce"}]""") { Name = "produce_collection", ToolCallId = "call_1" }
            ],
            Tools = tools
        }, TestContext.Current.CancellationToken);

        turn2.FinishReason.Should().Be("stop");
        turn2.ToolCalls.Should().BeNull();
        turn2.Text.Should().Be("Crisp Lettuce and Sungold Tomatoes are ready for Market Day.");

        capturedRequests[1].StandardInput.Should().Contain("[assistant]");
        capturedRequests[1].StandardInput.Should().Contain("[requested host action produce_collection({})]");
        capturedRequests[1].StandardInput.Should().Contain("[tool:produce_collection]");
    }

    [Fact]
    public async Task GeminiCliAdapter_passes_stdin_prompt_with_at_file_references_and_cleans_sandbox()
    {
        var exe = CreateDummyExecutable("gemini");
        var pdfBytes = "%PDF-1.7\n%gemini-test\n"u8.ToArray();
        var runner = new RecordingCliProcessRunner(_ => new CliProcessResult(
            ExitCode: 0,
            StandardOutput: """
                {"response":"Gemini summary ready.","stats":{"models":{"gemini-2.5-pro":{"tokens":{"input":25,"candidates":9}}}}}
                """,
            StandardError: string.Empty));

        using var adapter = new GeminiCliAdapter(
            NullLogger<GeminiCliAdapter>.Instance,
            new GeminiOptions { CliExecutable = exe, CliModel = "gemini-2.5-pro" },
            runner);

        var request = new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Summarize the specification.")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Summarize the specification." },
                        new AiMessagePart { Type = "pdf", Data = pdfBytes, MimeType = "application/pdf", FileName = "spec.pdf" }
                    ]
                }
            ]
        };

        var response = await adapter.Chat(request, TestContext.Current.CancellationToken);

        response.Text.Should().Be("Gemini summary ready.");
        response.TokensIn.Should().Be(25);
        response.TokensOut.Should().Be(9);

        var captured = runner.LastRequest!;
        captured.FileName.Should().Be(exe);
        captured.Arguments.Should().ContainInOrder("-p", "");
        captured.Arguments.Should().ContainInOrder("--output-format", "json");
        captured.Arguments.Should().ContainInOrder("-m", "gemini-2.5-pro");

        captured.StandardInput.Should().Contain("@spec.pdf");
        captured.StandardInput.Should().Contain("Summarize the specification.");

        runner.ObservedSandboxFiles.Should().ContainKey("spec.pdf");
        runner.ObservedSandboxFiles["spec.pdf"].Should().Equal(pdfBytes);

        Directory.Exists(captured.WorkingDirectory).Should().BeFalse("CLI sandbox must be cleaned up after execution");
    }

    [Fact]
    public async Task Ai_Sources_All_lists_endpoints_and_Select_switches_runtime_routing_and_resets_cleanly()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddAi();
        await using var sp = services.BuildServiceProvider();

        var adapterA = new StubChatAdapter("source-a", "reply from A");
        var adapterB = new StubChatAdapter("source-b", "reply from B");

        var adapters = sp.GetRequiredService<InMemoryAdapterRegistry>();
        adapters.Add(adapterA);
        adapters.Add(adapterB);

        var sourceRegistry = sp.GetRequiredService<IAiSourceRegistry>();
        sourceRegistry.RegisterSource(CreateChatSource("source-a", priority: 50));
        sourceRegistry.RegisterSource(CreateChatSource("source-b", priority: 30));

        var catalog = sp.GetRequiredService<IAiEndpointCatalog>();
        catalog.Register(new AiEndpointDescriptor(
            Id: "source-a",
            Name: "Source A",
            ProviderFamily: "source-a",
            Transport: "cloud",
            State: AiEndpointState.Functional,
            Version: "1.0",
            Capabilities: [AiCapability.Chat],
            BaselinePriority: 50));
        catalog.Register(new AiEndpointDescriptor(
            Id: "source-b",
            Name: "Source B",
            ProviderFamily: "source-b",
            Transport: "cli",
            State: AiEndpointState.Functional,
            Version: "1.0",
            Capabilities: [AiCapability.Chat],
            BaselinePriority: 30));
        catalog.Register(new AiEndpointDescriptor(
            Id: "source-c",
            Name: "Source C",
            ProviderFamily: "source-c",
            Transport: "local",
            State: AiEndpointState.Unavailable,
            Version: null,
            Capabilities: [AiCapability.Chat],
            BaselinePriority: 10,
            SetupHint: "Start local server on port 11434"));

        AppHost.Current = sp;

        var all = Ai.Sources.All();
        all.Select(e => e.Id).Should().Contain(["source-a", "source-b", "source-c"]);
        all.Single(e => e.Id == "source-c").State.Should().Be(AiEndpointState.Unavailable);

        (await Ai.Chat("hello", TestContext.Current.CancellationToken)).Should().Be("reply from A");

        Ai.Sources.Select("source-b");
        Ai.Sources.Active().Should().Be("source-b");
        sourceRegistry.GetSource("source-b")!.Priority.Should().Be(95);
        (await Ai.Chat("hello", TestContext.Current.CancellationToken)).Should().Be("reply from B");

        Ai.Sources.Select("source-a", capability: "chat");
        Ai.Sources.Active("chat").Should().Be("source-a");
        (await Ai.Chat("hello", TestContext.Current.CancellationToken)).Should().Be("reply from A");

        var selectUnavailable = () => Ai.Sources.Select("source-c");
        selectUnavailable.Should().Throw<InvalidOperationException>()
            .WithMessage("*Unavailable*Start local server on port 11434*");

        Ai.Sources.Reset();
        Ai.Sources.Active().Should().BeNull();
        Ai.Sources.Active("chat").Should().BeNull();
        sourceRegistry.GetSource("source-b")!.Priority.Should().Be(30);
        (await Ai.Chat("hello", TestContext.Current.CancellationToken)).Should().Be("reply from A");
    }

    [Fact]
    public async Task Ai_Judge_escalates_System1_Uncertain_to_System2_and_records_Evaluate_and_JudgeEscalation_in_AiReceipt()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddAi();
        await using var sp = services.BuildServiceProvider();

        var evaluator = new StubEvaluatorAdapter("onnx", score: 0.55, reason: "Borderline semantic similarity");
        var llm = new StubChatAdapter("system2-llm", """{"score":0.93,"why":"Confirmed accurate after full semantic review."}""");

        var adapters = sp.GetRequiredService<InMemoryAdapterRegistry>();
        adapters.Add(evaluator);
        adapters.Add(llm);

        var sources = sp.GetRequiredService<IAiSourceRegistry>();
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "onnx",
            Provider = "onnx",
            Priority = 60,
            Origin = "inproc",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                [AiCapability.Evaluate] = new() { Model = "minilm-judge" }
            },
            Members = [new AiMemberDefinition { Name = "onnx::inproc", ConnectionString = "inproc://onnx", Order = 0 }]
        });
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "system2-llm",
            Provider = "system2-llm",
            Priority = 50,
            Origin = "explicit-config",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                [AiCapability.Chat] = new() { Model = "gpt-5" },
                [AiCapability.JsonSchema] = new() { Model = "gpt-5" }
            },
            Members = [new AiMemberDefinition { Name = "system2-llm::primary", ConnectionString = "https://example.test", Order = 0 }]
        });

        AppHost.Current = sp;

        var traced = await Ai.Traced(() => Ai.Judge(
            candidate: "Koan composes referenced capabilities via AddKoan().",
            reference: "A package reference is the intent and AddKoan() composes all referenced modules.",
            instruction: "Grade factual alignment.",
            passAbove: 0.80,
            rejectBelow: 0.35,
            ct: TestContext.Current.CancellationToken));

        traced.Value.Disposition.Should().Be(JudgeDisposition.Passed);
        traced.Value.Confidence.Should().BeApproximately(0.93, 0.001);
        traced.Value.Why.Should().Be("Confirmed accurate after full semantic review.");

        traced.Receipt.Steps.Should().Contain(s => s.Kind == "Evaluate" && s.Provider == "onnx");
        traced.Receipt.Steps.Should().Contain(s =>
            s.Kind == "JudgeEscalation"
            && s.Provider == "system2-llm"
            && s.Note == "system1=0.550");

        evaluator.Calls.Should().Be(1);
        llm.Calls.Should().Be(1);

        // When escalateUncertain is false, System-1 Uncertain verdict is returned directly without System-2 call.
        var noEscalate = await Ai.Traced(() => Ai.Judge(
            candidate: "Koan composes referenced capabilities via AddKoan().",
            reference: "A package reference is the intent.",
            passAbove: 0.80,
            rejectBelow: 0.35,
            escalateUncertain: false,
            ct: TestContext.Current.CancellationToken));

        noEscalate.Value.Disposition.Should().Be(JudgeDisposition.Uncertain);
        noEscalate.Receipt.Steps.Should().ContainSingle(s => s.Kind == "Evaluate");
        noEscalate.Receipt.Steps.Should().NotContain(s => s.Kind == "JudgeEscalation");
        llm.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Global_Chat_only_source_selection_routes_Understand_to_Claude_Evaluate_to_Onnx_and_Imagine_to_NanoBanana_automatically()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddAi();
        await using var sp = services.BuildServiceProvider();

        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var anthropicCli = new StubChatAdapter(
            "anthropic-cli",
            """{"verdict":"ready","confidence":0.96}""",
            [AiCapability.Chat, AiCapability.JsonSchema, AiCapability.Tools]);
        var onnx = new StubEvaluatorAdapter("onnx", score: 0.92, reason: "Verified grounded.");
        var gemini = new StubChatAndImagineAdapter(
            "gemini",
            """{"verdict":"gemini-chat","confidence":0.50}""",
            pngBytes);

        var adapters = sp.GetRequiredService<InMemoryAdapterRegistry>();
        adapters.Add(anthropicCli);
        adapters.Add(onnx);
        adapters.Add(gemini);

        var sources = sp.GetRequiredService<IAiSourceRegistry>();
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "anthropic-cli",
            Provider = "anthropic-cli",
            Priority = 32,
            Origin = "cli",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                [AiCapability.Chat] = new() { Model = "claude-sonnet-4-5" },
                [AiCapability.JsonSchema] = new() { Model = "claude-sonnet-4-5" },
                [AiCapability.Tools] = new() { Model = "claude-sonnet-4-5" }
            },
            Members = [new AiMemberDefinition { Name = "anthropic-cli::local", ConnectionString = "cli://claude", Order = 0 }]
        });
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "onnx",
            Provider = "onnx",
            Priority = 60,
            Origin = "inproc",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                [AiCapability.Evaluate] = new() { Model = "minilm-judge" }
            },
            Members = [new AiMemberDefinition { Name = "onnx::inproc", ConnectionString = "inproc://onnx", Order = 0 }]
        });
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "gemini",
            Provider = "gemini",
            Priority = 50,
            Origin = "explicit-config",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                [AiCapability.Chat] = new() { Model = "gemini-2.5-flash" },
                [AiCapability.JsonSchema] = new() { Model = "gemini-2.5-flash" },
                [AiCapability.Imagine] = new() { Model = "gemini-2.5-flash-image" }
            },
            Members = [new AiMemberDefinition { Name = "gemini::primary", ConnectionString = "https://generativelanguage.googleapis.com", Order = 0 }]
        });

        var catalog = sp.GetRequiredService<IAiEndpointCatalog>();
        catalog.Register(new AiEndpointDescriptor(
            Id: "anthropic-cli",
            Name: "Claude CLI",
            ProviderFamily: "anthropic",
            Transport: "cli",
            State: AiEndpointState.Functional,
            Version: "2.1.0",
            Capabilities: [AiCapability.Chat, AiCapability.JsonSchema, AiCapability.Tools],
            BaselinePriority: 32));
        catalog.Register(new AiEndpointDescriptor(
            Id: "onnx",
            Name: "Onnx",
            ProviderFamily: "onnx",
            Transport: "local-onnx",
            State: AiEndpointState.Functional,
            Version: "1.0",
            Capabilities: [AiCapability.Evaluate],
            BaselinePriority: 60));
        catalog.Register(new AiEndpointDescriptor(
            Id: "gemini",
            Name: "Gemini Cloud",
            ProviderFamily: "gemini",
            Transport: "http",
            State: AiEndpointState.Functional,
            Version: "2.5",
            Capabilities: [AiCapability.Chat, AiCapability.JsonSchema, AiCapability.Imagine],
            BaselinePriority: 50));

        AppHost.Current = sp;

        Ai.Sources.Select("anthropic-cli");

        var ct = TestContext.Current.CancellationToken;
        var traced = await Ai.Traced(async () =>
        {
            var verdict = await Ai.Understand<StructuredVerdict>("Check item", ct: ct);
            var judge = await Ai.Judge("candidate", "reference", ct: ct);
            var artifact = await Ai.ImagineArtifact(" chalkboard poster ", ct: ct);
            return (verdict, judge, artifact);
        });

        traced.Value.verdict.Verdict.Should().Be("ready");
        traced.Value.verdict.Confidence.Should().BeApproximately(0.96, 0.001);
        anthropicCli.Calls.Should().Be(1);
        gemini.ChatCalls.Should().Be(0);

        traced.Value.judge.Disposition.Should().Be(JudgeDisposition.Passed);
        traced.Value.judge.Confidence.Should().BeApproximately(0.92, 0.001);
        onnx.Calls.Should().Be(1);

        traced.Value.artifact.Data.Should().Equal(pngBytes);
        gemini.ImagineCalls.Should().Be(1);

        traced.Receipt.Steps.Select(s => s.Provider).Distinct()
            .Should().BeEquivalentTo(["anthropic-cli", "onnx", "gemini"]);
    }

    [Fact]
    public async Task OpenAiCliAdapter_Imagine_reads_generated_image_from_codex_thread_dir_and_cleans_up()
    {
        var exe = CreateDummyExecutable("codex");
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02 };
        var threadId = "test-thread-" + Guid.NewGuid().ToString("N");
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var threadDir = Path.Combine(userHome, ".codex", "generated_images", threadId);

        var runner = new RecordingCliProcessRunner(_ =>
        {
            Directory.CreateDirectory(threadDir);
            var imgPath = Path.Combine(threadDir, "exec-sample.png");
            File.WriteAllBytes(imgPath, pngBytes);
            var messageJson = JsonSerializer.Serialize($"Generated image.\n\nPath: `{imgPath}`");
            return new CliProcessResult(
                ExitCode: 0,
                StandardOutput: string.Join("\n",
                    $"{{\"type\":\"thread.started\",\"thread_id\":\"{threadId}\"}}",
                    "{\"type\":\"turn.started\"}",
                    $"{{\"type\":\"item.completed\",\"item\":{{\"id\":\"item_0\",\"type\":\"agent_message\",\"text\":{messageJson}}}}}",
                    "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20}}"),
                StandardError: string.Empty);
        });

        try
        {
            using var adapter = new OpenAiCliAdapter(
                NullLogger<OpenAiCliAdapter>.Instance,
                new OpenAiOptions { CliExecutable = exe },
                runner);

            var response = await adapter.Imagine(
                new ImagineRequest { Prompt = "Chalkboard sign for Crisp Lettuce", Model = "gpt-image-1" },
                TestContext.Current.CancellationToken);

            response.Image.Should().Equal(pngBytes);
            response.Format.Should().Be(ImageFormat.Png);

            var captured = runner.LastRequest!;
            captured.Arguments.Should().ContainInOrder("exec", "-", "--ephemeral", "--skip-git-repo-check", "--json", "-s", "workspace-write");
            captured.Arguments.Should().Contain("features.image_generation=true");
            captured.Arguments.Should().NotContain("gpt-image-1");
            Directory.Exists(threadDir).Should().BeFalse("Codex thread generated_images directory must be cleaned up after reading");
            Directory.Exists(captured.WorkingDirectory).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(threadDir))
            {
                Directory.Delete(threadDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GeminiCliAdapter_agy_flavor_handles_json_schema_and_Imagine_poster_file()
    {
        var exe = CreateDummyExecutable("agy");
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x0A, 0x0B };

        var callCount = 0;
        var runner = new RecordingCliProcessRunner(req =>
        {
            callCount++;
            if (callCount == 1)
            {
                return new CliProcessResult(
                    ExitCode: 0,
                    StandardOutput: """
                        {"conversation_id":"conv-1","status":"SUCCESS","response":"{\"verdict\":\"agy-ok\",\"confidence\":0.97}","structured_output":{"verdict":"agy-ok","confidence":0.97},"usage":{"input_tokens":120,"output_tokens":15}}
                        """,
                    StandardError: string.Empty);
            }

            File.WriteAllBytes(Path.Combine(req.WorkingDirectory, "poster.png"), pngBytes);
            return new CliProcessResult(
                ExitCode: 0,
                StandardOutput: """
                    {"conversation_id":"conv-2","status":"SUCCESS","response":"poster.png","usage":{"input_tokens":200,"output_tokens":10}}
                    """,
                StandardError: string.Empty);
        });

        using var adapter = new GeminiCliAdapter(
            NullLogger<GeminiCliAdapter>.Instance,
            new GeminiOptions { CliExecutable = exe },
            runner);

        var chatResponse = await adapter.Chat(new AiChatRequest
        {
            Messages = [new AiMessage("user", "Check item")],
            Options = new AiPromptOptions
            {
                ResponseSchema = AiShape<StructuredVerdict>.Schema,
                ResponseSchemaName = AiShape<StructuredVerdict>.SchemaName
            }
        }, TestContext.Current.CancellationToken);

        chatResponse.Text.Should().Be("""{"verdict":"agy-ok","confidence":0.97}""");
        chatResponse.TokensIn.Should().Be(120);
        chatResponse.TokensOut.Should().Be(15);

        var chatCaptured = runner.LastRequest!;
        chatCaptured.Arguments.Should().ContainInOrder("--output-format", "json");
        chatCaptured.Arguments.Should().Contain(["--sandbox", "--disable-slash-commands", "--json-schema"]);
        chatCaptured.Arguments.Should().Contain(arg => arg.StartsWith("--print=", StringComparison.Ordinal));

        var imagineResponse = await adapter.Imagine(
            new ImagineRequest { Prompt = "Sunlit market poster", Model = "gemini-2.5-flash-image" },
            TestContext.Current.CancellationToken);

        imagineResponse.Image.Should().Equal(pngBytes);
        imagineResponse.Format.Should().Be(ImageFormat.Png);

        var imagineCaptured = runner.LastRequest!;
        imagineCaptured.Arguments.Should().Contain(["--sandbox", "--dangerously-skip-permissions", "--disable-slash-commands"]);
        imagineCaptured.Arguments.Should().NotContain("gemini-2.5-flash-image");
        Directory.Exists(imagineCaptured.WorkingDirectory).Should().BeFalse();
    }

    private static AiSourceDefinition CreateChatSource(string id, int priority) => new()
    {
        Name = id,
        Provider = id,
        Priority = priority,
        Origin = "explicit-config",
        Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new() { Model = $"{id}-model" },
            [AiCapability.JsonSchema] = new() { Model = $"{id}-model" }
        },
        Members = [new AiMemberDefinition { Name = $"{id}::primary", ConnectionString = $"https://{id}.example.test", Order = 0 }]
    };

    private sealed class StubChatAdapter(string id, string replyText, IEnumerable<string>? capabilities = null) : IChatAdapter
    {
        public int Calls { get; private set; }
        public string Id { get; } = id;
        public string Name => Id;
        public string Type => Id;
        public IAiModelManager? ModelManager => null;
        public IReadOnlySet<string> Capabilities { get; } = capabilities is not null
            ? new HashSet<string>(capabilities, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Chat, AiCapability.JsonSchema };

        public bool CanServe(AiChatRequest request) => true;

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new AiChatResponse
            {
                Text = replyText,
                FinishReason = "stop",
                AdapterId = Id,
                Model = request.Model ?? $"{Id}-model",
                TokensIn = 5,
                TokensOut = 4
            });
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(
            AiChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var resp = await Chat(request, ct);
            yield return new AiChatChunk { DeltaText = resp.Text, Index = 0, Model = resp.Model, AdapterId = Id };
        }
    }

    private sealed class StubChatAndImagineAdapter(string id, string replyText, byte[] pngBytes) : IChatAdapter, IImagineAdapter
    {
        public int ChatCalls { get; private set; }
        public int ImagineCalls { get; private set; }
        public string Id { get; } = id;
        public string Name => Id;
        public string Type => Id;
        public IAiModelManager? ModelManager => null;
        public IReadOnlySet<string> Capabilities { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Chat, AiCapability.JsonSchema, AiCapability.Imagine };

        public bool CanServe(AiChatRequest request) => true;

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        {
            ChatCalls++;
            return Task.FromResult(new AiChatResponse
            {
                Text = replyText,
                FinishReason = "stop",
                AdapterId = Id,
                Model = request.Model ?? $"{Id}-model",
                TokensIn = 5,
                TokensOut = 4
            });
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(
            AiChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var resp = await Chat(request, ct);
            yield return new AiChatChunk { DeltaText = resp.Text, Index = 0, Model = resp.Model, AdapterId = Id };
        }

        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
        {
            ImagineCalls++;
            return Task.FromResult(new ImagineResponse
            {
                Image = pngBytes,
                Format = ImageFormat.Png,
                Model = request.Model ?? "gemini-2.5-flash-image"
            });
        }
    }

    private sealed class StubEvaluatorAdapter(string id, double score, string reason) : IEvaluatorAdapter
    {
        public int Calls { get; private set; }
        public string Id { get; } = id;
        public string Name => Id;
        public string Type => Id;
        public IReadOnlySet<string> Capabilities { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Evaluate };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new EvaluateResponse
            {
                Score = score,
                Reason = reason,
                Model = request.Model ?? "minilm-judge"
            });
        }
    }
}
