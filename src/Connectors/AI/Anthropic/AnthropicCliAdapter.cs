using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic;

internal sealed class AnthropicCliAdapter : CliAdapterBase, IAiSourceInspector
{
    internal static readonly IReadOnlySet<string> SupportedCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Streaming,
            AiCapability.Vision,
            AiCapability.PdfIn,
            AiCapability.JsonSchema,
            AiCapability.Tools
        };

    private const string ToolCallEnvelopeSchemaJson = """
        {
          "type": "object",
          "properties": {
            "tool_calls": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "arguments_json": { "type": "string" }
                },
                "required": ["name", "arguments_json"],
                "additionalProperties": false
              }
            },
            "text": { "type": "string" }
          },
          "required": ["tool_calls", "text"],
          "additionalProperties": false
        }
        """;

    private readonly ILogger<AnthropicCliAdapter> _logger;
    private readonly AnthropicOptions _options;

    public AnthropicCliAdapter(
        ILogger<AnthropicCliAdapter> logger,
        AnthropicOptions? options = null,
        ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new AnthropicOptions();
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override string Type => Constants.Cli.Type;
    public override IReadOnlySet<string> Capabilities => SupportedCapabilities;

    protected override IReadOnlyList<AiModelDescriptor> GetCuratedModels()
    {
        if (string.IsNullOrWhiteSpace(_options.CliModel))
        {
            return [];
        }

        return
        [
            new AiModelDescriptor
            {
                Name = _options.CliModel.Trim(),
                Family = "anthropic-cli",
                AdapterId = Id,
                AdapterType = Type
            }
        ];
    }

    public Task<AiSourceInspection> InspectAsync(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resolution = CliExecutableResolver.Resolve(_options.CliExecutable);
        var available = resolution is not null;
        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = available,
            Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase),
            Detail = available
                ? $"Claude CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Claude CLI executable '{_options.CliExecutable}' was not found on PATH."
        });
    }

    protected override async Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        ICliProcessRunner runner,
        CancellationToken ct)
    {
        var resolution = ResolveExecutable();
        var prepared = PrepareInvocation(request, sandbox, stream: false);
        var processRequest = CliExecutableResolver.BuildRequest(
            resolution,
            prepared.Arguments,
            sandbox.SandboxDirectory,
            standardInput: prepared.Prompt,
            environmentVariables: BuildEnvironmentOverrides(),
            timeout: TimeSpan.FromSeconds(ResolveTimeoutSeconds()));

        var result = await runner.Run(processRequest, ct).ConfigureAwait(false);
        return ParseChatResult(result, prepared.RequestedModel, prepared.UsesJsonSchema, prepared.UsesToolEnvelope);
    }

    public override async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolution = ResolveExecutable();
        var attachments = AiAttachmentNormalizer.FromChatRequest(request);
        using var sandbox = new CliAttachmentSandbox(attachments);
        var prepared = PrepareInvocation(request, sandbox, stream: true);
        var processRequest = CliExecutableResolver.BuildRequest(
            resolution,
            prepared.Arguments,
            sandbox.SandboxDirectory,
            standardInput: prepared.Prompt,
            environmentVariables: BuildEnvironmentOverrides(),
            timeout: TimeSpan.FromSeconds(ResolveTimeoutSeconds()));

        var result = await ProcessRunner.Run(processRequest, ct).ConfigureAwait(false);
        var index = 0;
        var emittedLength = 0;
        var yieldedAny = false;

        foreach (var rawLine in (result.StandardOutput ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!TryParseJsonLine(line, out var doc))
            {
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (IsErrorResult(root, out var error))
                {
                    throw new InvalidOperationException($"Claude CLI stream failed: {error}");
                }

                if (TryExtractStreamDelta(root, out var deltaText) && !string.IsNullOrEmpty(deltaText))
                {
                    emittedLength += deltaText.Length;
                    yieldedAny = true;
                    yield return new AiChatChunk
                    {
                        DeltaText = deltaText,
                        Index = index++,
                        Model = prepared.RequestedModel,
                        AdapterId = Id
                    };
                    continue;
                }

                if (TryExtractAssistantMessageText(root, out var assistantText) && !string.IsNullOrEmpty(assistantText))
                {
                    var remaining = assistantText.Length > emittedLength
                        ? assistantText[emittedLength..]
                        : string.Empty;
                    if (remaining.Length > 0)
                    {
                        emittedLength = assistantText.Length;
                        yieldedAny = true;
                        yield return new AiChatChunk
                        {
                            DeltaText = remaining,
                            Index = index++,
                            Model = prepared.RequestedModel,
                            AdapterId = Id
                        };
                    }

                    continue;
                }

                if (TryExtractFinalResultText(root, prepared.UsesJsonSchema || prepared.UsesToolEnvelope, out var resultText) &&
                    !string.IsNullOrEmpty(resultText))
                {
                    var remaining = resultText.Length > emittedLength
                        ? resultText[emittedLength..]
                        : string.Empty;
                    if (remaining.Length > 0)
                    {
                        emittedLength = resultText.Length;
                        yieldedAny = true;
                        yield return new AiChatChunk
                        {
                            DeltaText = remaining,
                            Index = index++,
                            Model = prepared.RequestedModel,
                            AdapterId = Id
                        };
                    }
                }
            }
        }

        if (!yieldedAny)
        {
            var parsed = ParseChatResult(result, prepared.RequestedModel, prepared.UsesJsonSchema, prepared.UsesToolEnvelope);
            if (!string.IsNullOrEmpty(parsed.Text))
            {
                yield return new AiChatChunk
                {
                    DeltaText = parsed.Text,
                    Index = index,
                    Model = parsed.Model,
                    AdapterId = Id,
                    TokensOutInc = parsed.TokensOut
                };
            }
        }
    }

    private CliExecutableResolution ResolveExecutable() =>
        CliExecutableResolver.Resolve(_options.CliExecutable)
        ?? throw new InvalidOperationException(
            $"Claude CLI executable '{_options.CliExecutable}' was not found. {Constants.Cli.SetupHint}.");

    private int ResolveTimeoutSeconds() =>
        _options.CliTimeoutSeconds > 0 ? _options.CliTimeoutSeconds : Constants.Defaults.CliTimeoutSeconds;

    private IReadOnlyDictionary<string, string?>? BuildEnvironmentOverrides()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return null;
        }

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Constants.EnvironmentVariables.ApiKey] = _options.ApiKey.Trim()
        };
    }

    private PreparedInvocation PrepareInvocation(AiChatRequest request, CliAttachmentSandbox sandbox, bool stream)
    {
        var args = new List<string>
        {
            "-p",
            "--tools",
            "",
            "--no-session-persistence",
            "--output-format",
            stream ? "stream-json" : "json"
        };

        if (stream)
        {
            args.Add("--verbose");
        }

        var (systemPrompt, userPrompt) = BuildPrompts(request, sandbox, out var usesToolEnvelope);
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            args.Add("--system-prompt");
            args.Add(systemPrompt);
        }

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("--model");
            args.Add(model);
        }

        var usesJsonSchema = false;
        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            usesJsonSchema = true;
            args.Add("--json-schema");
            args.Add(responseSchema.GetRawText());
        }
        else if (usesToolEnvelope)
        {
            args.Add("--json-schema");
            args.Add(ToolCallEnvelopeSchemaJson);
        }

        return new PreparedInvocation(args, userPrompt, model, usesJsonSchema, usesToolEnvelope);
    }

    private string? ResolveExplicitCliModel(string? requestModel)
    {
        if (!string.IsNullOrWhiteSpace(requestModel) &&
            !string.Equals(requestModel.Trim(), Constants.Cli.DefaultSentinelModel, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(requestModel.Trim(), Constants.Cli.Type, StringComparison.OrdinalIgnoreCase))
        {
            return requestModel.Trim();
        }

        return string.IsNullOrWhiteSpace(_options.CliModel) ? null : _options.CliModel.Trim();
    }

    private static (string SystemPrompt, string UserPrompt) BuildPrompts(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        out bool usesToolEnvelope)
    {
        var systemParts = new List<string>();
        var turns = new List<(string Role, string Text)>();

        foreach (var msg in request.Messages)
        {
            var text = ExtractMessageText(msg);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (string.Equals(msg.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                systemParts.Add(text);
            }
            else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                var label = string.IsNullOrWhiteSpace(msg.Name) ? "tool" : $"tool:{msg.Name}";
                turns.Add((label, text));
            }
            else
            {
                turns.Add((msg.Role, text));
            }
        }

        usesToolEnvelope = request.Options?.ResponseSchema is null && request.Tools is { Count: > 0 };
        var userBuilder = new StringBuilder();

        if (usesToolEnvelope && request.Tools is { Count: > 0 })
        {
            userBuilder.AppendLine("Available tools (populate tool_calls if invoking tools, or populate text with tool_calls empty):");
            foreach (var tool in request.Tools)
            {
                userBuilder.Append("- ").Append(tool.Name);
                if (!string.IsNullOrWhiteSpace(tool.Description))
                {
                    userBuilder.Append(": ").Append(tool.Description);
                }

                if (!string.IsNullOrWhiteSpace(tool.ParametersSchema))
                {
                    userBuilder.Append(" | parameters: ").Append(tool.ParametersSchema);
                }

                userBuilder.AppendLine();
            }

            userBuilder.AppendLine();
        }

        if (sandbox.Files.Count > 0)
        {
            userBuilder.Append("Attachments: ");
            userBuilder.AppendLine(string.Join(" ", sandbox.Files.Select(static f => $"@{f.FileName}")));
            userBuilder.AppendLine();
        }

        if (turns.Count == 1 && string.Equals(turns[0].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            userBuilder.Append(turns[0].Text);
        }
        else if (turns.Count > 0)
        {
            foreach (var (role, text) in turns)
            {
                userBuilder.Append('[').Append(role).AppendLine("]");
                userBuilder.AppendLine(text);
                userBuilder.AppendLine();
            }
        }

        return (string.Join("\n\n", systemParts), userBuilder.ToString().Trim());
    }

    private AiChatResponse ParseChatResult(
        CliProcessResult result,
        string? requestedModel,
        bool usesJsonSchema,
        bool usesToolEnvelope)
    {
        var stdout = (result.StandardOutput ?? string.Empty).Trim();
        if (stdout.Length == 0 && result.ExitCode != 0)
        {
            var err = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"Exit code {result.ExitCode}"
                : result.StandardError.Trim();
            _logger.LogWarning("Claude CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, err);
            throw new InvalidOperationException($"Claude CLI exited with code {result.ExitCode}: {err}");
        }

        string? text = null;
        int? tokensIn = null;
        int? tokensOut = null;
        string? resolvedModel = requestedModel;
        string? errorDetail = null;

        if (TryParseJsonDocument(stdout, out var doc))
        {
            using (doc)
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        ExtractFromResultElement(
                            item,
                            usesJsonSchema || usesToolEnvelope,
                            ref text,
                            ref tokensIn,
                            ref tokensOut,
                            ref resolvedModel,
                            ref errorDetail);
                    }
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    ExtractFromResultElement(
                        doc.RootElement,
                        usesJsonSchema || usesToolEnvelope,
                        ref text,
                        ref tokensIn,
                        ref tokensOut,
                        ref resolvedModel,
                        ref errorDetail);
                }
            }
        }

        if (errorDetail is not null || (result.ExitCode != 0 && text is null))
        {
            var detail = errorDetail ?? (!string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardError.Trim() : stdout);
            _logger.LogWarning("Claude CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, detail);
            throw new InvalidOperationException($"Claude CLI failed: {detail}");
        }

        var finalText = text ?? stdout;
        if (usesToolEnvelope && TryParseToolEnvelope(finalText, out var envelopeText, out var toolCalls))
        {
            return new AiChatResponse
            {
                Text = envelopeText,
                FinishReason = toolCalls is { Count: > 0 } ? "tool_calls" : "stop",
                TokensIn = tokensIn,
                TokensOut = tokensOut,
                Model = resolvedModel,
                AdapterId = Id,
                ToolCalls = toolCalls
            };
        }

        return new AiChatResponse
        {
            Text = finalText,
            FinishReason = "stop",
            TokensIn = tokensIn,
            TokensOut = tokensOut,
            Model = resolvedModel,
            AdapterId = Id
        };
    }

    private static void ExtractFromResultElement(
        JsonElement element,
        bool preferStructuredOutput,
        ref string? text,
        ref int? tokensIn,
        ref int? tokensOut,
        ref string? model,
        ref string? errorDetail)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (IsErrorResult(element, out var err))
        {
            errorDetail = err;
        }

        if (preferStructuredOutput &&
            element.TryGetProperty("structured_output", out var structured) &&
            structured.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            text = structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText();
        }
        else if (element.TryGetProperty("result", out var resultEl) &&
                 resultEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            text = resultEl.ValueKind == JsonValueKind.String
                ? resultEl.GetString()
                : resultEl.GetRawText();
        }
        else if (TryExtractAssistantMessageText(element, out var assistantText) && !string.IsNullOrEmpty(assistantText))
        {
            text = assistantText;
        }

        if (element.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("input_tokens", out var inEl) && inEl.TryGetInt32(out var inVal))
            {
                tokensIn = inVal;
            }

            if (usage.TryGetProperty("output_tokens", out var outEl) && outEl.TryGetInt32(out var outVal))
            {
                tokensOut = outVal;
            }
        }

        if (string.IsNullOrWhiteSpace(model) &&
            element.TryGetProperty("model", out var modelEl) &&
            modelEl.ValueKind == JsonValueKind.String)
        {
            model = modelEl.GetString();
        }
    }

    private static bool TryParseJsonDocument(string raw, out JsonDocument doc)
    {
        try
        {
            doc = JsonDocument.Parse(raw);
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    private static bool TryParseJsonLine(string line, out JsonDocument doc)
    {
        if (line.Length == 0 || line[0] != '{')
        {
            doc = null!;
            return false;
        }

        return TryParseJsonDocument(line, out doc);
    }

    private static bool IsErrorResult(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("is_error", out var isErr) && isErr.ValueKind == JsonValueKind.True)
        {
            error = root.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.String
                ? resEl.GetString()
                : root.GetRawText();
            return true;
        }

        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            string.Equals(typeEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            error = root.TryGetProperty("error", out var errEl)
                ? (errEl.ValueKind == JsonValueKind.String ? errEl.GetString() : errEl.GetRawText())
                : root.GetRawText();
            return true;
        }

        error = null;
        return false;
    }

    private static bool TryExtractStreamDelta(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var type = typeEl.GetString();
            if (string.Equals(type, "stream_event", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("event", out var inner))
            {
                return TryExtractStreamDelta(inner, out text);
            }

            if (string.Equals(type, "content_block_delta", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("delta", out var delta) &&
                delta.ValueKind == JsonValueKind.Object &&
                delta.TryGetProperty("text", out var deltaText) &&
                deltaText.ValueKind == JsonValueKind.String)
            {
                text = deltaText.GetString();
                return true;
            }
        }

        text = null;
        return false;
    }

    private static bool TryExtractAssistantMessageText(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            string.Equals(typeEl.GetString(), "assistant", StringComparison.OrdinalIgnoreCase) &&
            root.TryGetProperty("message", out var msgEl) &&
            msgEl.ValueKind == JsonValueKind.Object &&
            msgEl.TryGetProperty("content", out var contentArr) &&
            contentArr.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    block.TryGetProperty("type", out var blockType) &&
                    string.Equals(blockType.GetString(), "text", StringComparison.OrdinalIgnoreCase) &&
                    block.TryGetProperty("text", out var blockText) &&
                    blockText.ValueKind == JsonValueKind.String)
                {
                    sb.Append(blockText.GetString());
                }
            }

            text = sb.ToString();
            return text.Length > 0;
        }

        text = null;
        return false;
    }

    private static bool TryExtractFinalResultText(JsonElement root, bool preferStructuredOutput, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            string.Equals(typeEl.GetString(), "result", StringComparison.OrdinalIgnoreCase))
        {
            if (preferStructuredOutput &&
                root.TryGetProperty("structured_output", out var structured) &&
                structured.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                text = structured.ValueKind == JsonValueKind.String ? structured.GetString() : structured.GetRawText();
                return !string.IsNullOrEmpty(text);
            }

            if (root.TryGetProperty("result", out var resultEl) && resultEl.ValueKind == JsonValueKind.String)
            {
                text = resultEl.GetString();
                return !string.IsNullOrEmpty(text);
            }
        }

        text = null;
        return false;
    }

    private static bool TryParseToolEnvelope(
        string text,
        out string responseText,
        out IReadOnlyList<AiToolCall>? toolCalls)
    {
        try
        {
            using var doc = JsonDocument.Parse(ExtractJsonPayload(text));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                responseText = text;
                toolCalls = null;
                return false;
            }

            var parsedCalls = new List<AiToolCall>();
            if (doc.RootElement.TryGetProperty("tool_calls", out var callsEl) &&
                callsEl.ValueKind == JsonValueKind.Array)
            {
                var idx = 0;
                foreach (var callEl in callsEl.EnumerateArray())
                {
                    if (callEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var name = callEl.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var argsJson = callEl.TryGetProperty("arguments_json", out var argsEl) &&
                                   argsEl.ValueKind == JsonValueKind.String
                        ? argsEl.GetString() ?? "{}"
                        : "{}";

                    parsedCalls.Add(new AiToolCall
                    {
                        Id = $"call_{++idx}",
                        Name = name,
                        ArgumentsJson = argsJson
                    });
                }
            }

            responseText = doc.RootElement.TryGetProperty("text", out var textEl) &&
                           textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString() ?? string.Empty
                : string.Empty;
            toolCalls = parsedCalls.Count > 0 ? parsedCalls : null;
            return true;
        }
        catch (JsonException)
        {
            responseText = text;
            toolCalls = null;
            return false;
        }
    }

    private static string ExtractMessageText(AiMessage message)
    {
        if (message.Parts is { Count: > 0 })
        {
            var sb = new StringBuilder();
            foreach (var part in message.Parts)
            {
                if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(part.Text))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(part.Text);
                }
                else if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                {
                    var text = part.Text ?? part.Data?.ToString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(text);
                    }
                }
            }

            if (sb.Length > 0)
            {
                return sb.ToString();
            }
        }

        return message.Content ?? string.Empty;
    }

    private sealed record PreparedInvocation(
        IReadOnlyList<string> Arguments,
        string Prompt,
        string? RequestedModel,
        bool UsesJsonSchema,
        bool UsesToolEnvelope);
}
