using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.AI.Adapters;
using Koan.AI.Catalog;
using Koan.AI.Connector.Ollama.Infrastructure;
using Koan.AI.Connector.Ollama.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.AI.Connector.Ollama;

/// <summary>
/// Ollama on its native API (Ai§2): what is Ollama's own and nothing else. The layer resolves the model, reads media,
/// frames and assembles the stream, splits an embedding batch, gates and records the call, and provisions a missing
/// default model through this adapter's <see cref="IAiModelManager"/>; the node holds the client and its route children
/// the servers. This adapter keeps <c>api/chat</c>, <c>api/embed</c>, <c>api/tags</c>, <c>api/pull</c> and
/// <c>api/delete</c>, the <c>options</c> names and their aliases, <c>think</c>, <c>format</c>, the NDJSON line map, its
/// failure codes and its finish map.
/// </summary>
internal sealed class OllamaAdapter
    : IChatStream, IToolCalls, INativeSchema, IEmbed, IAiModelCatalog, IAiModelManager, IAdapterProbe, IDisposable
{
    /// <summary>Ollama's <c>done_reason</c> values (Ai§3 Finish reason). Ollama answers a tool call with <c>stop</c>, so
    /// an answer that carries tool calls finishes <see cref="AiFinishReason.ToolCalls"/>.</summary>
    internal static FinishMap Finishes { get; } = new(
        ("stop", AiFinishReason.Stop),
        ("length", AiFinishReason.Length));

    /// <summary>Ollama's failures: its error body is a bare <c>{"error": "..."}</c> with no code, so its statuses are its
    /// codes. A missing model is 404; a full queue is 503.</summary>
    internal static FailureMap Failures { get; } = new(
        ("400", AdapterFailureKind.InvalidRequest),
        ("404", AdapterFailureKind.NotFound),
        ("503", AdapterFailureKind.Overloaded));

    // Every model Ollama serves takes images and tools and constrains to a schema as far as the server can tell; an
    // embedding call takes one input (Ai§4 IEmbed), and the layer splits a larger batch.
    private static readonly AiModelLimits Limits = new() { Sees = true, CallsTools = true, Constrains = true, MaxBatch = 1 };

    private readonly AdapterGraph _graph;
    private AdapterNode? _node;
    private AdapterHttp? _probe;

    /// <summary>The adapter for <paramref name="options"/>; its node, declared by the AI layer in
    /// <paramref name="graph"/>, holds the client bound to the server, with <paramref name="retry"/>.
    /// <paramref name="configuration"/> supplies <c>ConnectionStrings:Ollama</c>.</summary>
    public OllamaAdapter(AdapterGraph graph, OllamaOptions options, AiRetryOptions retry, IConfiguration? configuration = null)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retry);
        Ai = new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = options.Priority,
            MaxConcurrent = options.MaxConcurrentRequests,
            // The last line of an answer counts the prompt and the answer.
            Usage = UsageShape.Cumulative,
            Routes = Routes(options, configuration, out var misconfigured),
            RouteSetting = Constants.Configuration.Endpoints,
            Misconfigured = misconfigured,
            Node = new AdapterProfile
            {
                Credential = CredentialResolver.NoneExpected,
                Http = AiFailure.Profile(
                    Constants.Adapter.Type,
                    Constants.Adapter.SetupHint,
                    retry,
                    TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0
                        ? options.RequestTimeoutSeconds
                        : Constants.Defaults.RequestTimeoutSeconds), Failures) with
                {
                    Failures = Failures,
                    ReadCodes = null
                }
            },
            DefaultLimits = Limits,
            DefaultModels = string.IsNullOrWhiteSpace(options.DefaultModel)
                ? new Dictionary<AiVerb, string>()
                : new Dictionary<AiVerb, string>
                {
                    [AiVerb.Chat] = options.DefaultModel.Trim(),
                    [AiVerb.Embed] = options.DefaultModel.Trim()
                }
        };
    }

    public string Id => Constants.Adapter.Type;
    public string Name => "Ollama AI Provider";
    public string Type => Constants.Adapter.Type;
    public AiProfile Ai { get; }

    /// <summary>Pull and delete are Ollama's own: the layer's provision step installs a missing default model through
    /// it, and the web surface's model operations reach it.</summary>
    public IAiModelManager? ModelManager => this;

    private AdapterNode Node => _node ??= _graph.Node(AiSourceSlot.NodeId(Id));

    /// <summary>
    /// Where the Ollama servers are, in the order a call tries them: the configured endpoints, else
    /// <c>ConnectionStrings:Ollama</c> (a Zen Garden intent included, which compose resolves), else <c>auto</c> to
    /// discover one. Both placements is a configuration problem, which leaves no route and says why in
    /// <paramref name="misconfigured"/> (compose makes it the node's verdict).
    /// </summary>
    internal static IReadOnlyList<string> Routes(
        OllamaOptions options,
        IConfiguration? configuration,
        out (string Message, string Correction)? misconfigured)
    {
        ArgumentNullException.ThrowIfNull(options);
        misconfigured = null;
        var connection = configuration?.GetConnectionString(Constants.Configuration.ConnectionStringName)?.Trim();
        var endpoints = options.Endpoints.Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Select(static endpoint => endpoint.Trim()).ToArray();
        if (!string.IsNullOrWhiteSpace(connection) && endpoints.Length > 0)
        {
            misconfigured = ("Ollama placement is configured twice: ConnectionStrings:Ollama and " +
                             $"{Constants.Configuration.Endpoints} both name a server.",
                $"Use ConnectionStrings:Ollama for the endpoint or {Constants.Configuration.Endpoints}, not both.");
            return [];
        }

        if (endpoints.Length > 0) return endpoints;
        return [string.IsNullOrWhiteSpace(connection) ? "auto" : connection];
    }

    // ---- reach ---------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => Ask(ProbeClient(), route, ct);

    /// <summary>The one Ollama probe, for the node and for discovery: a GET of the installed-model listing at
    /// <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), once.</summary>
    internal static async ValueTask<ProbeResult> Ask(AdapterHttp probe, string route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Adapter.TagsPath);
            using var response = await probe.At(Base(route)).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("Ollama answered its model listing.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Start Ollama at {route}, or configure the endpoint it listens on.");
        }
    }

    // The probe's client: no retry, no key, one connection pool for every route it is asked about, on the host's clock.
    private AdapterHttp ProbeClient()
    {
        var http = Volatile.Read(ref _probe);
        if (http is not null) return http;
        var created = AdapterHttp.Create(
            new HttpProfile { Timeout = Ai.Node.Timeout }, new Uri("http://localhost/"), credential: null, _graph.Time);
        http = Interlocked.CompareExchange(ref _probe, created, null) ?? created;
        if (!ReferenceEquals(http, created)) created.Dispose();
        return http;
    }

    public void Dispose() => Interlocked.Exchange(ref _probe, null)?.Dispose();

    // ---- chat ----------------------------------------------------------------------------------------------------

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(request.Model);
        using var response = await Post(Http(request.InternalConnectionString), Constants.Adapter.ChatPath,
            Payload(request, model, stream: false), stream: false, ct).ConfigureAwait(false);
        var answer = await Read(response, OllamaJson.Default.WireChat, ct).ConfigureAwait(false);
        if (answer.Message is not { } message) throw AiFailure.Empty(Id, "Ollama answered without a message.");

        var calls = (message.ToolCalls ?? []).Select(Call).ToArray();
        return new AiChatResponse
        {
            Text = message.Content ?? "",
            Finish = calls.Length > 0 ? AiFinishReason.ToolCalls : Finishes.Map(answer.DoneReason),
            NativeFinish = answer.DoneReason,
            TokensIn = answer.PromptEvalCount,
            TokensOut = answer.EvalCount,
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
        var model = ModelOf(request.Model);
        var http = Http(request.InternalConnectionString);
        var profile = http.Profile;
        using var response = await Post(http, Constants.Adapter.ChatPath,
            Payload(request, model, stream: true), stream: true, ct).ConfigureAwait(false);

        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, model);
        var calls = 0;
        await foreach (var item in AiStreamReader.Read(response, AiStreamFraming.JsonLines, ct).ConfigureAwait(false))
        {
            if (AiFailure.TryCreateFromStreamEvent(Id, Constants.Adapter.SetupHint, null, item.Data, out var failure,
                profile))
                throw failure;

            var line = item.Read(Id, OllamaJson.Default.WireChat);
            foreach (var call in line.Message?.ToolCalls ?? [])
                answer.ToolCallDelta(calls++, call.Id, call.Function?.Name, Arguments(call.Function));
            if (answer.Text(line.Message?.Content, line.Model) is { } chunk) yield return chunk;
            if (!line.Done) continue;

            answer.Finish(calls > 0 ? AiFinishReason.ToolCalls : Finishes.Map(line.DoneReason), line.DoneReason);
            answer.Usage(line.PromptEvalCount, line.EvalCount);
            break;
        }

        yield return answer.Final();
    }

    // ---- embed ---------------------------------------------------------------------------------------------------

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(request.Model);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonArray([.. request.Input.Select(static text => (JsonNode?)text)])
        };
        using var response = await Post(Http(request.InternalConnectionString), Constants.Adapter.EmbedPath, payload,
            stream: false, ct).ConfigureAwait(false);
        var answer = await Read(response, OllamaJson.Default.WireEmbed, ct).ConfigureAwait(false);
        var vectors = answer.Embeddings ?? [];
        if (vectors.Count != request.Input.Count || vectors.Any(static vector => vector is not { Length: > 0 }))
            throw AiFailure.Empty(Id, $"Ollama answered {vectors.Count} embedding(s) for {request.Input.Count} input(s).");

        return new AiEmbeddingsResponse
        {
            Vectors = [.. vectors],
            Model = answer.Model ?? model,
            Dimension = vectors.Count > 0 ? vectors[0].Length : null,
            TokensIn = answer.PromptEvalCount
        };
    }

    // ---- models --------------------------------------------------------------------------------------------------

    /// <summary>The installed models <c>api/tags</c> lists, each stating its limits. It runs inside the node's validate
    /// step, so it speaks to the serving server through the node's client without waiting for the node.</summary>
    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Adapter.TagsPath);
        using var response = await Http(null).Send(request, ct: ct).ConfigureAwait(false);
        var listed = await Read(response, OllamaJson.Default.WireTags, ct).ConfigureAwait(false);
        return (listed.Models ?? []).Select(tag => Descriptor(tag.Name ?? "", tag.Model)).ToList();
    }

    /// <summary>Pulls <paramref name="request"/>'s model (<c>api/pull</c>, not streamed) on the serving server.</summary>
    public async Task<AiModelOperationResult> EnsureInstalled(AiModelOperationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = request.Model?.Trim() ?? "";
        if (model.Length == 0) return AiModelOperationResult.Failed("Model name is required.");
        if (!string.IsNullOrWhiteSpace(request.Version) && !model.Contains(':')) model = $"{model}:{request.Version.Trim()}";

        var payload = new JsonObject { ["model"] = model, ["stream"] = false };
        if (request.Parameters?.TryGetValue("insecure", out var insecure) == true && bool.TryParse(insecure, out var allowed) && allowed)
            payload["insecure"] = true;

        try
        {
            using var response = await Post(Http(null), Constants.Adapter.PullPath, payload, stream: false, ct).ConfigureAwait(false);
            var status = await Read(response, OllamaJson.Default.WireStatus, ct).ConfigureAwait(false);
            return status.Error is { Length: > 0 } error
                ? AiModelOperationResult.Failed($"Ollama could not pull '{model}': {error}")
                : AiModelOperationResult.Succeeded(Descriptor(model, null), performed: true, $"Ollama pulled '{model}'.");
        }
        catch (AdapterFailureException failure)
        {
            return AiModelOperationResult.Failed(failure.Message);
        }
    }

    /// <summary>Pulls the model again: Ollama fetches only what changed.</summary>
    public Task<AiModelOperationResult> Refresh(AiModelOperationRequest request, CancellationToken ct = default)
        => EnsureInstalled(request, ct);

    /// <summary>Deletes <paramref name="request"/>'s model (<c>api/delete</c>) on the serving server.</summary>
    public async Task<AiModelOperationResult> Flush(AiModelOperationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = request.Model?.Trim() ?? "";
        if (model.Length == 0) return AiModelOperationResult.Failed("Model name is required.");

        using var message = new HttpRequestMessage(HttpMethod.Delete, Constants.Adapter.DeletePath)
        {
            Content = JsonContent.Create(new JsonObject { ["model"] = model }, OllamaJson.Default.JsonObject)
        };
        try
        {
            using var response = await Http(null).Send(message, ct: ct).ConfigureAwait(false);
            return AiModelOperationResult.Succeeded(Descriptor(model, null), performed: true, $"Ollama deleted '{model}'.");
        }
        catch (AdapterFailureException failure)
        {
            return AiModelOperationResult.Failed(failure.Message);
        }
    }

    public Task<IReadOnlyList<AiModelDescriptor>> ListManagedModels(CancellationToken ct = default) => ListModels(ct);

    private AiModelDescriptor Descriptor(string name, string? family) => new()
    {
        Name = name,
        Aliases = name.EndsWith(Constants.Adapter.LatestTag, StringComparison.OrdinalIgnoreCase)
            ? [name[..^Constants.Adapter.LatestTag.Length]]
            : [],
        Family = family,
        AdapterId = Id,
        AdapterType = Type,
        Limits = Limits
    };

    // ---- the chat payload ----------------------------------------------------------------------------------------

    private JsonObject Payload(AiChatRequest request, string model, bool stream)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray([.. request.Messages.Select(message => (JsonNode)Message(message))]),
            ["stream"] = stream
        };

        if (request.Tools is { Count: > 0 } tools)
        {
            payload["tools"] = new JsonArray([.. tools.Select(static tool => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? "",
                    ["parameters"] = Json(tool.ParametersSchema)
                }
            })]);
        }

        if (request.Options is not { } options) return payload;

        if (options.Think is bool think) payload["think"] = think;
        if (options.ResponseSchema is JsonElement schema) payload["format"] = JsonNode.Parse(schema.GetRawText());
        else if (options.ResponseFormat?.Contains("json", StringComparison.OrdinalIgnoreCase) == true) payload["format"] = "json";

        var sampling = new JsonObject();
        if (options.Temperature is double temperature) sampling["temperature"] = temperature;
        if (options.TopP is double topP) sampling["top_p"] = topP;
        if (options.MaxOutputTokens is int maxTokens) sampling["num_predict"] = maxTokens;
        if (options.Stop is { Length: > 0 } stop) sampling["stop"] = new JsonArray([.. stop.Select(static s => (JsonNode?)s)]);
        if (options.Seed is int seed) sampling["seed"] = seed;
        // Vendor options are Ollama's model options, under their own names or a common alias.
        VendorOptionsOverlay.Apply(sampling,
            options.VendorOptions?.Select(static option => KeyValuePair.Create(OptionName(option.Key), option.Value)), Id);
        if (sampling.Count > 0) payload["options"] = sampling;
        return payload;
    }

    // One message: its text, its images as base64, an earlier assistant turn's tool calls, and a tool result's name.
    private JsonObject Message(AiMessage message)
    {
        var text = new StringBuilder();
        var images = new JsonArray();
        var calls = new JsonArray();
        foreach (var part in message.Parts ?? [])
        {
            if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
            {
                if (ToolCallOf(part) is { } call)
                    calls.Add(new JsonObject { ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = Json(call.ArgumentsJson) } });
                continue;
            }

            if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
            {
                text.Append(part.Text ?? Serialized(part.Data));
                continue;
            }

            switch (AiMedia.Of(part))
            {
                case null:
                    text.Append(part.Text);
                    break;
                case { Kind: AiMediaKind.Image } image when !image.Bytes.IsEmpty:
                    images.Add(image.Base64);
                    break;
                case { Kind: AiMediaKind.Text } document:
                    text.Append(document.Text);
                    break;
                case var media:
                    throw new AdapterFailureException(
                        AdapterFailureKind.InvalidRequest,
                        nativeCode: null,
                        retrySafe: false,
                        $"Ollama takes images as bytes and text; a {media.Kind.ToString().ToLowerInvariant()} " +
                        $"({media.MimeType}{(media.Url is null ? "" : ", a link")}) cannot be sent. Attach the image's bytes, or send the content as text.",
                        nodeId: AiFailure.NodeIdOf(Id));
            }
        }

        var entry = new JsonObject
        {
            ["role"] = message.Role.ToLowerInvariant(),
            ["content"] = text.Length > 0 ? text.ToString() : message.Content ?? ""
        };
        if (images.Count > 0) entry["images"] = images;
        if (calls.Count > 0) entry["tool_calls"] = calls;
        if (entry["role"]!.GetValue<string>() == "tool" && !string.IsNullOrWhiteSpace(message.Name)) entry["tool_name"] = message.Name;
        return entry;
    }

    /// <summary>Ollama's name for a model option a caller may spell another way (<c>max_tokens</c> is
    /// <c>num_predict</c>); any other name is Ollama's own and passes as written.</summary>
    private static string OptionName(string key)
    {
        var name = key.Trim();
        return name.ToLowerInvariant() switch
        {
            "temp" or "temperature" => "temperature",
            "topp" or "top_p" => "top_p",
            "max_tokens" or "max_new_tokens" or "maxoutputtokens" or "max_output_tokens" or "num_predict" => "num_predict",
            "stop_sequences" or "stopsequences" or "stops" or "stop" => "stop",
            "seed" => "seed",
            _ => name
        };
    }

    private static AiToolCall Call(WireToolCall call) => new()
    {
        Id = call.Id,
        Name = call.Function?.Name ?? "",
        ArgumentsJson = Arguments(call.Function)
    };

    private static string Arguments(WireFunction? function) => function?.Arguments switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => "{}",
        { ValueKind: JsonValueKind.String } text => text.GetString() ?? "{}",
        { } element => element.GetRawText()
    };

    private static AiToolCall? ToolCallOf(AiMessagePart part) => part.Data switch
    {
        AiToolCall call => call,
        JsonElement { ValueKind: JsonValueKind.Object } element => element.Deserialize(OllamaJson.Default.AiToolCall),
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

    // ---- the wire ------------------------------------------------------------------------------------------------

    private string ModelOf(string? model)
        => !string.IsNullOrWhiteSpace(model)
            ? model.Trim()
            : throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                nativeCode: null,
                retrySafe: false,
                "Ollama needs a model: name one on the request, or set Koan:Ai:Ollama:DefaultModel.",
                nodeId: AiFailure.NodeIdOf(Id));

    // The client for a call, with no wait of its own: a call through the layer has already met the node and carries the
    // serving server's route; with none (the catalog, inside the node's own run, or a direct call) the serving server's.
    private AdapterHttp Http(string? endpoint)
    {
        var node = Node;
        var http = node.Http ?? throw new InvalidOperationException(
            "The Ollama node holds no client yet: its server is not resolved. Set ConnectionStrings:Ollama or " +
            "Koan:Ai:Ollama:Endpoints (for example [\"http://localhost:11434\"]) to pin the server.");
        var route = string.IsNullOrWhiteSpace(endpoint) ? (AiSourceSlot.Of(node)?.Serving() ?? node).Route : endpoint;
        return string.IsNullOrWhiteSpace(route) ? http : http.At(Base(route));
    }

    // Inference and pull are safe to repeat (core step 1).
    private static Task<HttpResponseMessage> Post(AdapterHttp http, string path, JsonObject payload, bool stream, CancellationToken ct)
        => http.Send(HttpMethod.Post, path, payload, OllamaJson.Default.JsonObject, RetryScope.Safe, stream, neverCapture: false, ct);

    private async Task<T> Read<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false)
                   ?? throw AiFailure.Empty(Id, "Ollama answered with an empty body.");
        }
        catch (JsonException error)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.InvalidResponse,
                nativeCode: null,
                retrySafe: false,
                "Ollama answered with a body that is not its JSON.",
                innerException: error,
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    // A server address as the route a relative path resolves against: ending in a slash.
    private static Uri Base(string route) => new(route.Trim().TrimEnd('/') + "/", UriKind.Absolute);
}
