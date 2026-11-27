using System;
using System.Collections.Concurrent;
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
using Koan.Core.Adapters;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared OpenAI-compatible wire protocol base for chat, SSE streaming, embeddings,
/// model listing, source inspection, multi-endpoint pooling, and readiness gating.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OpenAiCompatibleAdapterBase :
    IChatAdapter,
    IEmbedAdapter,
    IAiSourceInspector,
    IAdapterReadiness,
    IAdapterReadinessConfiguration,
    IAsyncAdapterInitializer,
    IDisposable
{
    private const string ChatPath = "/v1/chat/completions";
    private const string EmbeddingsPath = "/v1/embeddings";
    private const string ModelsPath = "/v1/models";

    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly OpenAiCompatibleAdapterProfile _profile;
    private readonly OpenAiCompatibleOptions _options;
    private readonly string _defaultModel;
    private readonly AdapterReadinessConfiguration _readiness;
    private readonly AdaptersReadinessOptions _readinessDefaults;
    private readonly ReadinessStateManager _stateManager = new();
    private readonly object _initGate = new();
    private Task? _initializationTask;
    private readonly ConcurrentDictionary<string, HttpClient> _endpointClients =
        new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    protected OpenAiCompatibleAdapterBase(
        HttpClient http,
        ILogger logger,
        OpenAiCompatibleAdapterProfile profile,
        AdaptersReadinessOptions? readinessDefaults = null,
        OpenAiCompatibleOptions? resolvedOptions = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _readinessDefaults = readinessDefaults ?? new AdaptersReadinessOptions();
        _options = resolvedOptions ?? new OpenAiCompatibleOptions();
        _readiness = (_options.Readiness as AdapterReadinessConfiguration) ?? new AdapterReadinessConfiguration();

        if (_readiness.Timeout <= TimeSpan.Zero)
        {
            _readiness.Timeout = _readinessDefaults.DefaultTimeout;
        }

        _defaultModel = _options.DefaultModel ?? "";

        ApplyConfiguredBaseAddress();

        _stateManager.StateChanged += (_, args) => ReadinessStateChanged?.Invoke(this, args);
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
            await WaitForReadiness(null, ct).ConfigureAwait(false);
        }

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: false);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        AttachAuth(message);

        using var response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("{Product} chat request failed ({Status}): {Body}", _profile.ProductLabel, (int)response.StatusCode, body);
            response.EnsureSuccessStatusCode();
        }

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
        await WaitForReadiness(null, ct).ConfigureAwait(false);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model);

        var payload = BuildChatPayload(request, model, stream: true);
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        AttachAuth(message);

        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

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
            await WaitForReadiness(null, ct).ConfigureAwait(false);
        }

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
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

        AttachAuth(message);

        using var response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("{Product} embeddings request failed ({Status}): {Body}", _profile.ProductLabel, (int)response.StatusCode, body);
            response.EnsureSuccessStatusCode();
        }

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
        => await ListModels(GetHttpClientForRequest(null), ct).ConfigureAwait(false);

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
        HttpClient httpClient,
        CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, ModelsPath);
        AttachAuth(message);

        using var response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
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

    public AdapterReadinessState ReadinessState => _stateManager.State;
    public bool IsReady => _stateManager.IsReady;
    public TimeSpan ReadinessTimeout => _readiness.Timeout > TimeSpan.Zero ? _readiness.Timeout : _readinessDefaults.DefaultTimeout;

    public event EventHandler<ReadinessStateChangedEventArgs>? ReadinessStateChanged;

    public ReadinessStateManager StateManager => _stateManager;

    public Task<bool> IsReadyAsync(CancellationToken ct = default)
    {
        _ = EnsureInitializationStarted();
        return Task.FromResult(_stateManager.IsReady);
    }

    public async Task WaitForReadiness(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var initTask = EnsureInitializationStarted();

        if (_stateManager.IsReady)
        {
            return;
        }

        if (initTask.IsFaulted)
        {
            throw new AdapterNotReadyException(Id, _stateManager.State, $"{_profile.ProductLabel} readiness initialization failed.", initTask.Exception?.GetBaseException());
        }

        var effective = timeout ?? ReadinessTimeout;
        if (effective <= TimeSpan.Zero)
        {
            throw new AdapterNotReadyException(Id, _stateManager.State, $"{_profile.ProductLabel} readiness timeout is zero; readiness gating cannot wait.");
        }

        try
        {
            await _stateManager.Wait(effective, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new AdapterNotReadyException(Id, _stateManager.State, $"Timed out waiting for {_profile.ProductLabel} readiness after {effective}.", ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (initTask.IsFaulted)
        {
            throw new AdapterNotReadyException(Id, _stateManager.State, $"{_profile.ProductLabel} adapter failed during readiness initialization.", initTask.Exception?.GetBaseException() ?? ex);
        }

        if (!_stateManager.IsReady)
        {
            throw new AdapterNotReadyException(Id, _stateManager.State, $"{_profile.ProductLabel} adapter is not ready after waiting for readiness.");
        }
    }

    public ReadinessPolicy Policy => _readiness.Policy;
    public TimeSpan Timeout => _readiness.Timeout > TimeSpan.Zero ? _readiness.Timeout : _readinessDefaults.DefaultTimeout;
    public bool EnableReadinessGating => _readiness.EnableReadinessGating;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ApplyConfiguredBaseAddress();
        _ = EnsureInitializationStarted();

        try
        {
            await WaitForReadiness(ReadinessTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (AdapterNotReadyException ex)
        {
            _logger.LogWarning(ex, "[{AdapterId}] {Product} adapter not ready after initialization (state={State})", Id, _profile.ProductLabel, ReadinessState);
        }
    }

    private Task EnsureInitializationStarted()
    {
        var task = _initializationTask;
        if (task is not null)
        {
            return task;
        }

        lock (_initGate)
        {
            task = _initializationTask;
            if (task is null)
            {
                _stateManager.TransitionTo(AdapterReadinessState.Initializing);
                task = _initializationTask = InitializeReadiness();
            }
        }

        return task;
    }

    private async Task InitializeReadiness()
    {
        ApplyConfiguredBaseAddress();

        try
        {
            using var timeoutCts = new CancellationTokenSource();
            if (ReadinessTimeout > TimeSpan.Zero)
            {
                timeoutCts.CancelAfter(ReadinessTimeout);
            }

            await VerifyHealthEndpoint(timeoutCts.Token).ConfigureAwait(false);
            var defaultReady = await EnsureDefaultModelAvailable(timeoutCts.Token).ConfigureAwait(false);

            var newState = defaultReady ? AdapterReadinessState.Ready : AdapterReadinessState.Degraded;
            _stateManager.TransitionTo(newState);
        }
        catch (OperationCanceledException ex)
        {
            _stateManager.TransitionTo(AdapterReadinessState.Failed);
            _logger.LogError(ex, "[{AdapterId}] {Product} readiness timed out after {Timeout}", Id, _profile.ProductLabel, ReadinessTimeout);
            throw new InvalidOperationException($"{_profile.ProductLabel} readiness timed out after {ReadinessTimeout}.", ex);
        }
        catch (Exception ex)
        {
            _stateManager.TransitionTo(AdapterReadinessState.Failed);
            _logger.LogError(ex, "[{AdapterId}] {Product} readiness failed", Id, _profile.ProductLabel);
            throw;
        }
    }

    private async Task VerifyHealthEndpoint(CancellationToken ct)
    {
        var probePath = string.IsNullOrWhiteSpace(_profile.HealthProbePath) ? ModelsPath : _profile.HealthProbePath;
        using var request = new HttpRequestMessage(HttpMethod.Get, probePath);
        AttachAuth(request);

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private async Task<bool> EnsureDefaultModelAvailable(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_defaultModel))
        {
            return true;
        }

        try
        {
            var models = await ListModels(ct).ConfigureAwait(false);
            return models.Any(m => string.Equals(m.Name, _defaultModel, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(m.Family, _defaultModel, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{AdapterId}] Failed to verify default model '{Model}'", Id, _defaultModel);
            return false;
        }
    }

    private HttpClient GetHttpClientForRequest(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var timeoutSeconds = _options.RequestTimeoutSeconds > 0 ? _options.RequestTimeoutSeconds : 120;
            var endpoint = NormalizeBase(connectionString);
            if (_http.BaseAddress is not null &&
                string.Equals(
                    NormalizeBase(_http.BaseAddress.ToString()),
                    endpoint,
                    StringComparison.OrdinalIgnoreCase))
            {
                return _http;
            }

            return _endpointClients.GetOrAdd(endpoint, value => new HttpClient
            {
                BaseAddress = new Uri(value),
                Timeout = TimeSpan.FromSeconds(timeoutSeconds)
            });
        }

        return _http;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var client in _endpointClients.Values) client.Dispose();
        _endpointClients.Clear();
        _http.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ApplyConfiguredBaseAddress()
    {
        var configured = ResolveConfiguredBaseUrl();
        if (string.IsNullOrWhiteSpace(configured))
        {
            return;
        }

        if (!Uri.TryCreate(configured, UriKind.Absolute, out var resolved))
        {
            _logger.LogWarning("{Product} adapter: Ignoring invalid base URL '{BaseUrl}'", _profile.ProductLabel, configured);
            return;
        }

        if (_http.BaseAddress is null || !_http.BaseAddress.Equals(resolved))
        {
            _http.BaseAddress = resolved;
        }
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
        var normalized = new Uri(NormalizeBase(endpoint.ToString()), UriKind.Absolute);
        if (_http.BaseAddress is null || !_http.BaseAddress.Equals(normalized))
        {
            _http.BaseAddress = normalized;
        }
    }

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

    private void AttachAuth(HttpRequestMessage request)
    {
        var key = _options.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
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
