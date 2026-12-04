using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// The OpenAI chat-completions wire (Ai§1, Ai§2 sub-layer row): chat, stream, embed and list for every provider that
/// speaks it, each described by its <see cref="OpenAiWireDialect"/>. The layer resolves the model, waits for the node
/// and gates the call; the node holds the client and the key; the layer's tools overlay vendor options, read media,
/// frame and assemble the stream. What is left here is the wire: its routes, its payload, its answers, its finish
/// strings and its error codes.
/// </summary>
/// <remarks>
/// A provider that serves more verbs than the wire (images, audio) derives from this class to add them. It overrides
/// nothing: what differs between providers is its dialect.
/// </remarks>
public class OpenAiWireAdapter : IChatStream, IToolCalls, INativeSchema, IEmbed, IAiModelCatalog, IAdapterProbe, IDisposable
{
    /// <summary>The wire's <c>finish_reason</c> strings (Ai§3 Finish reason).</summary>
    public static FinishMap Finishes { get; } = new(
        ("stop", AiFinishReason.Stop),
        ("length", AiFinishReason.Length),
        ("tool_calls", AiFinishReason.ToolCalls),
        ("function_call", AiFinishReason.ToolCalls),
        ("content_filter", AiFinishReason.Blocked));

    private const string AuthorizationHeader = "Authorization";
    private const string BearerScheme = "Bearer";
    private const string TemperatureField = "temperature";
    private const string TopPField = "top_p";
    private const string ReasoningEffortField = "reasoning_effort";

    private readonly AdapterGraph _graph;
    private AdapterHttp? _probe;
    private int _disposed;

