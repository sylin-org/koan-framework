using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic;

internal sealed class AnthropicAdapter : IChatAdapter, IAiSourceInspector, IDisposable
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly IReadOnlySet<string> SupportedCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Vision,
            AiCapability.PdfIn,
            AiCapability.JsonSchema,
            AiCapability.Tools,
            AiCapability.Streaming,
            AiCapability.ModelList
        };

    private readonly HttpClient _http;
    private readonly ILogger<AnthropicAdapter> _logger;
    private readonly AnthropicOptions _options;
    private readonly AiRetryOptions _retry;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, HttpClient> _endpointClients =
        new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    public AnthropicAdapter(
        HttpClient http,
        ILogger<AnthropicAdapter> logger,
        AnthropicOptions? options = null)
        : this(http, logger, options, new AiRetryOptions(), TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates the adapter with the host's transient-retry policy and clock, which per-endpoint clients
    /// (<see cref="AiChatRequest.InternalConnectionString"/>) are built with.
    /// </summary>
    internal AnthropicAdapter(
        HttpClient http,
        ILogger<AnthropicAdapter> logger,
        AnthropicOptions? options,
        AiRetryOptions retry,
        TimeProvider timeProvider)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new AnthropicOptions();
        _retry = retry ?? throw new ArgumentNullException(nameof(retry));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        if (_http.BaseAddress is null &&
            Uri.TryCreate(NormalizeBase(_options.BaseUrl), UriKind.Absolute, out var configuredBase))
        {
            _http.BaseAddress = configuredBase;
        }
    }

    public string Id => Constants.Adapter.Type;
    public string Name => "Anthropic AI Provider";
    public string Type => Constants.Adapter.Type;
    public IAiModelManager? ModelManager => null;
    public IReadOnlySet<string> Capabilities => SupportedCapabilities;

    public bool CanServe(AiChatRequest request) => true;

    internal void SetDefaultEndpoint(Uri? endpoint)
    {
        if (endpoint is null) return;
        var normalized = new Uri(NormalizeBase(endpoint.ToString()), UriKind.Absolute);
        if (_http.BaseAddress is null || !_http.BaseAddress.Equals(normalized))
        {
            _http.BaseAddress = normalized;
        }
    }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model);
        var isStructuredOutput = request.Options?.ResponseSchema is JsonElement;
        var payload = BuildMessagesPayload(request, model, stream: false);

        using var message = new HttpRequestMessage(HttpMethod.Post, BuildUri(httpClient, Constants.Adapter.MessagesPath))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        AttachHeaders(message);

        using var response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var failure = AiProviderFailure.Create(response, Id, Constants.Adapter.SetupHint, body);
            LogFailure(Constants.Logging.MessagesOperation, failure);
            throw failure;
        }

        var doc = JsonSerializer.Deserialize<MessagesResponse>(body, WireJsonOptions)
            ?? throw new InvalidOperationException("Anthropic returned an empty response.");

        if (isStructuredOutput)
        {
            EnsureStructuredOutputComplete(doc.stop_reason);
        }

        // Native structured output returns the JSON as ordinary text content, so the text and any REAL tool calls are
        // read the same way whether or not a ResponseSchema was requested.
        var blocks = doc.content ?? [];
        var text = ExtractTextContent(blocks);
        IReadOnlyList<AiToolCall>? toolCalls = null;
        var parsedToolCalls = blocks
            .Where(static b => string.Equals(b.type, "tool_use", StringComparison.OrdinalIgnoreCase))
            .Select(MapToolUseBlock)
            .ToArray();

        if (parsedToolCalls.Length > 0)
        {
            toolCalls = parsedToolCalls;
        }

        return new AiChatResponse
        {
            Text = text,
            FinishReason = doc.stop_reason,
            TokensIn = doc.usage?.input_tokens,
            TokensOut = doc.usage?.output_tokens,
            Model = doc.model ?? model,
            AdapterId = Id,
            ToolCalls = toolCalls
        };
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model);
        var isStructuredOutput = request.Options?.ResponseSchema is JsonElement;
        var payload = BuildMessagesPayload(request, model, stream: true);

        using var message = new HttpRequestMessage(HttpMethod.Post, BuildUri(httpClient, Constants.Adapter.MessagesPath))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        AttachHeaders(message);

        using var response = await httpClient
            .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var failure = await AiProviderFailure.Create(response, Id, Constants.Adapter.SetupHint, ct).ConfigureAwait(false);
            LogFailure(Constants.Logging.StreamOperation, failure);
            throw failure;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var index = 0;
        var currentModel = model;
        var reportedTokensOut = 0;
        string? eventName = null;
        string? stopReason = null;

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                if (isStructuredOutput)
                {
                    EnsureStructuredOutputComplete(stopReason);
                }

                yield break;
            }

            if (line.Length == 0)
            {
                // A blank line ends one server-sent event; its event name does not carry over.
                eventName = null;
                continue;
            }

            if (line.StartsWith(Constants.Sse.EventField, StringComparison.OrdinalIgnoreCase))
            {
                eventName = line[Constants.Sse.EventField.Length..].Trim();
                continue;
            }

            if (!line.StartsWith(Constants.Sse.DataField, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = line[Constants.Sse.DataField.Length..].Trim();
            if (string.IsNullOrWhiteSpace(data))
            {
                continue;
            }

            // An error after the 200 (for example overloaded_error) arrives as "event: error"; it must surface as the
            // shared provider failure instead of ending the stream silently.
            if (AiProviderFailure.TryCreateFromStreamEvent(Id, Constants.Adapter.SetupHint, eventName, data, out var streamFailure))
            {
                LogFailure(Constants.Logging.StreamOperation, streamFailure);
                throw streamFailure;
            }

            StreamEventWire? evt = null;
            try
            {
                evt = JsonSerializer.Deserialize<StreamEventWire>(data, WireJsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Skipped a malformed Anthropic stream event.");
            }

            if (evt is null)
            {
                continue;
            }

            if (string.Equals(evt.type, "message_start", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(evt.message?.model))
            {
                currentModel = evt.message.model;
                continue;
            }

            if (string.Equals(evt.type, "message_delta", StringComparison.OrdinalIgnoreCase) &&
                evt.delta?.stop_reason is { Length: > 0 } reportedStopReason)
            {
                stopReason = reportedStopReason;
            }

            // message_delta carries the cumulative output token count; report the increment on a text-free chunk so
            // the sum of TokensOutInc over the stream equals the provider's output usage.
            if (string.Equals(evt.type, "message_delta", StringComparison.OrdinalIgnoreCase) &&
                evt.usage?.output_tokens is int cumulativeOut &&
                cumulativeOut > reportedTokensOut)
            {
                var increment = cumulativeOut - reportedTokensOut;
                reportedTokensOut = cumulativeOut;
                yield return new AiChatChunk
                {
                    Index = index++,
                    Model = currentModel,
                    AdapterId = Id,
                    TokensOutInc = increment
                };
                continue;
            }

            if (string.Equals(evt.type, "content_block_delta", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(evt.delta?.type, "text_delta", StringComparison.OrdinalIgnoreCase) &&
                evt.delta?.text is { Length: > 0 } deltaText)
            {
                yield return new AiChatChunk
                {
                    DeltaText = deltaText,
                    Index = index++,
                    Model = currentModel,
                    AdapterId = Id
                };
                continue;
            }

            if (string.Equals(evt.type, "message_stop", StringComparison.OrdinalIgnoreCase))
            {
                // The text deltas of a refused or truncated structured answer were already yielded; ending the stream
                // with the corrective failure keeps the caller from treating that partial JSON as a result.
                if (isStructuredOutput)
                {
                    EnsureStructuredOutputComplete(stopReason);
                }

                yield break;
            }
        }
    }

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => ListModels(GetHttpClientForRequest(null), ct);

    public async Task<AiSourceInspection> InspectAsync(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        try
        {
            var models = await ListModels(GetHttpClientForRequest(candidate.Endpoint), ct).ConfigureAwait(false);
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Models = models.Select(static m => m.Name).Where(static name => name.Length > 0).ToArray(),
                ModelsAvailable = true,
                Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = false,
                Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase),
                Detail = ex.Message
            };
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var client in _endpointClients.Values) client.Dispose();
        _endpointClients.Clear();
        _http.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<IReadOnlyList<AiModelDescriptor>> ListModels(HttpClient httpClient, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, BuildUri(httpClient, Constants.Adapter.ModelsPath));
        AttachHeaders(message);

        using var response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var failure = await AiProviderFailure.Create(response, Id, Constants.Adapter.SetupHint, ct).ConfigureAwait(false);
            LogFailure(Constants.Logging.ModelsOperation, failure);
            throw failure;
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonSerializer.Deserialize<ModelsResponse>(body, WireJsonOptions);
        if (doc?.data is null)
        {
            return [];
        }

        return doc.data.Select(m => new AiModelDescriptor
        {
            Name = m.id ?? "",
            Family = m.display_name,
            AdapterId = Id,
            AdapterType = Type
        }).ToList();
    }

    private string BuildMessagesPayload(AiChatRequest request, string model, bool stream)
    {
        var systemBlocks = new List<Dictionary<string, object?>>();
        var conversationTurns = new List<(string Role, List<Dictionary<string, object?>> Blocks)>();

        foreach (var msg in request.Messages)
        {
            if (msg.Role.Equals("system", StringComparison.OrdinalIgnoreCase))
            {
                var systemText = ExtractSystemText(msg);
                if (!string.IsNullOrWhiteSpace(systemText))
                {
                    var sysBlock = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "text",
                        ["text"] = systemText
                    };

                    if (_options.EnablePromptCaching && systemText.Length >= Constants.Defaults.PromptCacheMinLength)
                    {
                        sysBlock["cache_control"] = new { type = "ephemeral" };
                    }

                    systemBlocks.Add(sysBlock);
                }

                continue;
            }

            var (role, blocks) = MapConversationMessage(msg);
            if (blocks.Count == 0)
            {
                continue;
            }

            // Coalesce consecutive turns of the same role (required when multiple tool_result
            // messages follow an assistant tool_use message).
            if (conversationTurns.Count > 0 &&
                string.Equals(conversationTurns[^1].Role, role, StringComparison.Ordinal))
            {
                conversationTurns[^1].Blocks.AddRange(blocks);
            }
            else
            {
                conversationTurns.Add((role, blocks));
            }
        }

        var maxTokens = request.Options?.MaxOutputTokens ?? _options.DefaultMaxTokens;
        if (maxTokens <= 0)
        {
            maxTokens = Constants.Defaults.DefaultMaxTokens;
        }

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["messages"] = conversationTurns.Select(static turn => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["role"] = turn.Role,
                ["content"] = turn.Blocks
            }).ToArray()
        };

        if (stream)
        {
            payload["stream"] = true;
        }

        if (systemBlocks.Count > 0)
        {
            payload["system"] = systemBlocks;
        }

        var tools = new List<Dictionary<string, object?>>();
        if (request.Tools is { Count: > 0 })
        {
            foreach (var tool in request.Tools)
            {
                tools.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? "",
                    ["input_schema"] = ParseSchemaElement(tool.ParametersSchema)
                });
            }
        }

        var options = request.Options;
        if (options is not null)
        {
            if (options.Temperature is double temperature)
            {
                payload[Constants.Thinking.TemperatureField] = temperature;
            }

            if (options.TopP is double topP)
            {
                payload[Constants.Thinking.TopPField] = topP;
            }

            if (options.Stop is { Length: > 0 } stop)
            {
                payload["stop_sequences"] = stop;
            }

            if (options.Think != false &&
                (options.ThinkingBudgetTokens is > 0 || options.Think == true))
            {
                var budgetTokens = options.ThinkingBudgetTokens is int explicitBudget && explicitBudget > 0
                    ? explicitBudget
                    : Constants.Thinking.DefaultBudgetTokens;

                payload[Constants.Thinking.ThinkingField] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [Constants.Thinking.TypeField] = Constants.Thinking.EnabledType,
                    [Constants.Thinking.BudgetTokensField] = budgetTokens
                };
            }

            // Native structured output: the schema rides in output_config.format and the model answers with the JSON
            // as ordinary text. No tool is synthesized and tool_choice is never forced, so real tools and thinking
            // compose with it.
            if (options.ResponseSchema is JsonElement || options.Effort is not null)
            {
                var outputConfig = new Dictionary<string, object?>(StringComparer.Ordinal);
                if (options.ResponseSchema is JsonElement schemaElement)
                {
                    outputConfig[Constants.StructuredOutput.FormatField] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        [Constants.StructuredOutput.TypeField] = Constants.StructuredOutput.JsonSchemaFormat,
                        [Constants.StructuredOutput.SchemaField] = PrepareStructuredOutputSchema(schemaElement)
                    };
                }

                if (options.Effort is AiReasoningEffort effort)
                {
                    outputConfig[Constants.Thinking.EffortField] = MapReasoningEffort(effort);
                }

                payload[Constants.StructuredOutput.OutputConfigField] = outputConfig;
            }

            if (options.VendorOptions is { Count: > 0 } vendorOptions)
            {
                foreach (var kvp in vendorOptions)
                {
                    if (kvp.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    {
                        payload.Remove(kvp.Key);
                        continue;
                    }

                    // A vendor output_config (for example { "effort": "low" }) merges with the structured-output format
                    // instead of silently discarding it; a vendor member of the same name still wins.
                    if (string.Equals(kvp.Key, Constants.StructuredOutput.OutputConfigField, StringComparison.Ordinal) &&
                        kvp.Value.ValueKind == JsonValueKind.Object &&
                        payload.TryGetValue(kvp.Key, out var existing) &&
                        existing is Dictionary<string, object?> outputConfig)
                    {
                        foreach (var member in kvp.Value.EnumerateObject())
                        {
                            outputConfig[member.Name] = member.Value;
                        }

                        continue;
                    }

                    payload[kvp.Key] = kvp.Value;
                }
            }

            // Claude 4.6 models and active extended thinking reject temperature/top_p with HTTP 400; omit
            // mapped sampling parameters unless the caller explicitly supplied them in VendorOptions.
            if (IsThinkingActive(payload) || IsSamplingRestrictedModel(model))
            {
                if (!HasVendorOption(options.VendorOptions, Constants.Thinking.TemperatureField))
                {
                    payload.Remove(Constants.Thinking.TemperatureField);
                }

                if (!HasVendorOption(options.VendorOptions, Constants.Thinking.TopPField))
                {
                    payload.Remove(Constants.Thinking.TopPField);
                }
            }
        }

        if (tools.Count > 0)
        {
            payload["tools"] = tools;
        }

        return JsonSerializer.Serialize(payload, WireJsonOptions);
    }

    private static string MapReasoningEffort(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal or AiReasoningEffort.Low => "low",
        AiReasoningEffort.Medium => "medium",
        AiReasoningEffort.High => "high",
        AiReasoningEffort.Max => "max",
        _ => "medium"
    };

    private static bool IsThinkingActive(Dictionary<string, object?> payload)
    {
        if (!payload.TryGetValue(Constants.Thinking.ThinkingField, out var thinking) || thinking is null)
        {
            return false;
        }

        if (thinking is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (element.TryGetProperty(Constants.Thinking.TypeField, out var typeProp) &&
                typeProp.ValueKind == JsonValueKind.String &&
                string.Equals(typeProp.GetString(), Constants.Thinking.DisabledType, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        return true;
    }

    private static bool IsSamplingRestrictedModel(string model)
    {
        foreach (var prefix in Constants.Thinking.SamplingRestrictedModelPrefixes)
        {
            if (model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasVendorOption(IDictionary<string, JsonElement>? vendorOptions, string key) =>
        vendorOptions is { Count: > 0 } &&
        vendorOptions.Keys.Any(k => string.Equals(k, key, StringComparison.Ordinal));

    private static string ExtractSystemText(AiMessage message)
    {
        if (message.Parts is { Count: > 0 })
        {
            var joined = string.Concat(message.Parts
                .Where(static p => p.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && p.Text is not null)
                .Select(static p => p.Text));
            if (!string.IsNullOrWhiteSpace(joined))
            {
                return joined;
            }
        }

        return message.Content ?? "";
    }

    private static (string Role, List<Dictionary<string, object?>> Blocks) MapConversationMessage(AiMessage message)
    {
        var blocks = new List<Dictionary<string, object?>>();

        if (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Parts is { Count: > 0 })
            {
                foreach (var part in message.Parts)
                {
                    if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                    {
                        blocks.Add(BuildToolResultBlock(
                            message.ToolCallId ?? message.Name ?? "",
                            part.Text ?? SerializePartData(part.Data) ?? message.Content ?? ""));
                    }
                }
            }

            if (blocks.Count == 0)
            {
                blocks.Add(BuildToolResultBlock(
                    message.ToolCallId ?? message.Name ?? "",
                    message.Content ?? ""));
            }

            return ("user", blocks);
        }

        var role = message.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
            ? "assistant"
            : "user";

        if (message.Parts is { Count: > 0 })
        {
            foreach (var part in message.Parts)
            {
                var mapped = MapContentPart(part, message);
                if (mapped is not null)
                {
                    blocks.Add(mapped);
                }
            }
        }

        if (blocks.Count == 0)
        {
            blocks.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "text",
                ["text"] = message.Content ?? ""
            });
        }

        return (role, blocks);
    }

    private static Dictionary<string, object?>? MapContentPart(AiMessagePart part, AiMessage parent)
    {
        if (part.Data is AiAttachment attachment)
        {
            return MapAttachment(attachment);
        }

        if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "text",
                ["text"] = part.Text ?? ""
            };
        }

        if (part.Type.Equals("image", StringComparison.OrdinalIgnoreCase) ||
            (IsAttachmentContainerType(part.Type) &&
             part.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true))
        {
            var source = ResolveImageSource(part);
            if (source is not null)
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "image",
                    ["source"] = source
                };
            }

            return null;
        }

        if (part.Type.Equals("pdf", StringComparison.OrdinalIgnoreCase) ||
            (IsAttachmentContainerType(part.Type) &&
             string.Equals(part.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase)))
        {
            var base64 = ResolveBase64Data(part);
            if (!string.IsNullOrWhiteSpace(base64))
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "document",
                    ["source"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "base64",
                        ["media_type"] = "application/pdf",
                        ["data"] = base64
                    }
                };
            }

            return null;
        }

        if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
        {
            var toolCall = TryReadToolCall(part);
            if (toolCall is not null)
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "tool_use",
                    ["id"] = toolCall.Id ?? toolCall.Name,
                    ["name"] = toolCall.Name,
                    ["input"] = ParseSchemaElement(toolCall.ArgumentsJson)
                };
            }

            return null;
        }

        if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
        {
            return BuildToolResultBlock(
                parent.ToolCallId ?? parent.Name ?? "",
                part.Text ?? SerializePartData(part.Data) ?? "");
        }

        if (IsAttachmentContainerType(part.Type) && TryResolveTextAttachment(part, out var attachmentText))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "text",
                ["text"] = attachmentText
            };
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "text",
            ["text"] = part.Text ?? ""
        };
    }

    private static Dictionary<string, object?> MapAttachment(AiAttachment attachment)
    {
        var mime = string.IsNullOrWhiteSpace(attachment.MimeType) ? "application/octet-stream" : attachment.MimeType.Trim();
        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "image",
                ["source"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "base64",
                    ["media_type"] = mime,
                    ["data"] = Convert.ToBase64String(attachment.Data)
                }
            };
        }

        if (string.Equals(mime, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "document",
                ["source"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "base64",
                    ["media_type"] = "application/pdf",
                    ["data"] = Convert.ToBase64String(attachment.Data)
                }
            };
        }

        var text = Encoding.UTF8.GetString(attachment.Data);
        var formatted = !string.IsNullOrWhiteSpace(attachment.FileName)
            ? $"--- {attachment.FileName} ---\n{text}"
            : text;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "text",
            ["text"] = formatted
        };
    }

    private static bool IsAttachmentContainerType(string type) =>
        type.Equals("data", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("file", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("binary", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("attachment", StringComparison.OrdinalIgnoreCase);

    private static bool TryResolveTextAttachment(AiMessagePart part, out string text)
    {
        string? decoded = part.Data switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
            string str => str,
            _ => null
        };

        if (decoded is null)
        {
            text = "";
            return false;
        }

        var label = !string.IsNullOrWhiteSpace(part.FileName) ? part.FileName : part.Text;
        text = !string.IsNullOrWhiteSpace(label)
            ? $"--- {label} ---\n{decoded}"
            : decoded;
        return true;
    }

    private static Dictionary<string, object?> BuildToolResultBlock(string toolUseId, string content) =>
        new(StringComparer.Ordinal)
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = toolUseId,
            ["content"] = content
        };

    private static Dictionary<string, object?>? ResolveImageSource(AiMessagePart part)
    {
        var defaultMime = string.IsNullOrWhiteSpace(part.MimeType) ? "image/jpeg" : part.MimeType.Trim();

        if (part.Data is byte[] bytes)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "base64",
                ["media_type"] = defaultMime,
                ["data"] = Convert.ToBase64String(bytes)
            };
        }

        if (part.Data is ReadOnlyMemory<byte> memory)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "base64",
                ["media_type"] = defaultMime,
                ["data"] = Convert.ToBase64String(memory.Span)
            };
        }

        if (part.Data is string str && !string.IsNullOrWhiteSpace(str))
        {
            if (str.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                str.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "url",
                    ["url"] = str
                };
            }

            if (TryParseDataUri(str, out var parsedMime, out var parsedBase64))
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "base64",
                    ["media_type"] = parsedMime ?? defaultMime,
                    ["data"] = parsedBase64
                };
            }

            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "base64",
                ["media_type"] = defaultMime,
                ["data"] = str
            };
        }

        return null;
    }

    private static string? ResolveBase64Data(AiMessagePart part)
    {
        if (part.Data is byte[] bytes)
        {
            return Convert.ToBase64String(bytes);
        }

        if (part.Data is ReadOnlyMemory<byte> memory)
        {
            return Convert.ToBase64String(memory.Span);
        }

        if (part.Data is string str && !string.IsNullOrWhiteSpace(str))
        {
            return TryParseDataUri(str, out _, out var parsedBase64) ? parsedBase64 : str;
        }

        return null;
    }

    private static bool TryParseDataUri(string value, out string? mimeType, out string base64)
    {
        mimeType = null;
        base64 = value;
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var commaIndex = value.IndexOf(',');
        if (commaIndex < 0)
        {
            return false;
        }

        var header = value[5..commaIndex];
        var semiIndex = header.IndexOf(';');
        mimeType = semiIndex >= 0 ? header[..semiIndex] : header;
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            mimeType = null;
        }

        base64 = value[(commaIndex + 1)..];
        return true;
    }

    private static AiToolCall? TryReadToolCall(AiMessagePart part)
    {
        if (part.Data is AiToolCall direct)
        {
            return direct;
        }

        if (part.Data is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            return element.Deserialize<AiToolCall>(WireJsonOptions);
        }

        return null;
    }

    private static string? SerializePartData(object? data) => data switch
    {
        null => null,
        string s => s,
        JsonElement el => el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText(),
        _ => JsonSerializer.Serialize(data, data.GetType(), WireJsonOptions)
    };

    private static JsonElement ParseSchemaElement(string? schema)
    {
        if (string.IsNullOrWhiteSpace(schema))
        {
            using var emptyDoc = JsonDocument.Parse("{}");
            return emptyDoc.RootElement.Clone();
        }

        using var doc = JsonDocument.Parse(schema);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Copies <paramref name="schema"/> for <c>output_config.format.schema</c>, applying the one transformation
    /// Anthropic's structured-outputs contract requires: every object schema states <c>additionalProperties: false</c>.
    /// An object that already declares <c>additionalProperties: false</c> keeps it. Any other explicit
    /// <c>additionalProperties</c> value (a subschema, as <see cref="System.Text.Json.Schema.JsonSchemaExporter"/> emits for a
    /// dictionary-typed member, or <c>true</c>) is unsupported by the API, so it is rejected before the request is sent with
    /// an <see cref="InvalidOperationException"/> naming the schema location, instead of an opaque provider 400. No other
    /// keyword is stripped or rewritten.
    /// </summary>
    private static JsonNode? PrepareStructuredOutputSchema(JsonElement schema)
    {
        var node = JsonNode.Parse(schema.GetRawText());
        CloseObjectSchemas(node, Constants.StructuredOutput.SchemaRootPointer);
        return node;
    }

    private static void CloseObjectSchemas(JsonNode? node, string pointer)
    {
        if (node is not JsonObject schema)
        {
            return;
        }

        if (schema.TryGetPropertyValue(Constants.StructuredOutput.AdditionalPropertiesKeyword, out var additional))
        {
            if (!IsFalse(additional))
            {
                throw new InvalidOperationException(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    Constants.StructuredOutput.OpenObjectMessage,
                    pointer));
            }
        }
        else if (IsObjectSchema(schema))
        {
            schema[Constants.StructuredOutput.AdditionalPropertiesKeyword] = false;
        }

        foreach (var keyword in Constants.StructuredOutput.SchemaMapKeywords)
        {
            if (schema.TryGetPropertyValue(keyword, out var map) && map is JsonObject members)
            {
                foreach (var member in members)
                {
                    CloseObjectSchemas(member.Value, ChildPointer(pointer, keyword, member.Key));
                }
            }
        }

        foreach (var keyword in Constants.StructuredOutput.SubschemaKeywords)
        {
            if (!schema.TryGetPropertyValue(keyword, out var child))
            {
                continue;
            }

            if (child is JsonArray list)
            {
                for (var index = 0; index < list.Count; index++)
                {
                    CloseObjectSchemas(list[index], ChildPointer(pointer, keyword,
                        index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
            else
            {
                CloseObjectSchemas(child, ChildPointer(pointer, keyword));
            }
        }
    }

    private static bool IsFalse(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;

    /// <summary>Appends RFC 6901 JSON Pointer reference tokens (<c>~</c> to <c>~0</c>, <c>/</c> to <c>~1</c>).</summary>
    private static string ChildPointer(string pointer, params string[] tokens)
    {
        var builder = new StringBuilder(pointer);
        foreach (var token in tokens)
        {
            builder.Append('/').Append(token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal));
        }

        return builder.ToString();
    }

    private static bool IsObjectSchema(JsonObject schema)
    {
        if (schema.ContainsKey(Constants.StructuredOutput.PropertiesKeyword))
        {
            return true;
        }

        if (!schema.TryGetPropertyValue(Constants.StructuredOutput.TypeKeyword, out var type))
        {
            return false;
        }

        return type switch
        {
            JsonValue single => single.TryGetValue<string>(out var name) &&
                                string.Equals(name, Constants.StructuredOutput.ObjectType, StringComparison.Ordinal),
            JsonArray union => union.Any(static entry => entry is JsonValue value &&
                                                         value.TryGetValue<string>(out var name) &&
                                                         string.Equals(name, Constants.StructuredOutput.ObjectType, StringComparison.Ordinal)),
            _ => false
        };
    }

    /// <summary>
    /// A structured-output answer that stopped on <c>refusal</c>, <c>max_tokens</c> or
    /// <c>model_context_window_exceeded</c> may not match the schema
    /// (Anthropic: "the output might not match your schema"), so it is a corrective failure, not a result. Like the
    /// parse failures of <c>Ai.Chat&lt;T&gt;</c> and <c>Ai.Understand&lt;T&gt;</c> it is an
    /// <see cref="InvalidOperationException"/>; its message never carries the model's text.
    /// </summary>
    private void EnsureStructuredOutputComplete(string? stopReason)
    {
        string? correction = null;
        if (string.Equals(stopReason, Constants.StopReasons.Refusal, StringComparison.OrdinalIgnoreCase))
        {
            correction = Constants.StructuredOutput.RefusalMessage;
        }
        else if (string.Equals(stopReason, Constants.StopReasons.MaxTokens, StringComparison.OrdinalIgnoreCase))
        {
            correction = Constants.StructuredOutput.TruncatedMessage;
        }
        else if (string.Equals(stopReason, Constants.StopReasons.ModelContextWindowExceeded, StringComparison.OrdinalIgnoreCase))
        {
            correction = Constants.StructuredOutput.ContextWindowExceededMessage;
        }

        if (correction is null)
        {
            return;
        }

        _logger.LogWarning("Anthropic structured output stopped with {StopReason}; no result was returned.", stopReason);
        throw new InvalidOperationException(correction);
    }

    private static string ExtractTextContent(IEnumerable<ContentBlockWire> blocks) =>
        string.Concat(blocks
            .Where(static b => string.Equals(b.type, "text", StringComparison.OrdinalIgnoreCase) && b.text is not null)
            .Select(static b => b.text));

    private static AiToolCall MapToolUseBlock(ContentBlockWire block)
    {
        var argsJson = block.input switch
        {
            null => "{}",
            { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => "{}",
            { ValueKind: JsonValueKind.String } str => str.GetString() ?? "{}",
            { } element => element.GetRawText()
        };

        return new AiToolCall
        {
            Id = block.id,
            Name = block.name ?? "",
            ArgumentsJson = argsJson
        };
    }

    private HttpClient GetHttpClientForRequest(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var endpoint = NormalizeBase(connectionString);
            if (_http.BaseAddress is not null &&
                string.Equals(
                    NormalizeBase(_http.BaseAddress.ToString()),
                    endpoint,
                    StringComparison.OrdinalIgnoreCase))
            {
                return _http;
            }

            var timeoutSeconds = _options.RequestTimeoutSeconds > 0
                ? _options.RequestTimeoutSeconds
                : Constants.Defaults.RequestTimeoutSeconds;

            return _endpointClients.GetOrAdd(endpoint, value => AiHttpClientFactory.Create(
                _retry,
                _timeProvider,
                TimeSpan.FromSeconds(timeoutSeconds),
                new Uri(value, UriKind.Absolute)));
        }

        return _http;
    }

    /// <summary>
    /// Logs a provider failure by status and redacted vendor code only: never the upstream body, a header, or a
    /// credential.
    /// </summary>
    private void LogFailure(string operation, AiProviderException failure)
        => _logger.LogWarning(
            "Anthropic {Operation} failed: {Kind} (HTTP {Status}, code {ErrorCode}, attempts {Attempts}).",
            operation,
            failure.Kind,
            (int?)failure.StatusCode,
            failure.ProviderErrorCode,
            failure.Attempts);

    private Uri BuildUri(HttpClient client, string relativePath)
    {
        var rawBase = client.BaseAddress?.ToString()
            ?? (!string.IsNullOrWhiteSpace(_options.BaseUrl) ? _options.BaseUrl : Constants.Defaults.BaseUrl);
        var normalizedBase = NormalizeBase(rawBase);
        return new Uri($"{normalizedBase}/{relativePath.TrimStart('/')}", UriKind.Absolute);
    }

    private static string NormalizeBase(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^3].TrimEnd('/');
        }

        return trimmed;
    }

    private void AttachHeaders(HttpRequestMessage request)
    {
        var apiKey = !string.IsNullOrWhiteSpace(_options.ApiKey)
            ? _options.ApiKey.Trim()
            : Environment.GetEnvironmentVariable(Constants.EnvironmentVariables.ApiKey)?.Trim();

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation(Constants.Headers.ApiKey, apiKey);
        }

        var version = !string.IsNullOrWhiteSpace(_options.AnthropicVersion)
            ? _options.AnthropicVersion.Trim()
            : Constants.Defaults.AnthropicVersion;

        request.Headers.TryAddWithoutValidation(Constants.Headers.AnthropicVersion, version);
    }

    private string ResolveModel(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim();
        }

        if (!string.IsNullOrWhiteSpace(_options.DefaultModel))
        {
            return _options.DefaultModel.Trim();
        }

        throw new InvalidOperationException("Anthropic adapter requires a model name when no default is configured.");
    }

    private sealed class MessagesResponse
    {
        public string? id { get; set; }
        public string? model { get; set; }
        public List<ContentBlockWire>? content { get; set; }
        public string? stop_reason { get; set; }
        public UsageWire? usage { get; set; }
    }

    private sealed class ContentBlockWire
    {
        public string? type { get; set; }
        public string? text { get; set; }
        public string? id { get; set; }
        public string? name { get; set; }
        public JsonElement? input { get; set; }
    }

    private sealed class UsageWire
    {
        public int? input_tokens { get; set; }
        public int? output_tokens { get; set; }
    }

    private sealed class StreamEventWire
    {
        public string? type { get; set; }
        public StreamMessageWire? message { get; set; }
        public StreamDeltaWire? delta { get; set; }
        public UsageWire? usage { get; set; }
    }

    private sealed class StreamMessageWire
    {
        public string? model { get; set; }
    }

    private sealed class StreamDeltaWire
    {
        public string? type { get; set; }
        public string? text { get; set; }
        public string? stop_reason { get; set; }
    }

    private sealed class ModelsResponse
    {
        public List<ModelItem>? data { get; set; }
    }

    private sealed class ModelItem
    {
        public string? id { get; set; }
        public string? display_name { get; set; }
    }
}
