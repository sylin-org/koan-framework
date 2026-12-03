using Koan.AI.Catalog;
using Koan.AI.Limits;
using Koan.AI.Streaming;
using Koan.AI.Contracts;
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
/// Shared OpenAI-compatible wire protocol base for chat, SSE streaming, embeddings, model listing and source inspection.
/// Its node, declared by the AI layer from <see cref="Ai"/>, hands it the <see cref="AdapterHttp"/> every call goes
/// through: inference is <see cref="RetryScope.Safe"/>, the probe is <see cref="RetryScope.Never"/>, and a failure is
/// the AI family's <see cref="Koan.Core.Failures.AdapterFailureException"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OpenAiCompatibleAdapterBase :
    IChatStream,
    INativeSchema,
    IEmbed,
    IAiModelCatalog,
    IAiSourceInspector,
    IAdapterProbe,
    IDisposable
{
    /// <summary>The OpenAI wire's finish strings (Ai§3 Finish reason); the OpenAI connector reads the same map until
    /// the two wires merge.</summary>
    public static FinishMap WireFinish { get; } = new(
        ("stop", AiFinishReason.Stop),
        ("length", AiFinishReason.Length),
        ("tool_calls", AiFinishReason.ToolCalls),
        ("function_call", AiFinishReason.ToolCalls),
        ("content_filter", AiFinishReason.Blocked));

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

    private readonly ILogger _logger;
    private readonly OpenAiCompatibleAdapterProfile _profile;
    private readonly string _defaultModel;
    private readonly AdapterGraph _graph;
    private AdapterHttp? _probe;
    private int _disposed;

    /// <summary>
    /// Creates the wire for <paramref name="profile"/>. It builds no client: the AI layer declares its node from
    /// <see cref="Ai"/>, and the node hands it one bound to the route compose resolved and the key it found (R35): the
    /// request timeout, the <c>Koan:Ai:Retry</c> policy, the key as a bearer credential, on the host clock.
    /// <paramref name="route"/> is <see cref="Route"/>'s answer.
    /// </summary>
    protected OpenAiCompatibleAdapterBase(
        ILogger logger,
        OpenAiCompatibleAdapterProfile profile,
        AdapterGraph graph,
        OpenAiCompatibleOptions options,
        string? route,
        AiRetryOptions retry)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retry);
        _defaultModel = options.DefaultModel ?? "";
        Ai = new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = options.Priority,
            Route = route,
            Node = new AdapterProfile
            {
                Timeout = options.ReadyTimeout,
                Credential = Credential(profile, options),
                Http = AiFailure.Profile(profile.Type, SetupHint(profile), retry, TimeSpan.FromSeconds(options.RequestTimeoutSeconds)) with
                {
                    CredentialHeader = AuthorizationHeader,
                    CredentialScheme = BearerScheme
                }
            },
            DefaultLimits = profile.DefaultLimits,
            DefaultModels = string.IsNullOrWhiteSpace(options.DefaultModel)
                ? new Dictionary<AiVerb, string>()
                : new Dictionary<AiVerb, string> { [AiVerb.Chat] = options.DefaultModel.Trim(), [AiVerb.Embed] = options.DefaultModel.Trim() }
        };
    }

    /// <summary>
    /// Where a server of <paramref name="profile"/> is: the configured endpoint, else the connection string (a Zen
    /// Garden intent included, which compose resolves), else <c>auto</c> to discover it. One source has one route: both
    /// placements, or more than one endpoint, is a configuration error.
    /// </summary>
    public static string Route(
        OpenAiCompatibleAdapterProfile profile,
        OpenAiCompatibleOptions options,
        Microsoft.Extensions.Configuration.IConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        var name = ConnectionStringName(profile);
        var connection = configuration?[$"ConnectionStrings:{name}"]?.Trim();
        var endpoints = options.Endpoints.Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Select(static endpoint => endpoint.Trim()).ToArray();
        if (!string.IsNullOrWhiteSpace(connection) && endpoints.Length > 0)
        {
            throw new InvalidOperationException(
                $"{profile.ProductLabel} placement is configured twice. Use ConnectionStrings:{name} for the endpoint or " +
                $"{Section(profile)}:Endpoints, not both.");
        }

        if (endpoints.Length > 1)
        {
            throw new InvalidOperationException(
                $"{Section(profile)}:Endpoints names {endpoints.Length} endpoints; a {profile.ProductLabel} source has one. " +
                $"Keep one, or register each server as its own source under Koan:Ai:Sources.");
        }

        var route = endpoints.FirstOrDefault() ?? connection;
        return string.IsNullOrWhiteSpace(route) ? "auto" : NormalizeBase(route);
    }

    /// <summary>Where the key comes from: <c>ApiKey</c> in the connector's section. Optional: a local server may take
    /// none.</summary>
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
    public AiProfile Ai { get; }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: false);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        using var response = await http.Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ChatCompletionResponse>(body, WireJsonOptions)
                  ?? throw AiFailure.Empty(Id, $"{_profile.ProductLabel} returned an empty response.");

        var first = doc.choices?.FirstOrDefault();
        var toolCalls = first?.message?.tool_calls is { Count: > 0 }
            ? first.message.tool_calls.Select(MapToolCall).ToArray()
            : null;

        return new AiChatResponse
        {
            Text = first?.message?.content ?? "",
            Finish = WireFinish.Map(first?.finish_reason),
            NativeFinish = first?.finish_reason,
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
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: true);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await http.Send(message, RetryScope.Safe, stream: true, ct: ct).ConfigureAwait(false);

        var assembler = new AiStreamAssembler(Id, UsageShape.Cumulative);
        await foreach (var item in AiStreamReader.Read(response, AiStreamFraming.ServerSentEvents, ct).ConfigureAwait(false))
        {
            if (AiFailure.TryCreateFromStreamEvent(Id, SetupHint(_profile), item.Name, item.Data, out var failure))
            {
                throw failure!;
            }

            var chunk = item.Read<ChatCompletionChunk>(Id, WireJsonOptions);
            if (chunk.usage is { } usage)
            {
                assembler.Usage(usage.prompt_tokens, usage.completion_tokens);
            }

            var choice = chunk.choices is { Count: > 0 } choices ? choices[0] : null;
            foreach (var call in choice?.delta?.tool_calls ?? [])
            {
                assembler.ToolCallDelta(call.index, call.id, call.function?.name, ArgumentsOf(call.function?.arguments));
            }

            if (choice?.finish_reason is { Length: > 0 } finish)
            {
                assembler.Finish(WireFinish.Map(finish), finish);
            }

            if (assembler.Text(choice?.delta?.content, chunk.model) is { } text)
            {
                yield return text;
            }
        }

        yield return assembler.Final();
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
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
                  ?? throw AiFailure.Empty(Id, $"{_profile.ProductLabel} returned an empty embedding response.");

        var vectors = doc.data?.Select(d => d.embedding?.ToArray() ?? []).ToList() ?? new List<float[]>();
        if (_profile.ThrowOnEmptyEmbeddings && vectors.Count == 0)
        {
            throw AiFailure.Empty(Id, $"{_profile.ProductLabel} returned no embedding vectors.");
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
        => await ListModels(await Http(null, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<AiSourceInspection> Inspect(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        try
        {
            var models = await ListModels(ProbeClient(Base(candidate.Endpoint)), ct).ConfigureAwait(false);
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Models = models.Select(model => model.Name).Where(name => name.Length > 0).ToArray(),
                ModelsAvailable = true,
                Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase)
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
                Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase),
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

    /// <summary>Asks the server at <paramref name="route"/> for its health (or model listing), once, with no key:
    /// <see cref="Ask"/>, the probe discovery uses too.</summary>
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => Ask(ProbeClient(Base(route)), route, _profile, ct);

    /// <summary>
    /// The one probe of an OpenAI-compatible server (R19): a GET of the profile's health path, or of <c>v1/models</c>,
    /// at <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), bounded by <paramref name="ct"/>. A
    /// refusal answers Unauthenticated: the server is there. The node's reach and the connector's discovery both call it.
    /// </summary>
    public static async ValueTask<ProbeResult> Ask(
        AdapterHttp probe, string route, OpenAiCompatibleAdapterProfile profile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            var http = probe.At(Base(route));
            var path = string.IsNullOrWhiteSpace(profile.HealthProbePath) ? ModelsPath : profile.HealthProbePath.TrimStart('/');
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await http.Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached($"{profile.ProductLabel} answered /{path}.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error,
                $"Start {profile.ProductLabel} at {route}, or configure the endpoint it listens on.");
        }
    }

    // The client for a call: first use waits for the node (core 5.3), then speaks through the client it binds, at the
    // endpoint a request names (another origin gets no key) or at the node's route.
    private async ValueTask<AdapterHttp> Http(string? requestEndpoint, CancellationToken ct)
    {
        var node = _graph.Node(AiSourceSlot.NodeId(Id));
        await node.Ready(ct).ConfigureAwait(false);
        var http = node.Http ?? throw new InvalidOperationException(
            $"{_profile.ProductLabel}'s node serves without a client; its profile declares no HTTP.");
        return string.IsNullOrWhiteSpace(requestEndpoint) ? http : http.At(Base(requestEndpoint));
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _probe, null)?.Dispose();
        GC.SuppressFinalize(this);
    }

    // An endpoint as the route a relative path resolves against: without a trailing /v1, ending in a slash.
    internal static Uri Base(string endpoint) => new(NormalizeBase(endpoint) + "/", UriKind.Absolute);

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

        if (stream)
        {
            // Without it the wire reports no usage on a stream (Ai§3 Usage); the usage arrives on a last chunk.
            content["stream_options"] = new Dictionary<string, object?> { ["include_usage"] = true };
        }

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
        => new()
        {
            Id = call.id,
            Name = call.function?.name ?? "",
            ArgumentsJson = ArgumentsOf(call.function?.arguments) ?? "{}"
        };

    /// <summary>A call's arguments as JSON text: the wire sends a string (whole, or a fragment while streaming), and
    /// some servers send the object itself.</summary>
    private static string? ArgumentsOf(JsonElement? arguments) => arguments switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { } element => element.GetRawText()
    };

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
        public UsageWire? usage { get; set; }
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
        public List<ToolCallDeltaWire>? tool_calls { get; set; }
    }

    private sealed class ToolCallDeltaWire
    {
        public int index { get; set; }
        public string? id { get; set; }
        public ToolFunctionWire? function { get; set; }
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