    /// <summary>
    /// The wire for <paramref name="dialect"/>, declared to the AI layer as <paramref name="profile"/>. It builds no
    /// client: the node the layer declares from the profile holds one, bound to the route and key compose resolved
    /// (R35), and the wire speaks through it.
    /// </summary>
    public OpenAiWireAdapter(OpenAiWireDialect dialect, AiProfile profile, AdapterGraph graph)
    {
        Dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        Ai = profile ?? throw new ArgumentNullException(nameof(profile));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <summary>What this provider differs in.</summary>
    public OpenAiWireDialect Dialect { get; }

    /// <inheritdoc />
    public string Id => Dialect.Id;

    /// <inheritdoc />
    public string Name => Dialect.Name;

    /// <inheritdoc />
    public string Type => Dialect.Id;

    /// <inheritdoc />
    public AiProfile Ai { get; }

    private AdapterNode Node => _graph.Node(AiSourceSlot.NodeId(Id));

    /// <summary>
    /// The profile of a local OpenAI-compatible server (LM Studio, llama.cpp): its servers from
    /// <c>{section}:Endpoints</c>, else <c>ConnectionStrings:{name}</c> (a Zen Garden intent included, which compose
    /// resolves), else <c>auto</c> to discover one; both placements is the node's Misconfigured verdict. The key is
    /// optional; the default model serves chat and embed.
    /// </summary>
    public static AiProfile Local(
        OpenAiWireDialect dialect, OpenAiCompatibleOptions options, IConfiguration? configuration, AiRetryOptions retry)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retry);
        var model = string.IsNullOrWhiteSpace(options.DefaultModel) ? null : options.DefaultModel.Trim();
        return new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = options.Priority,
            Routes = LocalRoutes(dialect, options, configuration, out var misconfigured),
            RouteSetting = $"{dialect.Section}:Endpoints",
            Misconfigured = misconfigured,
            Usage = UsageShape.Cumulative,
            Node = new AdapterProfile
            {
                Timeout = options.ReadyTimeout,
                Credential = CredentialResolver.Optional.FromOptions($"{dialect.Section}:ApiKey", options.ApiKey),
                Http = Http(dialect, retry, TimeSpan.FromSeconds(options.RequestTimeoutSeconds))
            },
            DefaultLimits = dialect.DefaultLimits,
            DefaultModels = model is null
                ? new Dictionary<AiVerb, string>()
                : new Dictionary<AiVerb, string> { [AiVerb.Chat] = model, [AiVerb.Embed] = model }
        };
    }

    /// <summary>
    /// The HTTP the wire speaks for <paramref name="dialect"/>: the AI family's profile (timeout, <c>Koan:Ai:Retry</c>,
    /// secret headers, the family's exception), the key as a bearer credential, the dialect's fixed headers, and the
    /// wire's own error codes read from a failed body (RA3).
    /// </summary>
    public static HttpProfile Http(OpenAiWireDialect dialect, AiRetryOptions retry, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return AiFailure.Profile(dialect.Id, dialect.SetupHint, retry, timeout) with
        {
            CredentialHeader = AuthorizationHeader,
            CredentialScheme = BearerScheme,
            Headers = dialect.Headers,
            Failures = dialect.Failures,
            ReadCodes = Codes
        };
    }

    // ---- chat ------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ChatModel(request);
        using var response = await Send(Call(request.InternalConnectionString), Payload(request, model, stream: false), stream: false, ct)
            .ConfigureAwait(false);
        var answer = await Read(response, OpenAiWireJson.Default.OpenAiCompletion, ct).ConfigureAwait(false);
        var choice = answer.Choices is { Count: > 0 } choices
            ? choices[0]
            : throw AiFailure.Empty(Id, $"{Dialect.ProductLabel} answered with no choice.");
        var calls = choice.Message?.ToolCalls is { Count: > 0 } wire ? wire.Select(ToolCall).ToArray() : null;

        return new AiChatResponse
        {
            Text = choice.Message?.Content ?? "",
            // A strict schema the model declined answers in `refusal`, under an ordinary finish.
            Finish = string.IsNullOrEmpty(choice.Message?.Refusal) ? Finishes.Map(choice.FinishReason) : AiFinishReason.Refused,
            NativeFinish = choice.FinishReason,
            TokensIn = answer.Usage?.PromptTokens,
            TokensOut = answer.Usage?.CompletionTokens,
            Model = answer.Model ?? model,
            AdapterId = Id,
            ToolCalls = calls
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ChatModel(request);
        using var response = await Send(Call(request.InternalConnectionString), Payload(request, model, stream: true), stream: true, ct)
            .ConfigureAwait(false);

        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, model);
        await foreach (var item in AiStreamReader.Read(response, AiStreamFraming.ServerSentEvents, ct).ConfigureAwait(false))
        {
            if (AiFailure.TryCreateFromStreamEvent(Id, Dialect.SetupHint, item.Name, item.Data, out var failure))
                throw failure;

            var chunk = item.Read(Id, OpenAiWireJson.Default.OpenAiCompletion);
            if (chunk.Usage is { } usage) answer.Usage(usage.PromptTokens, usage.CompletionTokens);

            var choice = chunk.Choices is { Count: > 0 } choices ? choices[0] : null;
            foreach (var call in choice?.Delta?.ToolCalls ?? [])
                answer.ToolCallDelta(call.Index ?? 0, call.Id, call.Function?.Name, Arguments(call.Function?.Arguments));

            if (choice?.FinishReason is { Length: > 0 } finish) answer.Finish(Finishes.Map(finish), finish);
            if (answer.Text(choice?.Delta?.Content, chunk.Model) is { } text) yield return text;
        }

        yield return answer.Final();
    }

    // ---- embed -----------------------------------------------------------------------------------------------------

    /// <summary>One vector per input. An answer with none is <see cref="AdapterFailureKind.InvalidResponse"/> (Ai§3
    /// Empty answer); the input tokens are the server's, when it reports them.</summary>
    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = Dialect.EmbeddingsPath ?? throw new AdapterFailureException(
            AdapterFailureKind.InvalidRequest,
            nativeCode: null,
            retrySafe: false,
            $"{Dialect.ProductLabel} documents no embeddings route at this base. Route Embed to another source " +
            "(Koan:Providers:Ai.Embed).",
            nodeId: AiFailure.NodeIdOf(Id));
        var model = ModelOf(request.Model);
        using var response = await Call(request.InternalConnectionString)
            .Send(HttpMethod.Post, path, new OpenAiEmbeddingsRequest(model, request.Input),
                OpenAiWireJson.Default.OpenAiEmbeddingsRequest, RetryScope.Safe, ct: ct)
            .ConfigureAwait(false);
        var answer = await Read(response, OpenAiWireJson.Default.OpenAiEmbeddings, ct).ConfigureAwait(false);

        var vectors = (answer.Data ?? []).OrderBy(static item => item.Index).Select(static item => item.Embedding ?? []).ToList();
        if (vectors.Count == 0 || vectors.Any(static vector => vector.Length == 0))
            throw AiFailure.Empty(Id, $"{Dialect.ProductLabel} answered with no embedding vectors for model '{model}'.");

        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = answer.Model ?? model,
            Dimension = vectors[0].Length,
            TokensIn = answer.Usage?.PromptTokens
        };
    }

    // ---- the catalog -----------------------------------------------------------------------------------------------

    /// <summary>
    /// The models the server lists, each with the dialect's limits and what the server reports of it (llama-server's
    /// embedding length). It runs inside the node's validate step, so it speaks through the serving server's client
    /// without waiting for the node.
    /// </summary>
    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        if (Dialect.ModelsPath is not { } path)
        {
            return Ai.DefaultModels.Values.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => Entry(name, family: null, embedding: null)).ToList();
        }

        var node = Node;
        var http = (AiSourceSlot.Of(node)?.Serving() ?? node).Http ?? throw Unbound();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await http.Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var listed = await Read(response, OpenAiWireJson.Default.OpenAiModels, ct).ConfigureAwait(false);
        return (listed.Data ?? []).Select(model => Entry(model.Id ?? "", model.OwnedBy, model.Meta?.Embedding)).ToList();
    }

    // A listed model's limits (RA10): the dialect's, the sampling it refuses, and the embedding length the server states.
    private AiModelDescriptor Entry(string name, string? family, int? embedding)
    {
        var limits = Dialect.DefaultLimits;
        if (SamplingRestricted(name)) limits = limits with { Sampling = AiSampling.All & ~(AiSampling.Temperature | AiSampling.TopP) };
        if (embedding is > 0) limits = limits with { Dimension = embedding };
        return new AiModelDescriptor { Name = name, Family = family, AdapterId = Id, AdapterType = Type, Limits = limits };
    }

    // ---- the probe -------------------------------------------------------------------------------------------------

    /// <summary>Asks the server at <paramref name="route"/>, once, with no key: <see cref="Ask"/>, the probe discovery
    /// uses too.</summary>
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => Ask(ProbeClient(Base(Dialect, route)), route, Dialect, ct);

    /// <summary>
    /// The one probe of a server on this wire (R19): a GET of the dialect's probe route, else its model route, at
    /// <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), bounded by <paramref name="ct"/>. A
    /// refusal answers Unauthenticated: the server is there. The node's reach and the connector's discovery both call it.
    /// </summary>
    public static async ValueTask<ProbeResult> Ask(
        AdapterHttp probe, string route, OpenAiWireDialect dialect, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(dialect);
        try
        {
            var path = dialect.ProbePath ?? dialect.ModelsPath ?? dialect.ChatPath;
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await probe.At(Base(dialect, route)).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached($"{dialect.ProductLabel} answered /{path}.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Start {dialect.ProductLabel} at {route}, or configure the endpoint it listens on.");
        }
    }

    // The probe's client: no retry, no key, one connection pool for every route it is asked about.
    private AdapterHttp ProbeClient(Uri route)
    {
        var http = Volatile.Read(ref _probe);
        if (http is null)
        {
            var created = AdapterHttp.Create(new HttpProfile { Timeout = Ai.Node.Timeout }, route, credential: null, _graph.Time);
            http = Interlocked.CompareExchange(ref _probe, created, null) ?? created;
            if (!ReferenceEquals(http, created)) created.Dispose();
        }

        return http.At(route);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _probe, null)?.Dispose();
        GC.SuppressFinalize(this);
    }

    // ---- the chat payload ------------------------------------------------------------------------------------------

    private JsonObject Payload(AiChatRequest request, string model, bool stream)
    {
        var options = request.Options;
        var messages = new JsonArray([.. request.Messages.Select(static message => (JsonNode)Message(message))]);
        if (Dialect.InstructedSchema && options?.ResponseSchema is JsonElement instructed)
            Instruct(messages, AiInstructed.Schema(instructed, options.ResponseSchemaName));

        var payload = new JsonObject { ["model"] = model, ["stream"] = stream, ["messages"] = messages };
        // Without it the wire reports no usage on a stream (Ai§3 Usage); the usage arrives on a last chunk.
        if (stream) payload["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (request.Tools is { Count: > 0 } tools)
        {
            payload["tools"] = new JsonArray([.. tools.Select(static tool => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = Json(tool.ParametersSchema)
                }
            })]);
        }

        if (options is null) return payload;

        if (options.Temperature is double temperature) payload[TemperatureField] = temperature;
        if (options.TopP is double topP) payload[TopPField] = topP;
        if (options.MaxOutputTokens is int maxTokens) payload["max_tokens"] = maxTokens;
        if (options.Stop is { Length: > 0 } stop) payload["stop"] = new JsonArray([.. stop.Select(static s => (JsonNode?)s)]);
        if (options.Seed is int seed) payload["seed"] = seed;
        if (Dialect.SendsReasoningEffort && options.Effort is AiReasoningEffort effort) payload[ReasoningEffortField] = Effort(effort);

        if (options.ResponseSchema is JsonElement schema)
        {
            payload["response_format"] = Dialect.InstructedSchema
                ? new JsonObject { ["type"] = "json_object" }
                : new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = string.IsNullOrWhiteSpace(options.ResponseSchemaName) ? "koan_output" : options.ResponseSchemaName,
                        ["strict"] = true,
                        ["schema"] = JsonNode.Parse(schema.GetRawText())
                    }
                };
        }
        else if (options.ResponseFormat is { } format &&
                 (format.Equals("json", StringComparison.OrdinalIgnoreCase) || format.Equals("json_object", StringComparison.OrdinalIgnoreCase)))
        {
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        }
        else if (string.Equals(options.ResponseFormat, "text", StringComparison.OrdinalIgnoreCase))
        {
            payload["response_format"] = new JsonObject { ["type"] = "text" };
        }

        VendorOptionsOverlay.Apply(payload, options.VendorOptions, Id);

        // A model that reasons refuses temperature and top_p: the mapped values go unless the caller set them as
        // vendor options.
        if (payload[ReasoningEffortField] is not null || SamplingRestricted(model))
        {
            foreach (var field in (ReadOnlySpan<string>)[TemperatureField, TopPField])
            {
                if (options.VendorOptions?.ContainsKey(field) != true) payload.Remove(field);
            }
        }

        return payload;
    }

    // The schema instruction joins a leading plain system message, or leads as one of its own.
    private static void Instruct(JsonArray messages, string instruction)
    {
        if (messages.Count > 0 && messages[0] is JsonObject first &&
            first["role"] is JsonValue role && role.TryGetValue<string>(out var name) && name == "system" &&
            first["content"] is JsonValue existing && existing.TryGetValue<string>(out var text))
        {
            first["content"] = string.IsNullOrWhiteSpace(text) ? instruction : $"{text}\n\n{instruction}";
            return;
        }

        messages.Insert(0, new JsonObject { ["role"] = "system", ["content"] = instruction });
    }

    private static JsonObject Message(AiMessage message)
    {
        if (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            var result = new JsonObject { ["role"] = "tool", ["content"] = message.Content };
            if (!string.IsNullOrWhiteSpace(message.ToolCallId)) result["tool_call_id"] = message.ToolCallId;
            if (!string.IsNullOrWhiteSpace(message.Name)) result["name"] = message.Name;
            return result;
        }

        var parts = message.Parts ?? [];
        var calls = parts.Where(static part => part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
            .Select(ToolCallOf).OfType<AiToolCall>().ToArray();
        if (calls.Length > 0)
        {
            var assistant = new JsonObject
            {
                ["role"] = message.Role,
                ["tool_calls"] = new JsonArray([.. calls.Select(static call => (JsonNode)new JsonObject
                {
                    ["id"] = call.Id ?? call.Name,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson }
                })])
            };
            var text = string.Concat(parts.Where(static part => part.Type.Equals("text", StringComparison.OrdinalIgnoreCase)).Select(static part => part.Text));
            if (!string.IsNullOrEmpty(text)) assistant["content"] = text;
            else if (!string.IsNullOrEmpty(message.Content)) assistant["content"] = message.Content;
            return assistant;
        }

        return parts.Count > 0
            ? new JsonObject { ["role"] = message.Role, ["content"] = new JsonArray([.. parts.Select(static part => (JsonNode)Block(part))]) }
            : new JsonObject { ["role"] = message.Role, ["content"] = message.Content };
    }

    // The wire's block for each kind of media the layer read (Ai§5 T7): an image as image_url (a link passes through),
    // a PDF as a file, anything else as text.
    private static JsonObject Block(AiMessagePart part) => AiMedia.Of(part) switch
    {
        null => Text(part.Text ?? ""),
        { Kind: AiMediaKind.Image, Url: { } url } => Image(url.ToString()),
        { Kind: AiMediaKind.Image } image when !image.Bytes.IsEmpty => Image($"data:{image.MimeType};base64,{image.Base64}"),
        { Kind: AiMediaKind.Pdf } pdf when !pdf.Bytes.IsEmpty => new JsonObject
        {
            ["type"] = "file",
            ["file"] = new JsonObject
            {
                ["filename"] = pdf.Label ?? part.Text ?? "document.pdf",
                ["file_data"] = $"data:{pdf.MimeType};base64,{pdf.Base64}"
            }
        },
        { Url: { } link } => Text(link.ToString()),
        var media => Text(media.Text)
    };

    private static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

    private static JsonObject Image(string url) => new() { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = url } };

    private static AiToolCall? ToolCallOf(AiMessagePart part) => part.Data switch
    {
        AiToolCall call => call,
        JsonElement { ValueKind: JsonValueKind.Object } element => element.Deserialize(OpenAiWireJson.Default.AiToolCall),
        _ => null
    };

    private static JsonNode Json(string? text) => string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;

    private static string Effort(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => "minimal",
        AiReasoningEffort.Low => "low",
        AiReasoningEffort.High or AiReasoningEffort.Max => "high",
        _ => "medium"
    };

    private bool SamplingRestricted(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || Dialect.SamplingRestricted.Count == 0) return false;
        var name = model[(model.LastIndexOf('/') + 1)..];
        return Dialect.SamplingRestricted.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    // ---- the wire --------------------------------------------------------------------------------------------------

    // The layer resolved the model (Ai§3 Model); a dialect with a vision model answers an image-bearing request that
    // names only the text default with it.
    private string ChatModel(AiChatRequest request)
    {
        var model = ModelOf(request.Model);
        return Dialect.VisionModel is { } vision &&
               Ai.DefaultModels.TryGetValue(AiVerb.Chat, out var text) &&
               string.Equals(model, text, StringComparison.OrdinalIgnoreCase) &&
               request.Messages.Any(static message => message.Parts?.Any(static part => AiMedia.Of(part)?.Kind == AiMediaKind.Image) == true)
            ? vision
            : model;
    }

    private string ModelOf(string? requested)
        => !string.IsNullOrWhiteSpace(requested)
            ? requested.Trim()
            : throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                nativeCode: null,
                retrySafe: false,
                $"{Dialect.ProductLabel} needs a model: name one on the request, or set {Dialect.Section}:DefaultModel.",
                nodeId: AiFailure.NodeIdOf(Id));

    private static AiToolCall ToolCall(OpenAiToolCall call) => new()
    {
        Id = call.Id,
        Name = call.Function?.Name ?? "",
        ArgumentsJson = Arguments(call.Function?.Arguments) ?? "{}"
    };

    // A call's arguments as JSON text: the wire sends a string (whole, or a fragment while streaming), and some servers
    // send the object itself.
    private static string? Arguments(JsonElement? arguments) => arguments switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { } element => element.GetRawText()
    };

    // The client for a call. The layer met the node before calling (AiTraceScope.Through: the node and its serving
    // server serve), so the wire does not wait for it (RA13); it speaks through the client the node binds, at the server
    // a request names (another origin gets no key) or at the serving server's route.
    private AdapterHttp Call(string? route)
    {
        var node = Node;
        var http = (AiSourceSlot.Of(node)?.Serving() ?? node).Http ?? throw Unbound();
        return string.IsNullOrWhiteSpace(route) ? http : http.At(Base(Dialect, route));
    }

    private InvalidOperationException Unbound()
        => new($"The node '{AiSourceSlot.NodeId(Id)}' holds no client yet: it has not resolved its server. Call " +
               $"{Dialect.ProductLabel} through the AI layer, which waits for the node.");

    // Inference calls are declared safe to repeat (core step 1); the key and the dialect's headers are the profile's.
    private Task<HttpResponseMessage> Send(AdapterHttp http, JsonObject payload, bool stream, CancellationToken ct)
        => http.Send(HttpMethod.Post, Dialect.ChatPath, payload, OpenAiWireJson.Default.JsonObject, RetryScope.Safe, stream, neverCapture: false, ct);

    private async Task<T> Read<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false)
                   ?? throw AiFailure.Empty(Id, $"{Dialect.ProductLabel} answered with an empty body.");
        }
        catch (JsonException error)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.InvalidResponse,
                nativeCode: null,
                retrySafe: false,
                $"{Dialect.ProductLabel} answered with a body that is not the chat-completions wire's JSON.",
                innerException: error,
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    // The error codes of a failed body, most specific first: error.code (text or number), then error.type. A body in
    // another shape has none.
    private static IEnumerable<string> Codes(string body)
    {
        var codes = new List<string>(2);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in (ReadOnlySpan<string>)["code", "type"])
                {
                    if (!error.TryGetProperty(name, out var value)) continue;
                    var code = value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        _ => null
                    };
                    if (!string.IsNullOrWhiteSpace(code)) codes.Add(code);
                }
            }
        }
        catch (JsonException)
        {
        }

        return codes;
    }

    // An endpoint as the route a relative path resolves against: without a trailing /v1 when the dialect strips it.
    private static Uri Base(OpenAiWireDialect dialect, string route) => new(Normalize(dialect, route) + "/", UriKind.Absolute);

    private static string Normalize(OpenAiWireDialect dialect, string route)
    {
        var trimmed = route.Trim().TrimEnd('/');
        return dialect.StripVersionSuffix && trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^3].TrimEnd('/')
            : trimmed;
    }

    private static IReadOnlyList<string> LocalRoutes(
        OpenAiWireDialect dialect,
        OpenAiCompatibleOptions options,
        IConfiguration? configuration,
        out (string Message, string Correction)? misconfigured)
    {
        misconfigured = null;
        var name = dialect.ConnectionStringName ?? dialect.Id;
        var endpointsKey = $"{dialect.Section}:Endpoints";
        var connection = configuration?[$"ConnectionStrings:{name}"]?.Trim();
        var endpoints = options.Endpoints.Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Select(endpoint => Normalize(dialect, endpoint)).ToArray();
        if (!string.IsNullOrWhiteSpace(connection) && endpoints.Length > 0)
        {
            misconfigured = ($"{dialect.ProductLabel} placement is configured twice: ConnectionStrings:{name} and " +
                             $"{endpointsKey} both name a server.",
                $"Use ConnectionStrings:{name} for the endpoint or {endpointsKey}, not both.");
            return [];
        }

        if (endpoints.Length > 0) return endpoints;
        return [string.IsNullOrWhiteSpace(connection) ? "auto" : Normalize(dialect, connection)];
    }
}
