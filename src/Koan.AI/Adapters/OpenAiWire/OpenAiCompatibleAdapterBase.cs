using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared OpenAI-compatible wire protocol base for chat, SSE streaming, embeddings, model listing, source inspection,
/// and a node in the host's graph. It is handed an <see cref="AdapterHttp"/> (<see cref="CreateHttp"/>) and sends every
/// call through it: inference is <see cref="RetryScope.Safe"/>, the probe is <see cref="RetryScope.Never"/>, and a
/// failure is the AI family's <see cref="AiProviderException"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OpenAiCompatibleAdapterBase :
    IChatAdapter,
    IEmbedAdapter,
    IAiSourceInspector,
    IAdapterProbe,
    IDisposable
{
    private const string ChatPath = "v1/chat/completions";
    private const string EmbeddingsPath = "v1/embeddings";
    private const string ModelsPath = "v1/models";
    private const string AuthorizationHeader = "Authorization";
    private const string BearerScheme = "Bearer";

    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly AdapterHttp _root;
    private readonly ILogger _logger;
    private readonly OpenAiCompatibleAdapterProfile _profile;
    private readonly OpenAiCompatibleOptions _options;
    private readonly string _defaultModel;
    private readonly AdapterGraph _graph;
    private readonly bool _required;
    private readonly object _nodeGate = new();
    private AdapterNode? _node;
    // The client for the elected endpoint; null until one is configured or elected.
    private AdapterHttp? _http;
    private int _disposed;

    /// <summary>Creates the wire over <paramref name="http"/>, the client <see cref="CreateHttp"/> built: the request
    /// timeout, the <c>Koan:Ai:Retry</c> policy, the key as a bearer credential, on the host clock.</summary>
    protected OpenAiCompatibleAdapterBase(
        AdapterHttp http,
        ILogger logger,
        OpenAiCompatibleAdapterProfile profile,
        AdapterGraph graph,
        OpenAiCompatibleOptions? resolvedOptions = null,
        bool required = false)
    {
        _root = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _options = resolvedOptions ?? new OpenAiCompatibleOptions();
        _required = required;
        _defaultModel = _options.DefaultModel ?? "";

        if (ResolveConfiguredBaseUrl() is { } configured) SetDefaultEndpoint(new Uri(configured, UriKind.Absolute));
    }

    /// <summary>
    /// The client an adapter of <paramref name="profile"/> is handed: the request timeout, <paramref name="retry"/>, the
    /// AI family's failure map and exception, and the key <see cref="Credential"/> resolves, sent as a bearer token,
    /// with every wait on <paramref name="time"/>. It is bound to the first configured endpoint; with none it is bound to
    /// the loopback address and sends nothing until an endpoint is elected (<see cref="SetDefaultEndpoint"/>).
    /// </summary>
    public static AdapterHttp CreateHttp(
        OpenAiCompatibleAdapterProfile profile,
        OpenAiCompatibleOptions options,
        AiRetryOptions retry,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        var timeoutSeconds = options.RequestTimeoutSeconds > 0 ? options.RequestTimeoutSeconds : 120;
        var http = AiProviderFailure.Profile(profile.Type, SetupHint(profile), retry, TimeSpan.FromSeconds(timeoutSeconds)) with
        {
            CredentialHeader = AuthorizationHeader,
            CredentialScheme = BearerScheme
        };
        Credential(profile, options).TryResolve(null, out var key, out _);
        var endpoint = options.Endpoints.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
        return AdapterHttp.Create(http, endpoint is null ? Unelected : Base(endpoint), key, time);
    }

    /// <summary>Where the key comes from: <c>ApiKey</c> in the connector's section. Optional: a local server may take
    /// none. The node's profile and <see cref="CreateHttp"/> read this one declaration.</summary>
    public static CredentialResolver Credential(OpenAiCompatibleAdapterProfile profile, OpenAiCompatibleOptions options)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        return CredentialResolver.Optional.FromOptions($"{Section(profile)}:ApiKey", options.ApiKey);
    }

    public string DisplayName => _profile.DisplayName;
    public string Id => _profile.Type;
    public string Name => DisplayName;
    public string Type => _profile.Type;
    public IAiModelManager? ModelManager => null;
    public IReadOnlySet<string> Capabilities => _profile.Capabilities;

    public bool CanServe(AiChatRequest request) => true;

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        if (_profile.GateChatAndEmbedOnReadiness)
        {
            await Node.Ready(ct).ConfigureAwait(false);
        }

        var http = Http(request.InternalConnectionString);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: false);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        using var response = await http.Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ChatCompletionResponse>(body, WireJsonOptions)
                  ?? throw new InvalidOperationException($"{_profile.ProductLabel} returned an empty response.");

        var first = doc.choices?.FirstOrDefault();
        var toolCalls = first?.message?.tool_calls is { Count: > 0 }
            ? first.message.tool_calls.Select(MapToolCall).ToArray()
            : null;

        return new AiChatResponse
        {
            Text = first?.message?.content ?? "",
            FinishReason = first?.finish_reason,
            TokensIn = doc.usage?.prompt_tokens,
            TokensOut = doc.usage?.completion_tokens,
            Model = doc.model,
            AdapterId = Id,
            ToolCalls = toolCalls
        };
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Node.Ready(ct).ConfigureAwait(false);

        var http = Http(request.InternalConnectionString);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: true);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await http.Send(message, RetryScope.Safe, stream: true, ct: ct).ConfigureAwait(false);

        await foreach (var chunk in ReadServerSentEvents(response, ct).ConfigureAwait(false))
        {
            if (chunk?.choices is null || chunk.choices.Count == 0)
            {
                continue;
            }

            var delta = chunk.choices[0].delta;
            if (delta?.content is string content && content.Length > 0)
            {
                yield return new AiChatChunk
                {
                    DeltaText = content,
                    Model = chunk.model,
                    AdapterId = Id
                };
            }
        }
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        if (_profile.GateChatAndEmbedOnReadiness)
        {
            await Node.Ready(ct).ConfigureAwait(false);
        }

        var http = Http(request.InternalConnectionString);
        var model = ResolveModel(request.Model);

        var payload = new
        {
            model,
            input = request.Input.ToArray()
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, EmbeddingsPath)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, WireJsonOptions), Encoding.UTF8, "application/json")
        };

        using var response = await http.Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<EmbeddingResponse>(body, WireJsonOptions)
                  ?? throw new InvalidOperationException($"{_profile.ProductLabel} returned an empty embedding response.");

        var vectors = doc.data?.Select(d => d.embedding?.ToArray() ?? []).ToList() ?? new List<float[]>();
        if (_profile.ThrowOnEmptyEmbeddings && vectors.Count == 0)
        {
            throw new InvalidOperationException($"{_profile.ProductLabel} returned no embedding vectors.");
        }

        var dimension = vectors.FirstOrDefault()?.Length ?? 0;

        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = doc.model,
            Dimension = dimension
        };
    }

    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => await ListModels(Http(null), ct).ConfigureAwait(false);

    public async Task<AiSourceInspection> Inspect(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        try
        {
            var models = await ListModels(Http(candidate.Endpoint), ct).ConfigureAwait(false);
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Models = models.Select(model => model.Name).Where(name => name.Length > 0).ToArray(),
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

    private async Task<IReadOnlyList<AiModelDescriptor>> ListModels(
        AdapterHttp http,
        CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, ModelsPath);
        using var response = await http.Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ModelsResponse>(body, WireJsonOptions);
        if (doc?.data is null)
        {
            return [];
        }

        return doc.data.Select(m => new AiModelDescriptor
        {
            Name = m.id ?? "",
            Family = m.owned_by,
            AdapterId = Id,
            AdapterType = Type
        }).ToList();
    }

    /// <summary>
    /// This adapter's node in the host's graph (core layer 5.2): its route is the configured or elected endpoint, its
    /// probe is <see cref="Probe"/>, and a validate step degrades it when the default model is not listed. Declared on
    /// first need, once the endpoint is known.
    /// </summary>
    public AdapterNode Node
    {
        get
        {
            var node = Volatile.Read(ref _node);
            if (node is not null) return node;
            lock (_nodeGate)
            {
                return _node ??= _graph.Declare(new NodeDeclaration($"ai:{_profile.Type}", "ai")
                {
                    Required = _required,
                    Route = Volatile.Read(ref _http) is { } http ? NormalizeBase(http.Route.ToString()) : null,
                    Owner = this,
                    Steps = [new DefaultModelStep(this)],
                    Profile = new AdapterProfile
                    {
                        Timeout = _options.ReadyTimeout > TimeSpan.Zero ? _options.ReadyTimeout : TimeSpan.FromSeconds(30),
                        Credential = Credential(_profile, _options)
                    }
                });
            }
        }
    }

    /// <summary>Asks the server at <paramref name="route"/> for its health (or model listing), with this adapter's key,
    /// once: bounded by <paramref name="ct"/> and the client's timeout on the host clock.</summary>
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(_profile.HealthProbePath) ? ModelsPath : _profile.HealthProbePath.TrimStart('/');
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await _root.At(Base(route)).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached($"{_profile.ProductLabel} answered /{path}.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error,
                $"Start {_profile.ProductLabel} at {route}, or configure the endpoint it listens on.");
        }
    }

    /// <summary>Degrades the node when the configured default model is not listed by the server.</summary>
    private sealed class DefaultModelStep(OpenAiCompatibleAdapterBase owner) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "openai-compatible.default-model";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var model = owner._defaultModel;
            if (string.IsNullOrWhiteSpace(model)) return StepVerdict.Fine;
            try
            {
                var models = await owner.ListModels(owner.Http(null), ct).ConfigureAwait(false);
                if (models.Any(m => string.Equals(m.Name, model, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(m.Family, model, StringComparison.OrdinalIgnoreCase)))
                    return StepVerdict.Fine;
                return StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"{owner._profile.ProductLabel} does not list the default model '{model}'.",
                    "Load the model on the server, or set DefaultModel to one it lists.");
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                return StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"{owner._profile.ProductLabel} could not list its models: {error.Message}",
                    "Check that the server answers /v1/models with this key.");
            }
        }
    }

    // The client for a call: the endpoint a request names, or the elected one. One handler serves every endpoint.
    private AdapterHttp Http(string? requestEndpoint)
    {
        if (!string.IsNullOrWhiteSpace(requestEndpoint)) return _root.At(Base(requestEndpoint));
        return Volatile.Read(ref _http) ?? throw new InvalidOperationException(
            $"{_profile.ProductLabel} has no endpoint: none is configured and none was elected. Configure " +
            $"{Section(_profile)}:Endpoints or ConnectionStrings:{ConnectionStringName(_profile)}, or start " +
            $"{_profile.ProductLabel} where discovery looks.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _root.Dispose();
        GC.SuppressFinalize(this);
    }

    private string? ResolveConfiguredBaseUrl()
    {
        var endpoint = _options.Endpoints
            .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
        return string.IsNullOrWhiteSpace(endpoint) ? null : NormalizeBase(endpoint);
    }

    internal void SetDefaultEndpoint(Uri? endpoint)
    {
        if (endpoint is null) return;
        var target = Base(endpoint.ToString());
        if (Volatile.Read(ref _http) is not { } current || !current.Route.Equals(target))
            Volatile.Write(ref _http, target.Equals(_root.Route) ? _root : _root.At(target));

        _ = Node;
    }

    // The loopback anchor of a client built before any endpoint is known; nothing is sent to it.
    private static readonly Uri Unelected = new("http://127.0.0.1/");

    // An endpoint as the route a relative path resolves against: without a trailing /v1, ending in a slash.
    private static Uri Base(string endpoint) => new(NormalizeBase(endpoint) + "/", UriKind.Absolute);

    private static string Section(OpenAiCompatibleAdapterProfile profile)
        => string.IsNullOrWhiteSpace(profile.ConfigurationSection)
            ? $"Koan:Ai:{ConnectionStringName(profile)}"
            : profile.ConfigurationSection;

    private static string ConnectionStringName(OpenAiCompatibleAdapterProfile profile)
        => string.IsNullOrWhiteSpace(profile.ConnectionStringName) ? profile.Type : profile.ConnectionStringName;

    private static string SetupHint(OpenAiCompatibleAdapterProfile profile)
        => $"Check that {profile.ProductLabel} is running at the configured endpoint ({Section(profile)}:Endpoints or " +
           $"ConnectionStrings:{ConnectionStringName(profile)}), and set {Section(profile)}:ApiKey when it requires a key.";

    private static string NormalizeBase(string baseUrl)
    {
        var trimmed = baseUrl.TrimEnd('/');
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^3].TrimEnd('/');
        }

        return trimmed;
    }

    private string ResolveModel(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested;
        }

        if (!string.IsNullOrWhiteSpace(_defaultModel))
        {
            return _defaultModel;
        }

        throw new InvalidOperationException($"{_profile.ProductLabel} adapter requires a model name when no default is configured.");
    }

    protected string BuildChatPayload(AiChatRequest request, string model, bool stream)
    {
        var content = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["stream"] = stream,
            ["messages"] = request.Messages.Select(MapMessage).ToArray()
        };

        if (request.Tools is { Count: > 0 })
        {
            content["tools"] = request.Tools.Select(t => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["type"] = "function",
                ["function"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = ParseSchemaElement(t.ParametersSchema)
                }
            }).ToArray();
        }

        var options = request.Options;
        if (options is not null)
        {
            if (options.Temperature is double temperature)
            {
                content["temperature"] = temperature;
            }

            if (options.TopP is double topP)
            {
                content["top_p"] = topP;
            }

            if (options.MaxOutputTokens is int maxTokens)
            {
                content["max_tokens"] = maxTokens;
            }

            if (options.Stop is { Length: > 0 } stop)
            {
                content["stop"] = stop;
            }

            if (options.Seed is int seed)
            {
                content["seed"] = seed;
            }

            if (options.ResponseSchema is JsonElement schemaElement)
            {
                content["response_format"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["name"] = string.IsNullOrWhiteSpace(options.ResponseSchemaName) ? "koan_output" : options.ResponseSchemaName,
                        ["strict"] = true,
                        ["schema"] = schemaElement
                    }
                };
            }
            else if (!string.IsNullOrWhiteSpace(options.ResponseFormat))
            {
                if (options.ResponseFormat.Equals("json", StringComparison.OrdinalIgnoreCase) ||
                    options.ResponseFormat.Equals("json_object", StringComparison.OrdinalIgnoreCase))
                {
                    content["response_format"] = new { type = "json_object" };
                }
                else if (options.ResponseFormat.Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    content["response_format"] = new { type = "text" };
                }
            }

            if (options.VendorOptions is { Count: > 0 } vendorOptions)
            {
                foreach (var kvp in vendorOptions)
                {
                    if (kvp.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    {
                        content.Remove(kvp.Key);
                        continue;
                    }

                    content[kvp.Key] = kvp.Value;
                }
            }
        }

        return JsonSerializer.Serialize(content, WireJsonOptions);
    }

    private static JsonElement ParseSchemaElement(string? schema)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(schema) ? "{}" : schema);
        return doc.RootElement.Clone();
    }

    private static object MapMessage(AiMessage message)
    {
        if (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            var toolEntry = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["role"] = "tool",
                ["content"] = message.Content
            };

            if (!string.IsNullOrWhiteSpace(message.ToolCallId))
            {
                toolEntry["tool_call_id"] = message.ToolCallId;
            }

            if (!string.IsNullOrWhiteSpace(message.Name))
            {
                toolEntry["name"] = message.Name;
            }

            return toolEntry;
        }

        if (message.Parts is { Count: > 0 })
        {
            var toolCalls = message.Parts
                .Where(static p => p.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
                .Select(static p => p.Data as AiToolCall)
                .Where(static c => c is not null)
                .Select(static c => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["id"] = c!.Id ?? c.Name,
                    ["type"] = "function",
                    ["function"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["name"] = c.Name,
                        ["arguments"] = c.ArgumentsJson
                    }
                })
                .ToArray();

            if (toolCalls.Length > 0)
            {
                var textContent = string.Concat(message.Parts
                    .Where(static p => p.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && p.Text is not null)
                    .Select(static p => p.Text));

                var assistantEntry = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["role"] = message.Role,
                    ["tool_calls"] = toolCalls
                };

                if (!string.IsNullOrEmpty(textContent))
                {
                    assistantEntry["content"] = textContent;
                }
                else if (!string.IsNullOrEmpty(message.Content))
                {
                    assistantEntry["content"] = message.Content;
                }

                return assistantEntry;
            }

            var parts = message.Parts.Select(MapMessagePart).ToArray();

            return new
            {
                role = message.Role,
                content = parts
            };
        }

        return new
        {
            role = message.Role,
            content = message.Content
        };
    }

    private static object MapMessagePart(AiMessagePart part)
    {
        if (part.Type.Equals("image", StringComparison.OrdinalIgnoreCase))
        {
            var url = ResolveImageUrl(part);
            if (!string.IsNullOrWhiteSpace(url))
            {
                return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["type"] = "image_url",
                    ["image_url"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["url"] = url
                    }
                };
            }
        }

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["type"] = part.Type.Equals("image", StringComparison.OrdinalIgnoreCase) ? "text" : part.Type,
            ["text"] = part.Text ?? ""
        };
    }

    private static string? ResolveImageUrl(AiMessagePart part)
    {
        var mime = string.IsNullOrWhiteSpace(part.MimeType) ? "image/jpeg" : part.MimeType;
        if (part.Data is byte[] bytes)
        {
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }

        if (part.Data is ReadOnlyMemory<byte> memory)
        {
            return $"data:{mime};base64,{Convert.ToBase64String(memory.Span)}";
        }

        if (part.Data is string str && !string.IsNullOrWhiteSpace(str))
        {
            if (str.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                str.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                str.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return str;
            }

            return $"data:{mime};base64,{str}";
        }

        return null;
    }

    private static AiToolCall MapToolCall(ToolCallWire call)
    {
        var argsJson = call.function?.arguments switch
        {
            null => "{}",
            { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => "{}",
            { ValueKind: JsonValueKind.String } str => str.GetString() ?? "{}",
            { } element => element.GetRawText()
        };

        return new AiToolCall
        {
            Id = call.id,
            Name = call.function?.name ?? "",
            ArgumentsJson = argsJson
        };
    }


    private async IAsyncEnumerable<ChatCompletionChunk?> ReadServerSentEvents(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = line.Substring("data:".Length).Trim();
                if (payload == "[DONE]")
                {
                    yield break;
                }

                if (string.IsNullOrWhiteSpace(payload))
                {
                    continue;
                }

                ChatCompletionChunk? chunk = null;
                try
                {
                    chunk = JsonSerializer.Deserialize<ChatCompletionChunk>(payload, WireJsonOptions);
                }
                catch (JsonException ex)
                {
                    _logger.LogDebug(ex, "Failed to deserialize {Product} stream payload: {Payload}", _profile.ProductLabel, payload);
                }

                if (chunk is not null)
                {
                    yield return chunk;
                }
            }
        }
    }

    private sealed class ChatCompletionResponse
    {
        public string? id { get; set; }
        public string? @object { get; set; }
        public long created { get; set; }
        public string? model { get; set; }
        public List<ChatChoice>? choices { get; set; }
        public UsageWire? usage { get; set; }
    }

    private sealed class ChatChoice
    {
        public int index { get; set; }
        public ChatMessage? message { get; set; }
        public string? finish_reason { get; set; }
    }

    private sealed class ChatMessage
    {
        public string? role { get; set; }
        public string? content { get; set; }
        public List<ToolCallWire>? tool_calls { get; set; }
    }

    private sealed class ToolCallWire
    {
        public string? id { get; set; }
        public string? type { get; set; }
        public ToolFunctionWire? function { get; set; }
    }

    private sealed class ToolFunctionWire
    {
        public string? name { get; set; }
        public JsonElement? arguments { get; set; }
    }

    private sealed class UsageWire
    {
        public int? prompt_tokens { get; set; }
        public int? completion_tokens { get; set; }
    }

    private sealed class ChatCompletionChunk
    {
        public string? id { get; set; }
        public string? @object { get; set; }
        public long created { get; set; }
        public string? model { get; set; }
        public List<ChatChoiceDelta>? choices { get; set; }
    }

    private sealed class ChatChoiceDelta
    {
        public int index { get; set; }
        public ChatDelta? delta { get; set; }
        public string? finish_reason { get; set; }
    }

    private sealed class ChatDelta
    {
        public string? role { get; set; }
        public string? content { get; set; }
    }

    private sealed class EmbeddingResponse
    {
        public string? @object { get; set; }
        public List<EmbeddingData>? data { get; set; }
        public string? model { get; set; }
    }

    private sealed class EmbeddingData
    {
        public string? @object { get; set; }
        public int index { get; set; }
        public IList<float>? embedding { get; set; }
    }

    private sealed class ModelsResponse
    {
        public string? @object { get; set; }
        public List<ModelItem>? data { get; set; }
    }

    private sealed class ModelItem
    {
        public string? id { get; set; }
        public string? owned_by { get; set; }
    }
}
