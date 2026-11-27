using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Gemini;

internal sealed class GeminiCliAdapter : CliAdapterBase, IAiSourceInspector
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

    private readonly ILogger<GeminiCliAdapter> _logger;
    private readonly GeminiOptions _options;

    public GeminiCliAdapter(
        ILogger<GeminiCliAdapter> logger,
        GeminiOptions? options = null,
        ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new GeminiOptions();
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
                Family = "gemini-cli",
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
                ? $"Gemini CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Gemini CLI executable '{_options.CliExecutable}' was not found on PATH."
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
                if (TryExtractStreamError(root, out var error))
                {
                    throw new InvalidOperationException($"Gemini CLI stream failed: {error}");
                }

                if (TryExtractStreamText(root, out var deltaOrFull, out var isCumulative) &&
                    !string.IsNullOrEmpty(deltaOrFull))
                {
                    string chunkText;
                    if (isCumulative)
                    {
                        chunkText = deltaOrFull.Length > emittedLength
                            ? deltaOrFull[emittedLength..]
                            : string.Empty;
                        emittedLength = Math.Max(emittedLength, deltaOrFull.Length);
                    }
                    else
                    {
                        chunkText = deltaOrFull;
                        emittedLength += deltaOrFull.Length;
                    }

                    if (chunkText.Length > 0)
                    {
                        yieldedAny = true;
                        yield return new AiChatChunk
                        {
                            DeltaText = chunkText,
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
            $"Gemini CLI executable '{_options.CliExecutable}' was not found. {Constants.Cli.SetupHint}.");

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
            [Constants.EnvVars.GeminiApiKey] = _options.ApiKey.Trim()
        };
    }

    private PreparedInvocation PrepareInvocation(AiChatRequest request, CliAttachmentSandbox sandbox, bool stream)
    {
        var args = new List<string>
        {
            "-p",
            "",
            "--output-format",
            stream ? "stream-json" : "json"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("-m");
            args.Add(model);
        }

        var prompt = BuildPrompt(request, sandbox, out var usesJsonSchema, out var usesToolEnvelope);
        return new PreparedInvocation(args, prompt, model, usesJsonSchema, usesToolEnvelope);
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
        CliAttachmentSandbox sandbox,
        out bool usesJsonSchema,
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

        usesJsonSchema = request.Options?.ResponseSchema is JsonElement;
        usesToolEnvelope = !usesJsonSchema && request.Tools is { Count: > 0 };

        var sb = new StringBuilder();
        if (systemParts.Count > 0)
        {
            sb.AppendLine("System instructions:");
            sb.AppendLine(string.Join("\n\n", systemParts));
            sb.AppendLine();
        }

        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            AppendSchemaInstructions(sb, responseSchema, request.Options.ResponseSchemaName);
        }
        else if (usesToolEnvelope && request.Tools is { Count: > 0 })
        {
            sb.AppendLine("Available tools:");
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

            sb.AppendLine("Respond ONLY with valid JSON matching this envelope schema (populate tool_calls if invoking tools, otherwise populate text and leave tool_calls empty):");
            sb.AppendLine(ToolCallEnvelopeSchemaJson);
            sb.AppendLine();
        }
        else if (string.Equals(request.Options?.ResponseFormat, "json", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(request.Options?.ResponseFormat, "json_object", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("Respond ONLY with valid JSON.");
            sb.AppendLine();
        }

        if (sandbox.Files.Count > 0)
        {
            sb.Append("Attachments: ");
            sb.AppendLine(string.Join(" ", sandbox.Files.Select(static f => $"@{f.FileName}")));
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
            _logger.LogWarning("Gemini CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, err);
            throw new InvalidOperationException($"Gemini CLI exited with code {result.ExitCode}: {err}");
        }

        string? responseText = null;
        int? tokensIn = null;
        int? tokensOut = null;
        string? resolvedModel = requestedModel;
        string? errorMessage = null;

        if (TryParseJsonDocument(stdout, out var doc))
        {
            using (doc)
            {
                var root = doc.RootElement;
                if (TryExtractStreamError(root, out var err))
                {
                    errorMessage = err;
                }

                if (root.TryGetProperty("response", out var respEl) &&
                    respEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    responseText = respEl.ValueKind == JsonValueKind.String
                        ? respEl.GetString()
                        : respEl.GetRawText();
                }

                ExtractStats(root, ref tokensIn, ref tokensOut, ref resolvedModel);
            }
        }

        if (errorMessage is not null || (result.ExitCode != 0 && responseText is null))
        {
            var detail = errorMessage ?? (!string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardError.Trim() : stdout);
            _logger.LogWarning("Gemini CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, detail);
            throw new InvalidOperationException($"Gemini CLI failed: {detail}");
        }

        var finalText = responseText ?? stdout;
        if (usesJsonSchema || usesToolEnvelope)
        {
            finalText = UnwrapJsonFence(finalText);
        }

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

    private static void ExtractStats(
        JsonElement root,
        ref int? tokensIn,
        ref int? tokensOut,
        ref string? resolvedModel)
    {
        if (!root.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!stats.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var totalIn = 0;
        var totalOut = 0;
        var hasIn = false;
        var hasOut = false;

        foreach (var modelProp in models.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(resolvedModel))
            {
                resolvedModel = modelProp.Name;
            }

            if (modelProp.Value.ValueKind != JsonValueKind.Object ||
                !modelProp.Value.TryGetProperty("tokens", out var tokens) ||
                tokens.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGetInt(tokens, "input", out var inputCount) ||
                TryGetInt(tokens, "prompt", out inputCount))
            {
                totalIn += inputCount;
                hasIn = true;
            }

            if (TryGetInt(tokens, "candidates", out var outputCount) ||
                TryGetInt(tokens, "output", out outputCount))
            {
                totalOut += outputCount;
                hasOut = true;
            }
        }

        if (hasIn) tokensIn = totalIn;
        if (hasOut) tokensOut = totalOut;
    }

    private static bool TryGetInt(JsonElement obj, string propertyName, out int value)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    internal static string UnwrapJsonFence(string text) => ExtractJsonPayload(text);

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

    private static bool TryExtractStreamError(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("error", out var errEl) &&
            errEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (errEl.ValueKind == JsonValueKind.String)
            {
                error = errEl.GetString();
                return true;
            }

            if (errEl.ValueKind == JsonValueKind.Object &&
                errEl.TryGetProperty("message", out var msgEl) &&
                msgEl.ValueKind == JsonValueKind.String)
            {
                error = msgEl.GetString();
                return true;
            }

            error = errEl.GetRawText();
            return true;
        }

        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            string.Equals(typeEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            error = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()
                : root.GetRawText();
            return true;
        }

        error = null;
        return false;
    }

    private static bool TryExtractStreamText(JsonElement root, out string? text, out bool isCumulative)
    {
        isCumulative = false;
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var type = typeEl.GetString();
            if (string.Equals(type, "message", StringComparison.OrdinalIgnoreCase))
            {
                var role = root.TryGetProperty("role", out var roleEl) ? roleEl.GetString() : null;
                if (role is null || string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(role, "model", StringComparison.OrdinalIgnoreCase))
                {
                    var isDelta = root.TryGetProperty("delta", out var deltaFlag) && deltaFlag.ValueKind == JsonValueKind.True;
                    if (root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                    {
                        text = contentEl.GetString();
                        isCumulative = !isDelta;
                        return !string.IsNullOrEmpty(text);
                    }
                }
            }

            if (string.Equals(type, "result", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("response", out var respEl) &&
                respEl.ValueKind == JsonValueKind.String)
            {
                text = respEl.GetString();
                isCumulative = true;
                return !string.IsNullOrEmpty(text);
            }
        }

        if (root.TryGetProperty("response", out var topResp) && topResp.ValueKind == JsonValueKind.String)
        {
            text = topResp.GetString();
            isCumulative = true;
            return !string.IsNullOrEmpty(text);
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
