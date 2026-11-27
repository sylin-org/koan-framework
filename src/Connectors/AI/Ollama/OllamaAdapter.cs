using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Contracts;
using Koan.AI.Connector.Ollama.Options;

namespace Koan.AI.Connector.Ollama;

internal sealed class OllamaAdapter : IChatAdapter, IEmbedAdapter, IAiSourceInspector, IDisposable
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly ILogger<OllamaAdapter> _logger;
    private readonly OllamaOptions _options;
    private readonly string _defaultModel;
    private readonly SemaphoreSlim? _concurrencyLimiter;
    private readonly ConcurrentDictionary<string, HttpClient> _endpointClients =
        new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    public string Id => Infrastructure.Constants.Adapter.Type;
    public string Name => "Ollama AI Provider";
    public string Type => Infrastructure.Constants.Adapter.Type;

    public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AiCapability.Chat,
        AiCapability.Embed,
        AiCapability.Vision,
        AiCapability.Streaming,
        AiCapability.Tools,
        AiCapability.JsonMode,
        AiCapability.JsonSchema,
        AiCapability.Pull,
        AiCapability.ModelRemove,
        AiCapability.ModelList,
        AiCapability.ServeGGUF,
    };

    public IAiModelManager? ModelManager => _modelManager ??= new OllamaModelManager(_http, _logger);
    private OllamaModelManager? _modelManager;

    public OllamaAdapter(
        HttpClient http,
        ILogger<OllamaAdapter> logger,
        OllamaOptions? resolvedOptions = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = resolvedOptions ?? new OllamaOptions();
        _defaultModel = _options.DefaultModel;
        if (_options.Endpoints.FirstOrDefault() is { Length: > 0 } endpoint
            && Uri.TryCreate(endpoint, UriKind.Absolute, out var configuredEndpoint))
        {
            SetDefaultEndpoint(configuredEndpoint);
        }

        if (_options.MaxConcurrentRequests > 0 && _options.MaxConcurrentRequests < int.MaxValue)
        {
            _concurrencyLimiter = new SemaphoreSlim(_options.MaxConcurrentRequests, _options.MaxConcurrentRequests);
            _logger.LogInformation(
                "Ollama adapter concurrency limited to {Limit} simultaneous requests",
                _options.MaxConcurrentRequests);
        }
    }

    public bool CanServe(AiChatRequest request) => true;

    internal void SetDefaultEndpoint(Uri? endpoint)
    {
        if (endpoint is not null) _http.BaseAddress = endpoint;
    }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        using var lease = await AcquireConcurrencySlot(ct).ConfigureAwait(false);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var model = request.Model ?? _defaultModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Ollama adapter requires a model name.");
        }

        // Native tool calling rides /api/chat, which preserves message roles and carries tool
        // definitions. When the endpoint or the model refuses tools, fall through to the flat
        // prompt: the caller's system text already carries any text-protocol instructions.
        if (request.Tools is { Count: > 0 })
        {
            var native = await ChatViaEndpoint(http, request, model, ct).ConfigureAwait(false);
            if (native is not null)
            {
                return native;
            }

            _logger.LogWarning(
                "Ollama: native tool calling refused for {Model} ({Endpoint}); falling back to the flat generate prompt",
                model,
                http.BaseAddress);
        }

        var (prompt, imageBase64List) = BuildPromptWithImages(request);
        var body = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["prompt"] = prompt,
            ["stream"] = false,
            ["options"] = MapOptions(request.Options)
        };

        if (imageBase64List.Count > 0)
        {
            body["images"] = imageBase64List;
        }

        if (request.Options?.Think is bool thinkFlag)
        {
            body["think"] = thinkFlag;
        }

        if (request.Options?.ResponseSchema is JsonElement ollamaSchema)
        {
            body["format"] = ollamaSchema;
        }
        else if (!string.IsNullOrWhiteSpace(request.Options?.ResponseFormat))
        {
            body["format"] = request.Options.ResponseFormat;
        }

        var payload = JsonSerializer.Serialize(body, WireJsonOptions);
        using var resp = await http.PostAsync(Infrastructure.Constants.Adapter.GeneratePath, new StringContent(payload, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _logger.LogWarning("Ollama: generate failed ({Status}) body={Body}", (int)resp.StatusCode, text);
        }

        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonSerializer.Deserialize<OllamaGenerateResponse>(json, WireJsonOptions)
                  ?? throw new InvalidOperationException("Empty response from Ollama.");

        return new AiChatResponse
        {
            Text = doc.response ?? "",
            FinishReason = doc.done_reason,
            Model = doc.model
        };
    }

    /// <summary>
    /// Posts to <c>/api/chat</c> with role-preserving messages and mapped tool definitions.
    /// Returns <c>null</c> when the endpoint or model refuses the request (HTTP failure), which
    /// lets the caller fall back to the flat prompt; a successful response without tool calls is
    /// a real answer, not a refusal.
    /// </summary>
    private async Task<AiChatResponse?> ChatViaEndpoint(HttpClient http, AiChatRequest request, string model, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["messages"] = MapChatMessages(request.Messages),
            ["stream"] = false,
            ["options"] = MapOptions(request.Options),
            ["tools"] = MapToolDefinitions(request.Tools!)
        };

        if (request.Options?.Think is bool thinkFlag)
        {
            body["think"] = thinkFlag;
        }

        if (request.Options?.ResponseSchema is JsonElement ollamaSchema)
        {
            body["format"] = ollamaSchema;
        }
        else if (!string.IsNullOrWhiteSpace(request.Options?.ResponseFormat))
        {
            body["format"] = request.Options.ResponseFormat;
        }

        var payload = JsonSerializer.Serialize(body, WireJsonOptions);
        using var resp = await http.PostAsync(
            Infrastructure.Constants.Adapter.ChatPath,
            new StringContent(payload, Encoding.UTF8, "application/json"),
            ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _logger.LogWarning(
                "Ollama: chat with tools failed ({Status}) body={Body}",
                (int)resp.StatusCode,
                text);
            return null;
        }

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonSerializer.Deserialize<OllamaChatResponse>(json, WireJsonOptions)
                  ?? throw new InvalidOperationException("Empty response from Ollama.");
        var message = doc.message;

        return new AiChatResponse
        {
            Text = message?.content ?? "",
            FinishReason = doc.done_reason,
            Model = doc.model,
            ToolCalls = message?.tool_calls is { Count: > 0 }
                ? message.tool_calls.Select(MapNativeToolCall).ToArray()
                : null
        };
    }

    private static List<Dictionary<string, object?>> MapChatMessages(IReadOnlyList<AiMessage> messages)
    {
        var mapped = new List<Dictionary<string, object?>>(messages.Count);
        foreach (var m in messages)
        {
            var (content, images) = ResolveMessageContentWithImages(m);
            var entry = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["role"] = m.Role,
                ["content"] = content
            };

            if (images.Count > 0)
            {
                entry["images"] = images;
            }

            mapped.Add(entry);
        }

        return mapped;
    }

    private static List<Dictionary<string, object?>> MapToolDefinitions(IReadOnlyList<AiToolDefinition> tools)
        => tools.Select(t => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = ParseSchemaObject(t.ParametersSchema)
            }
        }).ToList();

    private static JsonElement ParseSchemaObject(string? schema)
    {
        // The schema string comes from framework-generated JSON; an empty schema means the tool
        // takes no arguments. Malformed JSON throws here on purpose - it is a defect in the
        // definition source and must surface at the boundary that produced it.
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(schema) ? "{}" : schema);
        return doc.RootElement.Clone();
    }

    private static AiToolCall MapNativeToolCall(OllamaToolCall call)
    {
        var function = call.function;
        var argumentsJson = function?.arguments switch
        {
            null => "{}",
            { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => "{}",
            { ValueKind: JsonValueKind.String } str => str.GetString() ?? "{}",
            { } element => element.GetRawText()
        };

        return new AiToolCall
        {
            Name = function?.name ?? "",
            ArgumentsJson = argumentsJson
        };
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var lease = await AcquireConcurrencySlot(ct).ConfigureAwait(false);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var model = request.Model ?? _defaultModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Ollama adapter requires a model name.");
        }

        var (prompt, imageBase64List) = BuildPromptWithImages(request);
        var streamBody = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["prompt"] = prompt,
            ["stream"] = true,
            ["options"] = MapOptions(request.Options)
        };

        if (imageBase64List.Count > 0)
        {
            streamBody["images"] = imageBase64List;
        }

        if (request.Options?.Think is bool thinkFlag)
        {
            streamBody["think"] = thinkFlag;
        }

        if (request.Options?.ResponseSchema is JsonElement ollamaSchema)
        {
            streamBody["format"] = ollamaSchema;
        }
        else if (!string.IsNullOrWhiteSpace(request.Options?.ResponseFormat))
        {
            streamBody["format"] = request.Options.ResponseFormat;
        }

        var body = JsonSerializer.Serialize(streamBody, WireJsonOptions);
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, "/api/generate")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        using var resp = await http.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await foreach (var part in ReadJsonLinesAsync<OllamaGenerateResponse>(resp, ct).ConfigureAwait(false))
        {
            if (part is null || string.IsNullOrEmpty(part.response))
            {
                continue;
            }

            yield return new AiChatChunk { DeltaText = part.response };
        }
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        using var lease = await AcquireConcurrencySlot(ct).ConfigureAwait(false);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var model = request.Model ?? _defaultModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Ollama adapter requires a model name.");
        }

        var vectors = new List<float[]>();
        foreach (var input in request.Input)
        {
            var body = new { model, prompt = input };
            var payload = JsonSerializer.Serialize(body, WireJsonOptions);

            using var resp = await http.PostAsync("/api/embeddings", new StringContent(payload, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogWarning("Ollama: embeddings failed ({Status}) body={Body}", (int)resp.StatusCode, text);
            }

            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var doc = JsonSerializer.Deserialize<OllamaEmbeddingsResponse>(json, WireJsonOptions)
                      ?? throw new InvalidOperationException("Empty response from Ollama.");

            vectors.Add(doc.embedding ?? []);
        }

        var dimension = vectors.FirstOrDefault()?.Length ?? 0;
        return new AiEmbeddingsResponse { Vectors = vectors, Model = model, Dimension = dimension };
    }

    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        using var lease = await AcquireConcurrencySlot(ct).ConfigureAwait(false);

        var doc = await FetchTags(_http, ct).ConfigureAwait(false);
        return MapModels(doc);
    }

    public async Task<AiSourceInspection> InspectAsync(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        using var lease = await AcquireConcurrencySlot(ct).ConfigureAwait(false);
        var endpoint = GetHttpClientForRequest(candidate.Endpoint);

        var version = await InspectEndpoint<OllamaVersionResponse>(
            endpoint,
            Infrastructure.Constants.Discovery.VersionPath,
            "provider version",
            ct).ConfigureAwait(false);
        var installed = await InspectEndpoint<OllamaTagsResponse>(
            endpoint,
            Infrastructure.Constants.Discovery.ModelsPath,
            "installed models",
            ct).ConfigureAwait(false);
        var resident = await InspectEndpoint<OllamaTagsResponse>(
            endpoint,
            Infrastructure.Constants.Discovery.ResidentModelsPath,
            "resident models",
            ct).ConfigureAwait(false);

        var versionValue = version.Value?.version;
        versionValue = string.IsNullOrWhiteSpace(versionValue) ? null : versionValue.Trim();
        var versionDetail = version.Succeeded && versionValue is null
            ? "provider version inspection returned no version."
            : version.Detail;
        var details = new[] { versionDetail, installed.Detail, resident.Detail }
            .Where(detail => !string.IsNullOrWhiteSpace(detail))
            .ToArray();

        return new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = version.Succeeded || installed.Succeeded || resident.Succeeded,
            Version = versionValue,
            VersionAvailable = versionValue is not null,
            Models = MapModelNames(installed.Value),
            ModelsAvailable = installed.Succeeded,
            ResidentModels = MapModelNames(resident.Value),
            ResidentModelsAvailable = resident.Succeeded,
            Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase),
            Detail = details.Length == 0 ? null : string.Join(" ", details)
        };
    }

    private IReadOnlyList<AiModelDescriptor> MapModels(OllamaTagsResponse? doc)
    {
        var models = new List<AiModelDescriptor>();

        foreach (var model in doc?.models ?? Enumerable.Empty<OllamaTag>())
        {
            models.Add(new AiModelDescriptor
            {
                Name = model.name ?? "",
                Family = model.model,
                AdapterId = Id,
                AdapterType = Type
            });
        }

        return models;
    }

    private async Task<OllamaTagsResponse?> FetchTags(HttpClient http, CancellationToken ct)
    {
        using var resp = await http.GetAsync(
            Infrastructure.Constants.Discovery.ModelsPath,
            ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _logger.LogWarning("Ollama: tags failed ({Status}) body={Body}", (int)resp.StatusCode, text);
            resp.EnsureSuccessStatusCode();
        }

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<OllamaTagsResponse>(json, WireJsonOptions);
    }

    private static IReadOnlyList<string> MapModelNames(OllamaTagsResponse? response)
        => response?.models
            .Select(model => model.name ?? model.model ?? "")
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];

    private async Task<InspectionProbe<T>> InspectEndpoint<T>(
        HttpClient http,
        string path,
        string facet,
        CancellationToken ct)
        where T : class
    {
        try
        {
            using var response = await http.GetAsync(path, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogWarning(
                    "Ollama: {Facet} inspection failed ({Status}) body={Body}",
                    facet,
                    (int)response.StatusCode,
                    body);
                return new InspectionProbe<T>(
                    false,
                    null,
                    $"{facet} inspection returned HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var value = JsonSerializer.Deserialize<T>(json, WireJsonOptions);
            return value is null
                ? new InspectionProbe<T>(false, null, $"{facet} inspection returned no result.")
                : new InspectionProbe<T>(true, value, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ollama: {Facet} inspection failed", facet);
            return new InspectionProbe<T>(false, null, $"{facet} inspection failed: {ex.Message}");
        }
    }

    private HttpClient GetHttpClientForRequest(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var endpoint = new Uri(connectionString).ToString().TrimEnd('/');
            if (_http.BaseAddress is not null &&
                string.Equals(
                    _http.BaseAddress.ToString().TrimEnd('/'),
                    endpoint,
                    StringComparison.OrdinalIgnoreCase))
            {
                return _http;
            }

            return _endpointClients.GetOrAdd(endpoint, static value => new HttpClient
            {
                BaseAddress = new Uri(value),
                Timeout = Timeout.InfiniteTimeSpan
            });
        }

        if (_http.BaseAddress is null)
        {
            // Discovery soft-fails at boot by design; without this guard the failure surfaces one
            // hop later as a raw URI error that names nothing. Name the remedy here instead.
            throw new InvalidOperationException(
                "No Ollama endpoint was configured and startup auto-discovery found none. " +
                "Set ConnectionStrings:Ollama or Koan:Ai:Ollama:Endpoints (for example " +
                "[\"http://localhost:11434\"]) to pin the server.");
        }

        return _http;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var client in _endpointClients.Values) client.Dispose();
        _endpointClients.Clear();
        _http.Dispose();
        _concurrencyLimiter?.Dispose();
    }

    private async Task<SemaphoreReleaser?> AcquireConcurrencySlot(CancellationToken ct)
    {
        if (_concurrencyLimiter is null)
        {
            return null;
        }

        await _concurrencyLimiter.WaitAsync(ct).ConfigureAwait(false);
        return new SemaphoreReleaser(_concurrencyLimiter);
    }

    private sealed class SemaphoreReleaser : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private bool _disposed;

        public SemaphoreReleaser(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _semaphore.Release();
            _disposed = true;
        }
    }

    private static (string prompt, List<string> images) BuildPromptWithImages(AiChatRequest req)
    {
        var images = new List<string>();

        if (req.Messages.Count == 1 && string.Equals(req.Messages[0].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            var (content, messageImages) = ResolveMessageContentWithImages(req.Messages[0]);
            images.AddRange(messageImages);
            return (content, images);
        }

        var sb = new StringBuilder();
        foreach (var m in req.Messages)
        {
            var (content, messageImages) = ResolveMessageContentWithImages(m);
            images.AddRange(messageImages);

            if (string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"[system]\n{content}\n");
            }
            else if (string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"[user]\n{content}\n");
            }
            else if (string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"[assistant]\n{content}\n");
            }
        }

        return (sb.ToString(), images);
    }

    private static (string content, List<string> images) ResolveMessageContentWithImages(AiMessage message)
    {
        var images = new List<string>();

        if (message.Parts is { Count: > 0 })
        {
            var textBuilder = new StringBuilder();
            foreach (var part in message.Parts)
            {
                if (!string.IsNullOrWhiteSpace(part.Text))
                {
                    textBuilder.Append(part.Text);
                    continue;
                }

                if (part.Data is not null)
                {
                    if (part.Data is byte[] imageBytes)
                    {
                        var base64 = Convert.ToBase64String(imageBytes);
                        images.Add(base64);
                    }
                    else if (part.Data is string str && !string.IsNullOrWhiteSpace(str))
                    {
                        if (str.Length > 100 && !str.Contains(' '))
                        {
                            images.Add(str);
                        }
                        else
                        {
                            textBuilder.Append(str);
                        }
                    }
                    else
                    {
                        textBuilder.Append(JsonSerializer.Serialize(part.Data, part.Data.GetType(), WireJsonOptions));
                    }
                }
            }

            var text = textBuilder.ToString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return (text, images);
            }
        }

        return (message.Content, images);
    }

    private static IDictionary<string, object?> MapOptions(AiPromptOptions? o)
    {
        if (o is null)
        {
            return new Dictionary<string, object?>();
        }

        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (o.Temperature is { } temperature) dict["temperature"] = temperature;
        if (o.TopP is { } topP) dict["top_p"] = topP;
        if (o.MaxOutputTokens is { } maxTokens) dict["num_predict"] = maxTokens;
        if (o.Stop is not null) dict["stop"] = o.Stop;
        if (o.Seed is { } seed) dict["seed"] = seed;

        if (o.VendorOptions is { Count: > 0 })
        {
            foreach (var kv in o.VendorOptions)
            {
                var normKey = NormalizeOllamaOptionKey(kv.Key);
                if (kv.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    dict.Remove(normKey);
                    continue;
                }

                dict[normKey] = kv.Value;
            }
        }

        return dict;
    }

    private static string NormalizeOllamaOptionKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return key;
        }

        var k = key.Trim();
        if (k.Equals("temp", StringComparison.OrdinalIgnoreCase) || k.Equals("temperature", StringComparison.OrdinalIgnoreCase))
        {
            return "temperature";
        }

        if (k.Equals("top_p", StringComparison.OrdinalIgnoreCase) || k.Equals("topp", StringComparison.OrdinalIgnoreCase) || k.Equals("topP", StringComparison.Ordinal))
        {
            return "top_p";
        }

        if (k.Equals("max_tokens", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("max_new_tokens", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("maxOutputTokens", StringComparison.Ordinal) ||
            k.Equals("max_output_tokens", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("num_predict", StringComparison.OrdinalIgnoreCase))
        {
            return "num_predict";
        }

        if (k.Equals("stop_sequences", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("stopSequences", StringComparison.Ordinal) ||
            k.Equals("stops", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            return "stop";
        }

        if (k.Equals("seed", StringComparison.OrdinalIgnoreCase))
        {
            return "seed";
        }

        return k;
    }

    private static async IAsyncEnumerable<T?> ReadJsonLinesAsync<T>(HttpResponseMessage resp, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            T? obj;
            try
            {
                obj = JsonSerializer.Deserialize<T>(line, WireJsonOptions);
            }
            catch
            {
                continue;
            }

            yield return obj;
        }
    }

    private sealed class OllamaGenerateResponse
    {
        public string? model { get; set; }
        public string? response { get; set; }
        public bool done { get; set; }
        public string? done_reason { get; set; }
    }

    private sealed class OllamaChatResponse
    {
        public string? model { get; set; }
        public OllamaChatMessage? message { get; set; }
        public bool done { get; set; }
        public string? done_reason { get; set; }
    }

    private sealed class OllamaChatMessage
    {
        public string? role { get; set; }
        public string? content { get; set; }
        public List<OllamaToolCall>? tool_calls { get; set; }
    }

    private sealed class OllamaToolCall
    {
        public OllamaToolCallFunction? function { get; set; }
    }

    private sealed class OllamaToolCallFunction
    {
        public string? name { get; set; }

        /// <summary>Object form on current servers; string form on some older versions.</summary>
        public JsonElement? arguments { get; set; }
    }

    private sealed class OllamaEmbeddingsResponse
    {
        public float[]? embedding { get; set; }
    }

    private sealed class OllamaVersionResponse
    {
        public string? version { get; set; }
    }

    private sealed class OllamaTagsResponse
    {
        public List<OllamaTag> models { get; set; } = new();
    }

    private sealed class OllamaTag
    {
        public string? name { get; set; }
        public string? model { get; set; }
    }

    private sealed record InspectionProbe<T>(bool Succeeded, T? Value, string? Detail)
        where T : class;
}
