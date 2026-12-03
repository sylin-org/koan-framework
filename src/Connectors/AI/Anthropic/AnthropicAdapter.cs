using System.Net.Http.Headers;
using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI.Adapters;
using Koan.AI.Catalog;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Limits;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;

namespace Koan.AI.Connector.Anthropic;

/// <summary>
/// The Anthropic Messages API (Ai§2): what is Anthropic's own and nothing else. The layer resolves the model, overlays
/// vendor options, reads media, frames and assembles the stream, gates and records the call; the node holds the client
/// and the key. This adapter keeps <c>v1/messages</c>, its headers and block types, <c>cache_control</c>,
/// <c>thinking</c>, <c>output_config</c>, the closed-schema rule, the SSE event vocabulary, the sampling-restricted
/// models, and the finish map.
/// </summary>
internal sealed class AnthropicAdapter : IChatStream, IToolCalls, INativeSchema, IAiModelCatalog, IAiSourceInspector
{
    /// <summary>Anthropic's <c>stop_reason</c> values (Ai§3 Finish reason).</summary>
    internal static FinishMap Finishes { get; } = new(
        ("end_turn", AiFinishReason.Stop),
        ("stop_sequence", AiFinishReason.Stop),
        ("max_tokens", AiFinishReason.Length),
        ("model_context_window_exceeded", AiFinishReason.Length),
        ("tool_use", AiFinishReason.ToolCalls),
        ("refusal", AiFinishReason.Refused));

    private static readonly AiModelLimits Limits = new() { Sees = true, Reads = true, CallsTools = true, Constrains = true };

    private readonly AdapterGraph _graph;
    private readonly AnthropicOptions _options;
    private AdapterNode? _node;

