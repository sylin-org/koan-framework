using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core.Json;

namespace Koan.AI.Cli;

/// <summary>
/// Shared base class for sandboxed AI CLI adapters (<c>claude</c>, <c>codex</c>, <c>gemini</c>)
/// providing bounded concurrency, attachment sandboxing, curated model descriptors, and
/// JSON schema / tool-call envelope helpers.
/// </summary>
public abstract class CliAdapterBase : IChatAdapter, IDisposable
{
    protected const string HostToolEnvelopeSchemaJson = """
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

    protected const string HostToolBridgeSystemDirective =
        "RUNTIME TOOL BRIDGE: Native CLI/API tool_use blocks are disabled in this subprocess runtime (invoking native tools will fail with 'No such tool available'). " +
        "Host-managed data and domain actions are executed by the host application between turns. " +
        "When you need one or more host actions, respond ONLY with the JSON envelope populating \"tool_calls\" (you may batch multiple independent actions in a single turn; set each item's \"arguments_json\" to a JSON-serialized object string such as \"{}\") and set \"text\" to \"\". " +
        "Once [tool:...] results give you enough facts, return \"tool_calls\": [] and write your complete answer in \"text\".";

    private readonly SemaphoreSlim _concurrencyGate;
    private readonly ICliProcessRunner _processRunner;
    private int _disposed;

    protected CliAdapterBase(
        ICliProcessRunner? processRunner = null,
        int maxConcurrency = 2)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);
        _processRunner = processRunner ?? SystemCliProcessRunner.Instance;
        _concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string Type => Id;
    public virtual IAiModelManager? ModelManager => null;
    public abstract IReadOnlySet<string> Capabilities { get; }

    protected ICliProcessRunner ProcessRunner => _processRunner;

    public virtual bool CanServe(AiChatRequest request) => true;

    public virtual Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => Task.FromResult(GetCuratedModels());

    protected virtual IReadOnlyList<AiModelDescriptor> GetCuratedModels() => [];

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return await RunGatedAsync(async token =>
        {
            var attachments = AiAttachmentNormalizer.FromChatRequest(request);
            using var sandbox = new CliAttachmentSandbox(attachments);
            var response = await ExecuteCli(request, sandbox, _processRunner, token).ConfigureAwait(false);
            return response with { AdapterId = response.AdapterId ?? Id };
        }, ct).ConfigureAwait(false);
    }

    protected async Task<T> RunGatedAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    protected static bool TryDetectImageFormat(
        byte[] bytes,
        string? filePath,
        out ImageFormat format)
    {
        if (bytes.Length >= 4 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47)
        {
            format = ImageFormat.Png;
            return true;
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            format = ImageFormat.Jpeg;
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' &&
            bytes[10] == (byte)'B' &&
            bytes[11] == (byte)'P')
        {
            format = ImageFormat.WebP;
            return true;
        }

        var ext = Path.GetExtension(filePath ?? string.Empty);
        if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.Png;
            return true;
        }

        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.Jpeg;
            return true;
        }

        if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.WebP;
            return true;
        }

        format = ImageFormat.Png;
        return false;
    }

    public virtual async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var response = await Chat(request, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(response.Text))
        {
            yield return new AiChatChunk
            {
                DeltaText = response.Text,
                Index = 0,
                Model = response.Model,
                AdapterId = response.AdapterId ?? Id
            };
        }
    }

    protected abstract Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        ICliProcessRunner runner,
        CancellationToken ct);

    /// <summary>
    /// Formats conversation messages, sandboxed attachment references, JSON schema constraints,
    /// and tool-call envelope instructions into a deterministic prompt string for CLI stdin/args.
    /// </summary>
    protected static string BuildPromptText(
        AiChatRequest request,
        CliAttachmentSandbox? sandbox = null,
        bool includeToolEnvelope = true,
        bool includeSchemaInstructions = true)
    {
        var sb = new StringBuilder();

        foreach (var message in request.Messages)
        {
            if (string.IsNullOrWhiteSpace(message.Content) && (message.Parts is null || message.Parts.Count == 0))
            {
                continue;
            }

            var role = string.IsNullOrWhiteSpace(message.Role) ? "user" : message.Role.Trim().ToLowerInvariant();
            if (role == "tool")
            {
                sb.Append("[tool:");
                sb.Append(message.Name ?? message.ToolCallId ?? "result");
                sb.AppendLine("]");
                sb.AppendLine(message.Content);
                sb.AppendLine();
                continue;
            }

            if (message.Parts is { Count: > 0 })
            {
                var textParts = new List<string>();
                foreach (var part in message.Parts)
                {
                    if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(part.Text))
                    {
                        textParts.Add(part.Text);
                    }
                    else if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase) && part.Data is AiToolCall call)
                    {
                        textParts.Add($"[called tool {call.Name} with {call.ArgumentsJson}]");
                    }
                }

                var combined = textParts.Count > 0 ? string.Join("\n", textParts) : message.Content;
                if (!string.IsNullOrWhiteSpace(combined))
                {
                    sb.Append('[').Append(role).AppendLine("]");
                    sb.AppendLine(combined);
                    sb.AppendLine();
                }
            }
            else if (!string.IsNullOrWhiteSpace(message.Content))
            {
                sb.Append('[').Append(role).AppendLine("]");
                sb.AppendLine(message.Content);
                sb.AppendLine();
            }
        }

        if (sandbox is { Files.Count: > 0 })
        {
            sb.AppendLine("[attachments]");
            foreach (var file in sandbox.Files)
            {
                sb.Append("- ").Append(file.FileName).Append(" (").Append(file.MimeType).Append(", ").Append(file.SizeBytes).AppendLine(" bytes)");
            }
            sb.AppendLine();
        }

        if (includeToolEnvelope && request.Tools is { Count: > 0 } tools)
        {
            AppendToolEnvelopeInstructions(sb, tools);
        }

        if (includeSchemaInstructions && request.Options?.ResponseSchema is JsonElement schema)
        {
            AppendSchemaInstructions(sb, schema, request.Options.ResponseSchemaName);
        }

        return sb.ToString().Trim();
    }

    protected static void AppendSchemaInstructions(
        StringBuilder sb,
        JsonElement schema,
        string? schemaName = null)
    {
        sb.AppendLine("[output_schema]");
        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            sb.AppendLine($"Schema name: {schemaName}");
        }
        sb.AppendLine("Respond ONLY with valid JSON conforming to the following JSON Schema (no markdown fences or extra commentary):");
        sb.AppendLine(schema.GetRawText());
        sb.AppendLine();
    }

    protected static void AppendToolEnvelopeInstructions(
        StringBuilder sb,
        IReadOnlyList<AiToolDefinition> tools)
    {
        sb.AppendLine("[available_tools]");
        foreach (var tool in tools)
        {
            sb.Append("- ").Append(tool.Name);
            if (!string.IsNullOrWhiteSpace(tool.Description))
            {
                sb.Append(": ").Append(tool.Description);
            }
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(tool.ParametersSchema))
            {
                sb.Append("  parameters: ").AppendLine(tool.ParametersSchema);
            }
        }

        sb.AppendLine();
        sb.AppendLine("If you need to call one or more tools, respond ONLY with a JSON object in this exact shape:");
        sb.AppendLine("""{"tool_calls":[{"id":"call_1","name":"tool_name","arguments":{}}]}""");
        sb.AppendLine("Otherwise, respond directly with your final answer.");
        sb.AppendLine();
    }

    protected static void AppendHostToolsCatalog(
        StringBuilder sb,
        IReadOnlyList<AiToolDefinition> tools,
        bool includeInlineEnvelopeSchema = false)
    {
        sb.AppendLine("Host-managed actions (request via the JSON tool_calls array ONLY — NEVER invoke as native runtime tools):");
        foreach (var tool in tools)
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

        if (includeInlineEnvelopeSchema)
        {
            sb.AppendLine("Respond ONLY with valid JSON matching this envelope schema (populate tool_calls when requesting host actions, otherwise set tool_calls to [] and populate text):");
            sb.AppendLine(HostToolEnvelopeSchemaJson);
        }

        sb.AppendLine();
    }

    protected static string ExtractMessageContent(AiMessage message)
    {
        if (message.Parts is { Count: > 0 })
        {
            var sb = new StringBuilder();
            var hasTextPart = false;

            foreach (var part in message.Parts)
            {
                if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(part.Text))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(part.Text);
                    hasTextPart = true;
                }
                else if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    if (part.Data is AiToolCall call)
                    {
                        var args = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson;
                        sb.Append("[requested host action ").Append(call.Name).Append('(').Append(args).Append(")]");
                    }
                    else
                    {
                        var raw = string.IsNullOrWhiteSpace(part.Text) ? "{}" : part.Text;
                        sb.Append("[requested host action (").Append(raw).Append(")]");
                    }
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

            if (!hasTextPart && !string.IsNullOrWhiteSpace(message.Content))
            {
                sb.Insert(0, message.Content + Environment.NewLine);
            }

            if (sb.Length > 0)
            {
                return sb.ToString();
            }
        }

        return message.Content ?? string.Empty;
    }

    protected static bool TryParseHostToolEnvelope(
        string text,
        out string responseText,
        out IReadOnlyList<AiToolCall>? toolCalls)
    {
        try
        {
            var candidate = ExtractJsonPayload(text);
            if (string.IsNullOrWhiteSpace(candidate) || !candidate.StartsWith('{'))
            {
                responseText = text;
                toolCalls = null;
                return false;
            }

            using var doc = JsonDocument.Parse(candidate);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                responseText = text;
                toolCalls = null;
                return false;
            }

            var hasToolCallsProp = TryGetPropertyCaseInsensitive(doc.RootElement, "tool_calls", out var callsEl);
            var hasTextProp = TryGetPropertyCaseInsensitive(doc.RootElement, "text", out var textEl);
            if (!hasToolCallsProp && !hasTextProp)
            {
                responseText = text;
                toolCalls = null;
                return false;
            }

            var parsedCalls = new List<AiToolCall>();
            if (hasToolCallsProp && callsEl.ValueKind == JsonValueKind.Array)
            {
                var idx = 0;
                foreach (var callEl in callsEl.EnumerateArray())
                {
                    if (callEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var name = TryGetPropertyCaseInsensitive(callEl, "name", out var nameEl) &&
                               nameEl.ValueKind == JsonValueKind.String
                        ? nameEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var id = TryGetPropertyCaseInsensitive(callEl, "id", out var idEl) &&
                             idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;

                    var argsJson = "{}";
                    if (TryGetPropertyCaseInsensitive(callEl, "arguments_json", out var argsJsonEl))
                    {
                        argsJson = NormalizeArgumentsJson(argsJsonEl);
                    }
                    else if (TryGetPropertyCaseInsensitive(callEl, "arguments", out var argsObjEl))
                    {
                        argsJson = NormalizeArgumentsJson(argsObjEl);
                    }

                    ++idx;
                    parsedCalls.Add(new AiToolCall
                    {
                        Id = string.IsNullOrWhiteSpace(id) ? $"call_{idx}" : id,
                        Name = name,
                        ArgumentsJson = argsJson
                    });
                }
            }

            responseText = hasTextProp && textEl.ValueKind == JsonValueKind.String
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

    private static string NormalizeArgumentsJson(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "{}",
        JsonValueKind.String => string.IsNullOrWhiteSpace(element.GetString()) ? "{}" : element.GetString()!,
        _ => element.GetRawText()
    };

    /// <summary>
    /// Extracts JSON from raw CLI stdout, stripping markdown fences or surrounding prose when present.
    /// </summary>
    protected static string ExtractJsonPayload(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        var cleaned = AiShape.StripCodeFences(rawText);
        if (cleaned.StartsWith('{') || cleaned.StartsWith('['))
        {
            return cleaned;
        }

        var firstBrace = cleaned.IndexOf('{');
        var lastBrace = cleaned.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            return cleaned[firstBrace..(lastBrace + 1)].Trim();
        }

        return cleaned;
    }

    /// <summary>
    /// Attempts to parse a CLI model response containing a JSON <c>tool_calls</c> envelope.
    /// </summary>
    protected static bool TryParseToolCallsEnvelope(
        string rawText,
        out IReadOnlyList<AiToolCall> toolCalls,
        out string? assistantText)
    {
        toolCalls = [];
        assistantText = null;

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        var candidate = ExtractJsonPayload(rawText);
        if (string.IsNullOrWhiteSpace(candidate) || !candidate.StartsWith('{'))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(candidate);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!TryGetPropertyCaseInsensitive(doc.RootElement, "tool_calls", out var callsProp) ||
                callsProp.ValueKind != JsonValueKind.Array ||
                callsProp.GetArrayLength() == 0)
            {
                return false;
            }

            if (TryGetPropertyCaseInsensitive(doc.RootElement, "text", out var textProp) &&
                textProp.ValueKind == JsonValueKind.String)
            {
                assistantText = textProp.GetString();
            }

            var parsed = new List<AiToolCall>();
            var index = 1;
            foreach (var item in callsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? name = null;
                if (TryGetPropertyCaseInsensitive(item, "name", out var nameProp) &&
                    nameProp.ValueKind == JsonValueKind.String)
                {
                    name = nameProp.GetString();
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string? id = null;
                if (TryGetPropertyCaseInsensitive(item, "id", out var idProp) &&
                    idProp.ValueKind == JsonValueKind.String)
                {
                    id = idProp.GetString();
                }

                var argsJson = "{}";
                if (TryGetPropertyCaseInsensitive(item, "arguments", out var argsProp))
                {
                    argsJson = argsProp.ValueKind switch
                    {
                        JsonValueKind.Null or JsonValueKind.Undefined => "{}",
                        JsonValueKind.String => argsProp.GetString() ?? "{}",
                        _ => argsProp.GetRawText()
                    };
                }

                parsed.Add(new AiToolCall
                {
                    Id = string.IsNullOrWhiteSpace(id) ? $"call_{index}" : id,
                    Name = name,
                    ArgumentsJson = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson
                });
                index++;
            }

            if (parsed.Count == 0)
            {
                return false;
            }

            toolCalls = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _concurrencyGate.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
