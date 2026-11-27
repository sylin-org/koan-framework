using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.OpenAI;

internal sealed class OpenAiCliAdapter : CliAdapterBase, IAiSourceInspector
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

    private readonly ILogger<OpenAiCliAdapter> _logger;
    private readonly OpenAiOptions _options;

    public OpenAiCliAdapter(
        ILogger<OpenAiCliAdapter> logger,
        OpenAiOptions? options = null,
        ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new OpenAiOptions();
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
                Family = "openai-cli",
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
                ? $"Codex CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Codex CLI executable '{_options.CliExecutable}' was not found on PATH."
        });
    }

    protected override async Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        ICliProcessRunner runner,
        CancellationToken ct)
    {
        var resolution = ResolveExecutable();
        var prepared = PrepareInvocation(request, sandbox);
        var processRequest = CliExecutableResolver.BuildRequest(
            resolution,
            prepared.Arguments,
            sandbox.SandboxDirectory,
            standardInput: prepared.Prompt,
            environmentVariables: BuildEnvironmentOverrides(),
            timeout: TimeSpan.FromSeconds(ResolveTimeoutSeconds()));

        var result = await runner.Run(processRequest, ct).ConfigureAwait(false);
        return ParseChatResult(result, prepared.RequestedModel, prepared.UsesToolEnvelope);
    }

    public override async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolution = ResolveExecutable();
        var attachments = AiAttachmentNormalizer.FromChatRequest(request);
        using var sandbox = new CliAttachmentSandbox(attachments);
        var prepared = PrepareInvocation(request, sandbox);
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
                if (TryExtractStreamError(root, out var error))
                {
                    throw new InvalidOperationException($"Codex CLI stream failed: {error}");
                }

                if (TryExtractDeltaText(root, out var deltaText) && !string.IsNullOrEmpty(deltaText))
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

                if (TryExtractAgentMessageText(root, out var fullText) && !string.IsNullOrEmpty(fullText))
                {
                    var remaining = fullText.Length > emittedLength ? fullText[emittedLength..] : string.Empty;
                    if (remaining.Length > 0)
                    {
                        emittedLength = fullText.Length;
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
            var parsed = ParseChatResult(result, prepared.RequestedModel, prepared.UsesToolEnvelope);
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
            $"Codex CLI executable '{_options.CliExecutable}' was not found. {Constants.Cli.SetupHint}.");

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

    private PreparedInvocation PrepareInvocation(AiChatRequest request, CliAttachmentSandbox sandbox)
    {
        var args = new List<string>
        {
            "exec",
            "-",
            "--sandbox",
            "read-only",
            "-c",
            "approval_policy=\"never\"",
            "--ephemeral",
            "--skip-git-repo-check",
            "--json"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("-m");
            args.Add(model);
        }

        var nonImageFiles = new List<string>();
        foreach (var file in sandbox.Files)
        {
            if (file.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-i");
                args.Add(file.FullPath);
            }
            else
            {
                nonImageFiles.Add(file.FileName);
            }
        }

        var usesToolEnvelope = false;
        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            var schemaPath = Path.Combine(sandbox.SandboxDirectory, "output-schema.json");
            File.WriteAllText(schemaPath, responseSchema.GetRawText(), Encoding.UTF8);
            args.Add("--output-schema");
            args.Add(schemaPath);
        }
        else if (request.Tools is { Count: > 0 })
        {
            usesToolEnvelope = true;
            var schemaPath = Path.Combine(sandbox.SandboxDirectory, "tool-envelope-schema.json");
            File.WriteAllText(schemaPath, ToolCallEnvelopeSchemaJson, Encoding.UTF8);
            args.Add("--output-schema");
            args.Add(schemaPath);
        }

        var prompt = BuildPrompt(request, nonImageFiles, usesToolEnvelope);
        return new PreparedInvocation(args, prompt, model, usesToolEnvelope);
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

    private static string BuildPrompt(
        AiChatRequest request,
        IReadOnlyList<string> nonImageFiles,
        bool usesToolEnvelope)
    {
        var sb = new StringBuilder();
        var systemMessages = new List<string>();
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
                systemMessages.Add(text);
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

        if (systemMessages.Count > 0)
        {
            sb.AppendLine("System instructions:");
            sb.AppendLine(string.Join("\n\n", systemMessages));
            sb.AppendLine();
        }

        if (usesToolEnvelope && request.Tools is { Count: > 0 })
        {
            sb.AppendLine("Available tools (return tool_calls in the JSON envelope if a tool is needed, otherwise populate text and leave tool_calls empty):");
            foreach (var tool in request.Tools)
            {
                sb.Append("- ").Append(tool.Name);
                if (!string.IsNullOrWhiteSpace(tool.Description))
                {
                    sb.Append(": ").Append(tool.Description);
                }

                if (!string.IsNullOrWhiteSpace(tool.ParametersSchema))
                {
                    sb.Append(" | parameters: ").Append(tool.ParametersSchema);
                }

                sb.AppendLine();
            }

            sb.AppendLine();
        }

        if (nonImageFiles.Count > 0)
        {
            sb.Append("Attached files in the working directory: ");
            sb.AppendLine(string.Join(", ", nonImageFiles.Select(static f => $"@{f}")));
            sb.AppendLine();
        }

        if (turns.Count == 1 && string.Equals(turns[0].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(turns[0].Text);
        }
        else if (turns.Count > 0)
        {
            foreach (var (role, text) in turns)
            {
                sb.Append('[').Append(role).AppendLine("]");
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }

        return sb.ToString().Trim();
    }

    private AiChatResponse ParseChatResult(CliProcessResult result, string? requestedModel, bool usesToolEnvelope)
    {
        var messages = new List<string>();
        int? tokensIn = null;
        int? tokensOut = null;
        string? errorMessage = null;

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
                if (TryExtractStreamError(root, out var err))
                {
                    errorMessage = err;
                }

                if (TryExtractAgentMessageText(root, out var msgText) && !string.IsNullOrEmpty(msgText))
                {
                    messages.Add(msgText);
                }

                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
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
            }
        }

        var finalText = messages.Count > 0
            ? string.Join("\n", messages)
            : (result.StandardOutput ?? string.Empty).Trim();

        if (result.ExitCode != 0 && messages.Count == 0)
        {
            var detail = !string.IsNullOrWhiteSpace(errorMessage)
                ? errorMessage
                : !string.IsNullOrWhiteSpace(result.StandardError)
                    ? result.StandardError.Trim()
                    : finalText;
            _logger.LogWarning("Codex CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, detail);
            throw new InvalidOperationException($"Codex CLI exited with code {result.ExitCode}: {detail}");
        }

        if (usesToolEnvelope && TryParseToolEnvelope(finalText, out var envelopeText, out var toolCalls))
        {
            return new AiChatResponse
            {
                Text = envelopeText,
                FinishReason = toolCalls is { Count: > 0 } ? "tool_calls" : "stop",
                TokensIn = tokensIn,
                TokensOut = tokensOut,
                Model = requestedModel,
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
            Model = requestedModel,
            AdapterId = Id
        };
    }

    private static bool TryParseJsonLine(string line, out JsonDocument doc)
    {
        if (line.Length == 0 || line[0] != '{')
        {
            doc = null!;
            return false;
        }

        try
        {
            doc = JsonDocument.Parse(line);
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    private static bool TryExtractStreamError(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var type = typeEl.GetString();
            if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "turn.failed", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
                {
                    error = msgEl.GetString();
                    return true;
                }

                if (root.TryGetProperty("error", out var errEl))
                {
                    error = errEl.ValueKind == JsonValueKind.String ? errEl.GetString() : errEl.GetRawText();
                    return true;
                }
            }
        }

        error = null;
        return false;
    }

    private static bool TryExtractDeltaText(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            (string.Equals(typeEl.GetString(), "item.delta", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(typeEl.GetString(), "agent_message_delta", StringComparison.OrdinalIgnoreCase)))
        {
            if (root.TryGetProperty("delta", out var deltaEl))
            {
                if (deltaEl.ValueKind == JsonValueKind.String)
                {
                    text = deltaEl.GetString();
                    return true;
                }

                if (deltaEl.ValueKind == JsonValueKind.Object &&
                    deltaEl.TryGetProperty("text", out var deltaTextEl) &&
                    deltaTextEl.ValueKind == JsonValueKind.String)
                {
                    text = deltaTextEl.GetString();
                    return true;
                }
            }
        }

        text = null;
        return false;
    }

    private static bool TryExtractAgentMessageText(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var eventType = typeEl.GetString();
            if (string.Equals(eventType, "agent_message", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("text", out var directText) &&
                directText.ValueKind == JsonValueKind.String)
            {
                text = directText.GetString();
                return true;
            }

            if (string.Equals(eventType, "item.completed", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("item", out var itemEl) &&
                itemEl.ValueKind == JsonValueKind.Object &&
                itemEl.TryGetProperty("type", out var itemTypeEl) &&
                string.Equals(itemTypeEl.GetString(), "agent_message", StringComparison.OrdinalIgnoreCase))
            {
                if (itemEl.TryGetProperty("text", out var itemText) && itemText.ValueKind == JsonValueKind.String)
                {
                    text = itemText.GetString();
                    return true;
                }

                if (itemEl.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var entry in contentArr.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.Object &&
                            entry.TryGetProperty("text", out var partText) &&
                            partText.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(partText.GetString());
                        }
                    }

                    text = sb.ToString();
                    return text.Length > 0;
                }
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
        bool UsesToolEnvelope);
}