    /// <summary>The adapter for <paramref name="options"/>; its node, declared by the AI layer in
    /// <paramref name="graph"/>, holds the client, bound to the route and key with <paramref name="retry"/>.</summary>
    public AnthropicAdapter(AdapterGraph graph, AnthropicOptions options, AiRetryOptions retry)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Ai = Profile(options, retry ?? throw new ArgumentNullException(nameof(retry)));
    }

    public string Id => Constants.Adapter.Type;
    public string Name => "Anthropic AI Provider";
    public string Type => Constants.Adapter.Type;
    public AiProfile Ai { get; }

    private AdapterNode Node => _node ??= _graph.Node(AiSourceSlot.NodeId(Id));

    /// <summary>A cloud source at the configured base, keyed from the options then <c>ANTHROPIC_API_KEY</c> and sent as
    /// <c>x-api-key</c>, serving the configured chat model.</summary>
    private static AiProfile Profile(AnthropicOptions options, AiRetryOptions retry) => new()
    {
        Transport = AiTransport.Cloud,
        Priority = options.Priority,
        Route = Base(string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Defaults.BaseUrl : options.BaseUrl),
        Usage = UsageShape.Cumulative,
        Node = new AdapterProfile
        {
            Credential = new CredentialResolver()
                .FromOptions(Constants.Section + ":ApiKey", options.ApiKey)
                .FromEnvironment(Constants.EnvironmentVariables.ApiKey),
            Http = AiFailure.Profile(
                Constants.Adapter.Type,
                Constants.Adapter.SetupHint,
                retry,
                TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0
                    ? options.RequestTimeoutSeconds
                    : Constants.Defaults.RequestTimeoutSeconds)) with { CredentialHeader = Constants.Headers.ApiKey }
        },
        DefaultLimits = Limits,
        DefaultModels = string.IsNullOrWhiteSpace(options.DefaultModel)
            ? new Dictionary<AiVerb, string>()
            : new Dictionary<AiVerb, string> { [AiVerb.Chat] = options.DefaultModel.Trim() }
    };

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(request);
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        using var response = await Send(http, Payload(request, model, stream: false), stream: false, ct).ConfigureAwait(false);
        var answer = await Read(response, AnthropicJson.Default.WireMessage, ct).ConfigureAwait(false);

        var blocks = answer.Content ?? [];
        var calls = blocks.Where(static block => block.Type == "tool_use").Select(Call).ToArray();
        return new AiChatResponse
        {
            Text = string.Concat(blocks.Where(static block => block.Type == "text").Select(static block => block.Text)),
            Finish = Finishes.Map(answer.StopReason),
            NativeFinish = answer.StopReason,
            TokensIn = answer.Usage?.InputTokens,
            TokensOut = answer.Usage?.OutputTokens,
            Model = answer.Model ?? model,
            AdapterId = Id,
            ToolCalls = calls.Length > 0 ? calls : null
        };
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(request);
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        using var response = await Send(http, Payload(request, model, stream: true), stream: true, ct).ConfigureAwait(false);

        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, model);
        await foreach (var item in AiStreamReader.Read(response, AiStreamFraming.ServerSentEvents, ct).ConfigureAwait(false))
        {
            if (AiFailure.TryCreateFromStreamEvent(Id, Constants.Adapter.SetupHint, item.Name, item.Data, out var failure))
                throw failure;

            var evt = item.Read(Id, AnthropicJson.Default.WireEvent);
            switch (evt.Type)
            {
                case "message_start":
                    answer.Text(null, evt.Message?.Model);
                    answer.Usage(evt.Message?.Usage?.InputTokens, evt.Message?.Usage?.OutputTokens);
                    break;
                case "content_block_start" when evt.ContentBlock is { Type: "tool_use" } block:
                    answer.ToolCallDelta(evt.Index ?? 0, block.Id, block.Name, null);
                    break;
                case "content_block_delta" when evt.Delta?.Type == "text_delta":
                    if (answer.Text(evt.Delta.Text) is { } chunk) yield return chunk;
                    break;
                case "content_block_delta" when evt.Delta?.Type == "input_json_delta":
                    answer.ToolCallDelta(evt.Index ?? 0, null, null, evt.Delta.PartialJson);
                    break;
                case "message_delta":
                    answer.Finish(Finishes.Map(evt.Delta?.StopReason), evt.Delta?.StopReason);
                    answer.Usage(evt.Usage?.InputTokens, evt.Usage?.OutputTokens);
                    break;
                case "message_stop":
                    yield return answer.Final();
                    yield break;
            }
        }

        yield return answer.Final();
    }

    /// <summary>The models <c>v1/models</c> lists. It runs inside the node's validate step, so it speaks through the
    /// node's client without waiting for the node.</summary>
    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => await ListModels(Node.Http ?? throw Unbound(), ct).ConfigureAwait(false);

    public async Task<AiSourceInspection> Inspect(AiSourceCandidate candidate, CancellationToken ct = default)
    {
        var capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase);
        try
        {
            var models = await ListModels(await Http(candidate.Endpoint, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Models = models.Select(static m => m.Name).Where(static name => name.Length > 0).ToArray(),
                ModelsAvailable = true,
                Capabilities = capabilities
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = false,
                Capabilities = capabilities,
                Detail = ex.Message
            };
        }
    }

    private async Task<IReadOnlyList<AiModelDescriptor>> ListModels(AdapterHttp http, CancellationToken ct)
    {
        using var response = await Send(http, new HttpRequestMessage(HttpMethod.Get, Constants.Adapter.ModelsPath), stream: false, ct)
            .ConfigureAwait(false);
        var listed = await Read(response, AnthropicJson.Default.WireModels, ct).ConfigureAwait(false);
        return (listed.Data ?? []).Select(model => new AiModelDescriptor
        {
            Name = model.Id ?? "",
            Family = model.DisplayName,
            AdapterId = Id,
            AdapterType = Type,
            Limits = SamplingRestricted(model.Id) ? Limits with { Sampling = AiSampling.All & ~(AiSampling.Temperature | AiSampling.TopP) } : Limits
        }).ToList();
    }

    // ---- the Messages payload ------------------------------------------------------------------------------------

    private JsonObject Payload(AiChatRequest request, string model, bool stream)
    {
        var system = new JsonArray();
        var turns = new JsonArray();
        (string Role, JsonArray Blocks)? last = null;
        foreach (var message in request.Messages)
        {
            if (message.Role.Equals("system", StringComparison.OrdinalIgnoreCase))
            {
                if (SystemBlock(message) is { } block) system.Add(block);
                continue;
            }

            var (role, blocks) = Turn(message);
            if (blocks.Count == 0) continue;
            // Consecutive turns of one role merge: several tool results answer one assistant turn.
            if (last is { } open && open.Role == role)
            {
                foreach (var block in blocks) open.Blocks.Add(block);
                continue;
            }

            var content = new JsonArray([.. blocks]);
            turns.Add(new JsonObject { ["role"] = role, ["content"] = content });
            last = (role, content);
        }

        var options = request.Options;
        var maxTokens = options?.MaxOutputTokens ?? _options.DefaultMaxTokens;
        var payload = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens > 0 ? maxTokens : Constants.Defaults.DefaultMaxTokens,
            ["messages"] = turns
        };
        if (stream) payload["stream"] = true;
        if (system.Count > 0) payload["system"] = system;
        if (request.Tools is { Count: > 0 } tools)
        {
            payload["tools"] = new JsonArray([.. tools.Select(static tool => (JsonNode)new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description ?? "",
                ["input_schema"] = Json(tool.ParametersSchema)
            })]);
        }

        if (options is null) return payload;

        if (options.Temperature is double temperature) payload[Constants.Thinking.TemperatureField] = temperature;
        if (options.TopP is double topP) payload[Constants.Thinking.TopPField] = topP;
        if (options.Stop is { Length: > 0 } stop) payload["stop_sequences"] = new JsonArray([.. stop.Select(static s => (JsonNode?)s)]);
        if (options.Think != false && (options.ThinkingBudgetTokens is > 0 || options.Think == true))
        {
            payload[Constants.Thinking.ThinkingField] = new JsonObject
            {
                [Constants.Thinking.TypeField] = Constants.Thinking.EnabledType,
                [Constants.Thinking.BudgetTokensField] = options.ThinkingBudgetTokens is > 0 and var budget
                    ? budget
                    : Constants.Thinking.DefaultBudgetTokens
            };
        }

        // Native structured output: the schema rides in output_config.format and the answer is ordinary text, so real
        // tools and thinking compose with it. No tool is synthesized and tool_choice is never forced.
        if (options.ResponseSchema is JsonElement || options.Effort is not null)
        {
            var config = new JsonObject();
            if (options.ResponseSchema is JsonElement schema)
            {
                config[Constants.StructuredOutput.FormatField] = new JsonObject
                {
                    [Constants.StructuredOutput.TypeField] = Constants.StructuredOutput.JsonSchemaFormat,
                    [Constants.StructuredOutput.SchemaField] = Closed(schema)
                };
            }

            if (options.Effort is AiReasoningEffort chosen) config[Constants.Thinking.EffortField] = Effort(chosen);
            payload[Constants.StructuredOutput.OutputConfigField] = config;
        }

        VendorOptionsOverlay.Apply(payload, options.VendorOptions, Id);

        // Active thinking and the sampling-restricted models answer 400 to temperature and top_p: the mapped values
        // go unless the caller set them as vendor options.
        if (ThinkingActive(payload) || SamplingRestricted(model))
        {
            foreach (var field in (ReadOnlySpan<string>)[Constants.Thinking.TemperatureField, Constants.Thinking.TopPField])
            {
                if (options.VendorOptions?.ContainsKey(field) != true) payload.Remove(field);
            }
        }

        return payload;
    }

    private JsonObject? SystemBlock(AiMessage message)
    {
        var text = message.Parts is { Count: > 0 } parts
            ? string.Concat(parts.Where(static p => p.Type.Equals("text", StringComparison.OrdinalIgnoreCase)).Select(static p => p.Text))
            : null;
        if (string.IsNullOrWhiteSpace(text)) text = message.Content;
        if (string.IsNullOrWhiteSpace(text)) return null;

        var block = new JsonObject { ["type"] = "text", ["text"] = text };
        if (_options.EnablePromptCaching && text.Length >= Constants.Defaults.PromptCacheMinLength)
            block["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
        return block;
    }

    private static (string Role, List<JsonNode> Blocks) Turn(AiMessage message)
    {
        var blocks = new List<JsonNode>();
        if (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in message.Parts ?? [])
            {
                if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                    blocks.Add(ToolResult(message, part.Text ?? Serialized(part.Data) ?? message.Content));
            }

            if (blocks.Count == 0) blocks.Add(ToolResult(message, message.Content));
            return ("user", blocks);
        }

        foreach (var part in message.Parts ?? [])
        {
            if (Block(part, message) is { } block) blocks.Add(block);
        }

        if (blocks.Count == 0) blocks.Add(TextBlock(message.Content ?? ""));
        return (message.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user", blocks);
    }

    private static JsonNode? Block(AiMessagePart part, AiMessage parent)
    {
        if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
        {
            if (ToolCallOf(part) is not { } call) return null;
            return new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = call.Id ?? call.Name,
                ["name"] = call.Name,
                ["input"] = Json(call.ArgumentsJson)
            };
        }

        if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
            return ToolResult(parent, part.Text ?? Serialized(part.Data));

        return AiMedia.Of(part) switch
        {
            null => TextBlock(part.Text ?? ""),
            { Kind: AiMediaKind.Image, Url: { } url } => new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "url", ["url"] = url.ToString() }
            },
            { Kind: AiMediaKind.Image or AiMediaKind.Pdf } media when !media.Bytes.IsEmpty => new JsonObject
            {
                ["type"] = media.Kind == AiMediaKind.Image ? "image" : "document",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = media.MimeType, ["data"] = media.Base64 }
            },
            { Kind: AiMediaKind.Image or AiMediaKind.Pdf } => null,
            { Url: { } link } => TextBlock(link.ToString()),
            var media => TextBlock(media.Text)
        };
    }

    private static JsonObject TextBlock(string text) => new() { ["type"] = "text", ["text"] = text };

    private static JsonObject ToolResult(AiMessage message, string? content) => new()
    {
        ["type"] = "tool_result",
        ["tool_use_id"] = message.ToolCallId ?? message.Name ?? "",
        ["content"] = content ?? ""
    };

    private static AiToolCall? ToolCallOf(AiMessagePart part) => part.Data switch
    {
        AiToolCall call => call,
        JsonElement { ValueKind: JsonValueKind.Object } element => element.Deserialize(AnthropicJson.Default.AiToolCall),
        _ => null
    };

    private static string? Serialized(object? data) => data switch
    {
        null => null,
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement element => element.GetRawText(),
        JsonNode node => node.ToJsonString(),
        _ => data.ToString()
    };

    private static JsonNode Json(string? text) => string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;

    private static string Effort(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal or AiReasoningEffort.Low => "low",
        AiReasoningEffort.High => "high",
        AiReasoningEffort.Max => "max",
        _ => "medium"
    };

    private static bool ThinkingActive(JsonObject payload)
        => payload[Constants.Thinking.ThinkingField] is JsonObject thinking &&
           !(thinking[Constants.Thinking.TypeField] is JsonValue type && type.TryGetValue<string>(out var name) &&
             name.Equals(Constants.Thinking.DisabledType, StringComparison.OrdinalIgnoreCase));

    private static bool SamplingRestricted(string? model)
        => model is not null && Constants.Thinking.SamplingRestrictedModelPrefixes.Any(
            prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    // ---- the closed-schema rule -----------------------------------------------------------------------------------

    /// <summary>
    /// The schema for <c>output_config.format.schema</c> with the one change Anthropic's structured outputs require:
    /// every object schema states <c>additionalProperties: false</c>. Any other explicit <c>additionalProperties</c>
    /// (a dictionary-typed member, or <c>true</c>) is refused before the request is sent, naming its location.
    /// </summary>
    private JsonNode Closed(JsonElement schema)
    {
        var node = JsonNode.Parse(schema.GetRawText())!;
        Close(node, Constants.StructuredOutput.SchemaRootPointer);
        return node;
    }

    private void Close(JsonNode? node, string pointer)
    {
        if (node is not JsonObject schema) return;

        if (schema.TryGetPropertyValue(Constants.StructuredOutput.AdditionalPropertiesKeyword, out var additional))
        {
            if (!(additional is JsonValue value && value.TryGetValue<bool>(out var open) && !open))
            {
                throw new AdapterFailureException(
                    AdapterFailureKind.InvalidRequest,
                    nativeCode: null,
                    retrySafe: false,
                    string.Format(CultureInfo.InvariantCulture, Constants.StructuredOutput.OpenObjectMessage, pointer),
                    nodeId: AiFailure.NodeIdOf(Id));
            }
        }
        else if (IsObject(schema))
        {
            schema[Constants.StructuredOutput.AdditionalPropertiesKeyword] = false;
        }

        foreach (var keyword in Constants.StructuredOutput.SchemaMapKeywords)
        {
            if (schema[keyword] is not JsonObject members) continue;
            foreach (var member in members) Close(member.Value, Pointer(pointer, keyword, member.Key));
        }

        foreach (var keyword in Constants.StructuredOutput.SubschemaKeywords)
        {
            switch (schema[keyword])
            {
                case JsonArray list:
                    for (var index = 0; index < list.Count; index++)
                        Close(list[index], Pointer(pointer, keyword, index.ToString(CultureInfo.InvariantCulture)));
                    break;
                case { } child:
                    Close(child, Pointer(pointer, keyword));
                    break;
            }
        }
    }

    private static bool IsObject(JsonObject schema)
        => schema.ContainsKey(Constants.StructuredOutput.PropertiesKeyword) ||
           schema[Constants.StructuredOutput.TypeKeyword] switch
           {
               JsonValue single => single.TryGetValue<string>(out var name) && name == Constants.StructuredOutput.ObjectType,
               JsonArray union => union.Any(static entry => entry is JsonValue value &&
                                                            value.TryGetValue<string>(out var name) &&
                                                            name == Constants.StructuredOutput.ObjectType),
               _ => false
           };

    /// <summary>Appends RFC 6901 reference tokens (<c>~</c> to <c>~0</c>, <c>/</c> to <c>~1</c>).</summary>
    private static string Pointer(string pointer, params string[] tokens)
    {
        var builder = new StringBuilder(pointer);
        foreach (var token in tokens)
            builder.Append('/').Append(token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal));
        return builder.ToString();
    }

    // ---- the wire ------------------------------------------------------------------------------------------------

    private string ModelOf(AiChatRequest request)
        => !string.IsNullOrWhiteSpace(request.Model)
            ? request.Model.Trim()
            : throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                nativeCode: null,
                retrySafe: false,
                "Anthropic needs a model: name one on the request, or set Koan:Ai:Anthropic:DefaultModel.",
                nodeId: AiFailure.NodeIdOf(Id));

    private static AiToolCall Call(WireBlock block) => new()
    {
        Id = block.Id,
        Name = block.Name ?? "",
        ArgumentsJson = block.Input is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } input
            ? input.ValueKind == JsonValueKind.String ? input.GetString() ?? "{}" : input.GetRawText()
            : "{}"
    };

    // First use waits for the node (core 5.3), then speaks through the client it binds: at the endpoint a request
    // names (another origin gets no key) or at the node's route.
    private async ValueTask<AdapterHttp> Http(string? endpoint, CancellationToken ct)
    {
        await Node.Ready(ct).ConfigureAwait(false);
        var http = Node.Http ?? throw Unbound();
        return string.IsNullOrWhiteSpace(endpoint) ? http : http.At(new Uri(Base(endpoint), UriKind.Absolute));
    }

    private InvalidOperationException Unbound() => new($"The node of '{Id}' holds no client; its profile declares HTTP.");

    private Task<HttpResponseMessage> Send(AdapterHttp http, JsonObject payload, bool stream, CancellationToken ct)
        => Send(http, new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.MessagesPath)
        {
            Content = JsonContent.Create(payload, AnthropicJson.Default.JsonObject)
        }, stream, ct);

    // Inference calls are declared safe to repeat (core step 1).
    private async Task<HttpResponseMessage> Send(AdapterHttp http, HttpRequestMessage message, bool stream, CancellationToken ct)
    {
        using (message)
        {
            message.Headers.TryAddWithoutValidation(
                Constants.Headers.AnthropicVersion,
                string.IsNullOrWhiteSpace(_options.AnthropicVersion) ? Constants.Defaults.AnthropicVersion : _options.AnthropicVersion.Trim());
            if (stream) message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            return await http.Send(message, RetryScope.Safe, stream, neverCapture: false, ct).ConfigureAwait(false);
        }
    }

    private async Task<T> Read<T>(HttpResponseMessage response, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false)
                   ?? throw AiFailure.Empty(Id, "Anthropic answered with an empty body.");
        }
        catch (JsonException error)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.InvalidResponse,
                nativeCode: null,
                retrySafe: false,
                "Anthropic answered with a body that is not its JSON.",
                innerException: error,
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    private static string Base(string route)
    {
        var trimmed = route.Trim().TrimEnd('/');
        return trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? trimmed[..^3].TrimEnd('/') : trimmed;
    }
}
