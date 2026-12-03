using Koan.Core.Failures;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Gemini;

internal sealed class GeminiAdapter :
    IChatAdapter,
    IEmbedAdapter,
    IImagineAdapter,
    IEditAdapter,
    IAiSourceInspector,
    IDisposable
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly HashSet<string> TopLevelVendorKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "safetySettings",
        "cachedContent",
        "toolConfig"
    };

    private readonly HttpClient _http;
    private readonly ILogger<GeminiAdapter> _logger;
    private readonly GeminiOptions _options;
    private readonly AiRetryOptions _retry;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, HttpClient> _endpointClients =
        new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    public GeminiAdapter(
        HttpClient http,
        ILogger<GeminiAdapter> logger,
        GeminiOptions? resolvedOptions = null)
        : this(http, logger, resolvedOptions, new AiRetryOptions(), TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates the adapter with the host's transient-retry policy and clock, which per-endpoint clients
    /// (<see cref="AiChatRequest.InternalConnectionString"/> that differs from the default endpoint) are built with.
    /// </summary>
    internal GeminiAdapter(
        HttpClient http,
        ILogger<GeminiAdapter> logger,
        GeminiOptions? resolvedOptions,
        AiRetryOptions retry,
        TimeProvider timeProvider)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = resolvedOptions ?? new GeminiOptions();
        _retry = retry ?? throw new ArgumentNullException(nameof(retry));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        if (!string.IsNullOrWhiteSpace(_options.BaseUrl) &&
            Uri.TryCreate(EnsureTrailingSlash(_options.BaseUrl), UriKind.Absolute, out var configuredEndpoint))
        {
            _http.BaseAddress = configuredEndpoint;
        }
    }

    public string Id => Constants.Adapter.Type;
    public string Name => Constants.Adapter.Name;
    public string Type => Constants.Adapter.Type;

    public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AiCapability.Chat,
        AiCapability.Embed,
        AiCapability.BatchEmbed,
        AiCapability.Vision,
        AiCapability.AudioIn,
        AiCapability.PdfIn,
        AiCapability.JsonMode,
        AiCapability.JsonSchema,
        AiCapability.Tools,
        AiCapability.Streaming,
        AiCapability.Imagine,
        AiCapability.Edit,
        AiCapability.ModelList
    };

    public bool CanServe(AiChatRequest request) => true;

    internal void SetDefaultEndpoint(Uri? endpoint)
    {
        if (endpoint is not null)
        {
            _http.BaseAddress = new Uri(EnsureTrailingSlash(endpoint.ToString()), UriKind.Absolute);
        }
    }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var modelId = NormalizeModelId(request.Model, _options.DefaultModel);
        var payload = BuildGenerateContentPayload(request, modelId);

        using var httpReq = CreatePostRequest($"v1beta/models/{Uri.EscapeDataString(modelId)}:generateContent", payload);
        using var resp = await http.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw Fail(resp, body, Constants.Operations.Chat);
        }

        using var doc = JsonDocument.Parse(body);
        ThrowIfPromptBlocked(doc.RootElement);
        return ParseChatResponse(doc.RootElement, modelId);
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var modelId = NormalizeModelId(request.Model, _options.DefaultModel);
        var payload = BuildGenerateContentPayload(request, modelId);

        using var httpReq = CreatePostRequest($"v1beta/models/{Uri.EscapeDataString(modelId)}:streamGenerateContent?alt=sse", payload);
        httpReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var resp = await http.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var failure = await AiProviderFailure.Create(resp, Id, Constants.Adapter.SetupHint, ct).ConfigureAwait(false);
            LogFailure(failure, Constants.Operations.Stream);
            throw failure;
        }

        var index = 0;
        // Gemini reports usageMetadata.candidatesTokenCount as the running total of the response so far; each chunk
        // carries the increment since the previous count so a consumer summing TokensOutInc gets the total. The count
        // is read from every event, including ones without text; a count no text chunk carried (Gemini commonly closes
        // with a finishReason/usage-only event) is emitted as one trailing chunk with empty DeltaText.
        var reportedTokensOut = 0;
        var observedTokensOut = 0;
        string? pendingModel = null;
        await foreach (var json in ReadServerSentEventData(resp, ct).ConfigureAwait(false))
        {
            if (AiProviderFailure.TryCreateFromStreamEvent(Id, Constants.Adapter.SetupHint, null, json, out var streamFailure))
            {
                LogFailure(streamFailure, Constants.Operations.Stream);
                throw streamFailure;
            }

            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Gemini stream skipped malformed SSE event payload");
                continue;
            }

            using (doc)
            {
                ThrowIfPromptBlocked(doc.RootElement);

                var modelVersion = TryGetString(doc.RootElement, "modelVersion") ?? modelId;
                var carriesUsage = false;
                if (doc.RootElement.TryGetProperty("usageMetadata", out var usage) &&
                    usage.ValueKind == JsonValueKind.Object &&
                    usage.TryGetProperty("candidatesTokenCount", out var outCount) &&
                    outCount.TryGetInt32(out var parsedOut))
                {
                    carriesUsage = true;
                    observedTokensOut = Math.Max(observedTokensOut, parsedOut);
                }

                var deltaText = ExtractCandidateText(doc.RootElement);
                if (string.IsNullOrEmpty(deltaText))
                {
                    if (carriesUsage)
                    {
                        pendingModel = modelVersion;
                    }

                    continue;
                }

                int? tokensOutInc = null;
                if (carriesUsage || observedTokensOut > reportedTokensOut)
                {
                    tokensOutInc = observedTokensOut - reportedTokensOut;
                    reportedTokensOut = observedTokensOut;
                }

                pendingModel = null;
                yield return new AiChatChunk
                {
                    DeltaText = deltaText,
                    Index = index++,
                    Model = modelVersion,
                    AdapterId = Id,
                    TokensOutInc = tokensOutInc
                };
            }
        }

        if (observedTokensOut > reportedTokensOut)
        {
            yield return new AiChatChunk
            {
                DeltaText = string.Empty,
                Index = index,
                Model = pendingModel ?? modelId,
                AdapterId = Id,
                TokensOutInc = observedTokensOut - reportedTokensOut
            };
        }
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modelId = NormalizeModelId(request.Model, _options.EmbeddingModel);
        if (request.Input.Count == 0)
        {
            return new AiEmbeddingsResponse
            {
                Vectors = [],
                Model = modelId,
                Dimension = 0
            };
        }

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var modelResource = $"models/{modelId}";
        var payload = JsonSerializer.Serialize(new
        {
            requests = request.Input.Select(text => new
            {
                model = modelResource,
                content = new
                {
                    parts = new[] { new { text } }
                }
            }).ToArray()
        }, WireJsonOptions);

        using var httpReq = CreatePostRequest($"v1beta/models/{Uri.EscapeDataString(modelId)}:batchEmbedContents", payload);
        using var resp = await http.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw Fail(resp, body, Constants.Operations.Embed);
        }

        using var doc = JsonDocument.Parse(body);
        var vectors = new List<float[]>();
        if (doc.RootElement.TryGetProperty("embeddings", out var embeddings) &&
            embeddings.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in embeddings.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("values", out var values) &&
                    values.ValueKind == JsonValueKind.Array)
                {
                    var vector = new float[values.GetArrayLength()];
                    var i = 0;
                    foreach (var num in values.EnumerateArray())
                    {
                        vector[i++] = num.GetSingle();
                    }

                    vectors.Add(vector);
                }
            }
        }

        var dimension = vectors.FirstOrDefault()?.Length ?? 0;
        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = modelId,
            Dimension = dimension
        };
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var modelId = NormalizeModelId(request.Model, _options.ImageModel);

        var parts = new List<object>();
        if (request.Reference is { Length: > 0 } referenceBytes)
        {
            parts.Add(new
            {
                inlineData = new
                {
                    mimeType = DetectImageMimeType(referenceBytes),
                    data = Convert.ToBase64String(referenceBytes)
                }
            });
        }

        var promptText = string.IsNullOrWhiteSpace(request.Negative)
            ? request.Prompt
            : $"{request.Prompt}\nAvoid: {request.Negative}";
        parts.Add(new { text = promptText });

        var generationConfig = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["responseModalities"] = new[] { "TEXT", "IMAGE" }
        };

        if (request.Seed is long seed)
        {
            generationConfig["seed"] = seed;
        }

        ApplyVendorOptionsDictionary(generationConfig, request.VendorOptions);

        var bodyObj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["contents"] = new[]
            {
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["role"] = "user",
                    ["parts"] = parts
                }
            },
            ["generationConfig"] = generationConfig
        };

        var payload = JsonSerializer.Serialize(bodyObj, WireJsonOptions);
        using var httpReq = CreatePostRequest($"v1beta/models/{Uri.EscapeDataString(modelId)}:generateContent", payload);
        using var resp = await http.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw Fail(resp, body, Constants.Operations.Imagine);
        }

        using var doc = JsonDocument.Parse(body);
        var (imageBytes, mimeType, text) = ExtractGeneratedImage(doc.RootElement);
        if (imageBytes is null || imageBytes.Length == 0)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(text)
                    ? $"Gemini model '{modelId}' did not return an image part."
                    : $"Gemini model '{modelId}' did not return an image part. Response text: {text}");
        }

        return new ImagineResponse
        {
            Image = imageBytes,
            Format = MapMimeToFormat(mimeType, request.Format),
            Model = TryGetString(doc.RootElement, "modelVersion") ?? modelId,
            Seed = request.Seed,
            Width = request.Width,
            Height = request.Height,
            RevisedPrompt = string.IsNullOrWhiteSpace(text) ? null : text
        };
    }

    public async Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = GetHttpClientForRequest(request.InternalConnectionString);
        var modelId = NormalizeModelId(request.Model, _options.ImageModel);

        var parts = new List<object>
        {
            new
            {
                inlineData = new
                {
                    mimeType = DetectImageMimeType(request.Image),
                    data = Convert.ToBase64String(request.Image)
                }
            }
        };

        if (request.Mask is { Length: > 0 } maskBytes)
        {
            parts.Add(new
            {
                inlineData = new
                {
                    mimeType = DetectImageMimeType(maskBytes),
                    data = Convert.ToBase64String(maskBytes)
                }
            });
        }

        parts.Add(new { text = request.Instruction });

        var generationConfig = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["responseModalities"] = new[] { "TEXT", "IMAGE" }
        };

        ApplyVendorOptionsDictionary(generationConfig, request.VendorOptions);

        var bodyObj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["contents"] = new[]
            {
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["role"] = "user",
                    ["parts"] = parts
                }
            },
            ["generationConfig"] = generationConfig
        };

        var payload = JsonSerializer.Serialize(bodyObj, WireJsonOptions);
        using var httpReq = CreatePostRequest($"v1beta/models/{Uri.EscapeDataString(modelId)}:generateContent", payload);
        using var resp = await http.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw Fail(resp, body, Constants.Operations.Edit);
        }

        using var doc = JsonDocument.Parse(body);
        var (imageBytes, mimeType, text) = ExtractGeneratedImage(doc.RootElement);
        if (imageBytes is null || imageBytes.Length == 0)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(text)
                    ? $"Gemini model '{modelId}' did not return an edited image part."
                    : $"Gemini model '{modelId}' did not return an edited image part. Response text: {text}");
        }

        return new EditResponse
        {
            Image = imageBytes,
            Format = MapMimeToFormat(mimeType, request.Format),
            Model = TryGetString(doc.RootElement, "modelVersion") ?? modelId
        };
    }

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => ListModels(GetHttpClientForRequest(null), ct);

    public async Task<AiSourceInspection> Inspect(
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
                Models = models.Select(static model => model.Name).Where(static name => name.Length > 0).ToArray(),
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

    private async Task<IReadOnlyList<AiModelDescriptor>> ListModels(HttpClient http, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "v1beta/models");
        AttachApiKey(req);

        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw Fail(resp, body, Constants.Operations.ListModels);
        }

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<AiModelDescriptor>();
        foreach (var item in models.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var rawName = TryGetString(item, "name");
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            var shortName = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                ? rawName["models/".Length..]
                : rawName;

            result.Add(new AiModelDescriptor
            {
                Name = shortName,
                Family = TryGetString(item, "baseModelId") ?? "gemini",
                AdapterId = Id,
                AdapterType = Type
            });
        }

        return result;
    }

    private string BuildGenerateContentPayload(AiChatRequest request, string modelId)
    {
        var systemParts = new List<Dictionary<string, object?>>();
        var contents = new List<Dictionary<string, object?>>();

        foreach (var message in request.Messages)
        {
            if (string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                var systemText = ExtractPlainText(message);
                if (!string.IsNullOrWhiteSpace(systemText))
                {
                    systemParts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["text"] = systemText
                    });
                }

                continue;
            }

            var geminiRole = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(message.Role, "model", StringComparison.OrdinalIgnoreCase)
                ? "model"
                : "user";

            var parts = MapMessageParts(message);
            if (parts.Count == 0)
            {
                continue;
            }

            if (contents.Count > 0 &&
                string.Equals(contents[^1]["role"] as string, geminiRole, StringComparison.Ordinal))
            {
                var existingParts = (List<Dictionary<string, object?>>)contents[^1]["parts"]!;
                existingParts.AddRange(parts);
            }
            else
            {
                contents.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["role"] = geminiRole,
                    ["parts"] = parts
                });
            }
        }

        var body = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["contents"] = contents
        };

        if (systemParts.Count > 0)
        {
            body["systemInstruction"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["parts"] = systemParts
            };
        }

        if (request.Tools is { Count: > 0 })
        {
            body["tools"] = new[]
            {
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["functionDeclarations"] = request.Tools.Select(static tool =>
                        new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["name"] = tool.Name,
                            ["description"] = tool.Description ?? string.Empty,
                            ["parameters"] = ParseJsonObjectOrEmpty(tool.ParametersSchema)
                        }).ToArray()
                }
            };
        }

        var generationConfig = BuildGenerationConfig(request.Options, modelId, body);
        if (generationConfig.Count > 0)
        {
            body["generationConfig"] = generationConfig;
        }

        return JsonSerializer.Serialize(body, WireJsonOptions);
    }

    private static Dictionary<string, object?> BuildGenerationConfig(
        AiPromptOptions? options,
        string modelId,
        Dictionary<string, object?> topLevelBody)
    {
        var config = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (options is null)
        {
            return config;
        }

        if (options.Temperature is double temperature)
        {
            config["temperature"] = temperature;
        }

        if (options.TopP is double topP)
        {
            config["topP"] = topP;
        }

        if (options.MaxOutputTokens is int maxOutputTokens)
        {
            config["maxOutputTokens"] = maxOutputTokens;
        }

        if (options.Stop is { Length: > 0 } stop)
        {
            config["stopSequences"] = stop;
        }

        if (options.Seed is int seed)
        {
            config["seed"] = seed;
        }

        if ((options.ThinkingBudgetTokens is not null || options.Effort is not null) &&
            !HasVendorOption(options.VendorOptions, Constants.Thinking.ThinkingConfigField))
        {
            var thinkingConfig = BuildThinkingConfig(options, modelId);
            if (thinkingConfig is not null)
            {
                config[Constants.Thinking.ThinkingConfigField] = thinkingConfig;
            }
        }

        if (options.ResponseSchema is JsonElement schema)
        {
            config["responseMimeType"] = "application/json";
            config["responseJsonSchema"] = schema;
        }
        else if (!string.IsNullOrWhiteSpace(options.ResponseFormat))
        {
            if (options.ResponseFormat.Equals("json", StringComparison.OrdinalIgnoreCase) ||
                options.ResponseFormat.Equals("json_object", StringComparison.OrdinalIgnoreCase))
            {
                config["responseMimeType"] = "application/json";
            }
            else if (options.ResponseFormat.Equals("text", StringComparison.OrdinalIgnoreCase))
            {
                config["responseMimeType"] = "text/plain";
            }
        }

        if (options.VendorOptions is { Count: > 0 } vendorOptions)
        {
            foreach (var kvp in vendorOptions)
            {
                if (kvp.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    config.Remove(kvp.Key);
                    topLevelBody.Remove(kvp.Key);
                    continue;
                }

                if (TopLevelVendorKeys.Contains(kvp.Key))
                {
                    topLevelBody[kvp.Key] = kvp.Value;
                }
                else
                {
                    config[kvp.Key] = kvp.Value;
                }
            }
        }

        return config;
    }

    private static Dictionary<string, object?>? BuildThinkingConfig(AiPromptOptions options, string modelId)
    {
        var isGemini3 = modelId.StartsWith(Constants.Thinking.Gemini3ModelPrefix, StringComparison.OrdinalIgnoreCase);
        if (isGemini3)
        {
            if (options.Effort is AiReasoningEffort effort)
            {
                return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    [Constants.Thinking.ThinkingLevelField] = MapGemini3ThinkingLevel(effort)
                };
            }

            if (options.ThinkingBudgetTokens is int budget3 && budget3 >= -1)
            {
                return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    [Constants.Thinking.ThinkingBudgetField] = budget3
                };
            }

            return null;
        }

        if (options.ThinkingBudgetTokens is int budget && budget >= -1)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                [Constants.Thinking.ThinkingBudgetField] = budget
            };
        }

        if (options.Effort is AiReasoningEffort effortBudget)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                [Constants.Thinking.ThinkingBudgetField] = MapGeminiThinkingBudget(effortBudget)
            };
        }

        return null;
    }

    private static string MapGemini3ThinkingLevel(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => "MINIMAL",
        AiReasoningEffort.Low => "LOW",
        AiReasoningEffort.Medium => "MEDIUM",
        AiReasoningEffort.High or AiReasoningEffort.Max => "HIGH",
        _ => "MEDIUM"
    };

    private static int MapGeminiThinkingBudget(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => 512,
        AiReasoningEffort.Low => 1024,
        AiReasoningEffort.Medium => 8192,
        AiReasoningEffort.High => 16384,
        AiReasoningEffort.Max => 24576,
        _ => 8192
    };

    private static bool HasVendorOption(IDictionary<string, JsonElement>? vendorOptions, string key) =>
        vendorOptions is { Count: > 0 } &&
        vendorOptions.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static List<Dictionary<string, object?>> MapMessageParts(AiMessage message)
    {
        var parts = new List<Dictionary<string, object?>>();

        if (string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Parts is { Count: > 0 })
            {
                foreach (var part in message.Parts)
                {
                    if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                    {
                        var toolName = message.Name ?? message.ToolCallId ?? "tool";
                        var rawResult = part.Text ?? (part.Data is string s ? s :
                            part.Data is not null ? JsonSerializer.Serialize(part.Data, part.Data.GetType(), WireJsonOptions) : "");
                        parts.Add(CreateFunctionResponsePart(toolName, rawResult));
                    }
                }
            }

            if (parts.Count == 0)
            {
                var toolName = message.Name ?? message.ToolCallId ?? "tool";
                parts.Add(CreateFunctionResponsePart(toolName, message.Content));
            }

            return parts;
        }

        if (message.Parts is { Count: > 0 })
        {
            foreach (var part in message.Parts)
            {
                if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(part.Text))
                    {
                        parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["text"] = part.Text
                        });
                    }
                }
                else if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryExtractToolCall(part, out var toolCall))
                    {
                        parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["functionCall"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["name"] = toolCall.Name,
                                ["args"] = ParseJsonObjectOrEmpty(toolCall.ArgumentsJson)
                            }
                        });
                    }
                }
                else if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                {
                    var toolName = message.Name ?? message.ToolCallId ?? "tool";
                    var rawResult = part.Text ?? (part.Data is string s ? s :
                        part.Data is not null ? JsonSerializer.Serialize(part.Data, part.Data.GetType(), WireJsonOptions) : "");
                    parts.Add(CreateFunctionResponsePart(toolName, rawResult));
                }
                else if (TryResolveTextAttachment(part, out var textAttachment))
                {
                    parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["text"] = textAttachment
                    });
                }
                else if (TryResolveInlineData(part, out var mimeType, out var base64Data))
                {
                    parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["inlineData"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["mimeType"] = mimeType,
                            ["data"] = base64Data
                        }
                    });
                }
                else if (!string.IsNullOrEmpty(part.Text))
                {
                    parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["text"] = part.Text
                    });
                }
            }
        }

        if (parts.Count == 0 && !string.IsNullOrEmpty(message.Content))
        {
            parts.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["text"] = message.Content
            });
        }

        return parts;
    }

    private static Dictionary<string, object?> CreateFunctionResponsePart(string name, string rawResult)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["functionResponse"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = name,
                ["response"] = ParseFunctionResponseObject(rawResult)
            }
        };

    private static string ExtractPlainText(AiMessage message)
    {
        if (message.Parts is { Count: > 0 })
        {
            var joined = string.Concat(message.Parts
                .Where(static p => p.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(p.Text))
                .Select(static p => p.Text));
            if (!string.IsNullOrEmpty(joined))
            {
                return joined;
            }
        }

        return message.Content;
    }

    private static bool TryExtractToolCall(AiMessagePart part, out AiToolCall toolCall)
    {
        if (part.Data is AiToolCall direct)
        {
            toolCall = direct;
            return true;
        }

        if (part.Data is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            var parsed = element.Deserialize<AiToolCall>(WireJsonOptions);
            if (parsed is not null)
            {
                toolCall = parsed;
                return true;
            }
        }

        toolCall = null!;
        return false;
    }

    private static bool TryResolveTextAttachment(AiMessagePart part, out string text)
    {
        if (part.Data is AiAttachment attachment)
        {
            if (IsTextMimeType(attachment.MimeType))
            {
                var decoded = Encoding.UTF8.GetString(attachment.Data);
                text = !string.IsNullOrWhiteSpace(attachment.FileName)
                    ? $"--- {attachment.FileName} ---\n{decoded}"
                    : decoded;
                return true;
            }

            text = "";
            return false;
        }

        if ((part.Type.Equals("data", StringComparison.OrdinalIgnoreCase) ||
             part.Type.Equals("file", StringComparison.OrdinalIgnoreCase) ||
             part.Type.Equals("binary", StringComparison.OrdinalIgnoreCase) ||
             part.Type.Equals("attachment", StringComparison.OrdinalIgnoreCase)) &&
            IsTextMimeType(part.MimeType))
        {
            string? decoded = part.Data switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
                string str => str,
                _ => null
            };

            if (decoded is not null)
            {
                var label = !string.IsNullOrWhiteSpace(part.FileName) ? part.FileName : part.Text;
                text = !string.IsNullOrWhiteSpace(label)
                    ? $"--- {label} ---\n{decoded}"
                    : decoded;
                return true;
            }
        }

        text = "";
        return false;
    }

    private static bool IsTextMimeType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return false;
        }

        var trimmed = mimeType.Trim();
        return trimmed.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/x-yaml", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/yaml", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/csv", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryResolveInlineData(AiMessagePart part, out string mimeType, out string base64Data)
    {
        if (part.Data is AiAttachment attachment)
        {
            mimeType = string.IsNullOrWhiteSpace(attachment.MimeType)
                ? "application/octet-stream"
                : attachment.MimeType.Trim();
            base64Data = Convert.ToBase64String(attachment.Data);
            return attachment.Data.Length > 0;
        }

        mimeType = !string.IsNullOrWhiteSpace(part.MimeType)
            ? part.MimeType.Trim()
            : part.Type.ToLowerInvariant() switch
            {
                "image" => "image/jpeg",
                "audio" => "audio/mp3",
                "pdf" => "application/pdf",
                _ => "application/octet-stream"
            };

        if (part.Data is byte[] bytes)
        {
            base64Data = Convert.ToBase64String(bytes);
            return true;
        }

        if (part.Data is ReadOnlyMemory<byte> memory)
        {
            base64Data = Convert.ToBase64String(memory.Span);
            return true;
        }

        if (part.Data is string str && !string.IsNullOrWhiteSpace(str))
        {
            if (str.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var commaIndex = str.IndexOf(',', StringComparison.Ordinal);
                if (commaIndex > 5)
                {
                    var header = str[5..commaIndex];
                    var semiIndex = header.IndexOf(';', StringComparison.Ordinal);
                    var headerMime = semiIndex >= 0 ? header[..semiIndex] : header;
                    if (!string.IsNullOrWhiteSpace(headerMime) && string.IsNullOrWhiteSpace(part.MimeType))
                    {
                        mimeType = headerMime;
                    }

                    base64Data = str[(commaIndex + 1)..];
                    return true;
                }
            }

            if (part.Type.Equals("image", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("audio", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("pdf", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("file", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("attachment", StringComparison.OrdinalIgnoreCase) ||
                part.Type.Equals("binary", StringComparison.OrdinalIgnoreCase))
            {
                base64Data = str;
                return true;
            }
        }

        base64Data = "";
        return false;
    }

    private AiChatResponse ParseChatResponse(JsonElement root, string fallbackModel)
    {
        var textBuilder = new StringBuilder();
        var toolCalls = new List<AiToolCall>();
        string? finishReason = null;

        if (root.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var first = candidates[0];
            finishReason = TryGetString(first, "finishReason");

            if (first.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.Object &&
                content.TryGetProperty("parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (part.TryGetProperty("functionCall", out var fc) && fc.ValueKind == JsonValueKind.Object)
                    {
                        var fnName = TryGetString(fc, "name") ?? "";
                        var fnId = TryGetString(fc, "id") ?? fnName;
                        var argsJson = fc.TryGetProperty("args", out var argsEl) &&
                                       argsEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                            ? argsEl.GetRawText()
                            : "{}";

                        toolCalls.Add(new AiToolCall
                        {
                            Id = fnId,
                            Name = fnName,
                            ArgumentsJson = argsJson
                        });
                    }
                    else if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        if (part.TryGetProperty("thought", out var thoughtEl) && thoughtEl.ValueKind == JsonValueKind.True)
                        {
                            continue;
                        }

                        textBuilder.Append(textEl.GetString());
                    }
                }
            }
        }

        int? tokensIn = null;
        int? tokensOut = null;
        if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("promptTokenCount", out var inEl) && inEl.TryGetInt32(out var inCount))
            {
                tokensIn = inCount;
            }

            if (usage.TryGetProperty("candidatesTokenCount", out var outEl) && outEl.TryGetInt32(out var outCount))
            {
                tokensOut = outCount;
            }
        }

        return new AiChatResponse
        {
            Text = textBuilder.ToString(),
            FinishReason = finishReason,
            TokensIn = tokensIn,
            TokensOut = tokensOut,
            Model = TryGetString(root, "modelVersion") ?? fallbackModel,
            AdapterId = Id,
            ToolCalls = toolCalls.Count > 0 ? toolCalls : null
        };
    }

    private static string ExtractCandidateText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return "";
        }

        var first = candidates[0];
        if (!first.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (part.TryGetProperty("thought", out var thoughtEl) && thoughtEl.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
            {
                sb.Append(textEl.GetString());
            }
        }

        return sb.ToString();
    }

    private static (byte[]? ImageBytes, string? MimeType, string? Text) ExtractGeneratedImage(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return (null, null, null);
        }

        var first = candidates[0];
        if (!first.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return (null, null, null);
        }

        byte[]? imageBytes = null;
        string? mimeType = null;
        var textBuilder = new StringBuilder();

        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (imageBytes is null &&
                part.TryGetProperty("inlineData", out var inlineData) &&
                inlineData.ValueKind == JsonValueKind.Object)
            {
                var base64 = TryGetString(inlineData, "data");
                if (!string.IsNullOrWhiteSpace(base64))
                {
                    imageBytes = Convert.FromBase64String(base64);
                    mimeType = TryGetString(inlineData, "mimeType");
                }
            }
            else if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
            {
                if (part.TryGetProperty("thought", out var thoughtEl) && thoughtEl.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                textBuilder.Append(textEl.GetString());
            }
        }

        var text = textBuilder.Length > 0 ? textBuilder.ToString() : null;
        return (imageBytes, mimeType, text);
    }

    /// <summary>
    /// Builds the classified provider failure for a non-success answer whose body was already read, and logs only its
    /// status and sanitized vendor code (never the upstream body, which can echo request content).
    /// </summary>
    private AiProviderException Fail(HttpResponseMessage response, string body, string operation)
    {
        var failure = AiProviderFailure.Create(response, Id, Constants.Adapter.SetupHint, body);
        LogFailure(failure, operation);
        return failure;
    }

    private void LogFailure(AiProviderException failure, string operation)
        => _logger.LogWarning(
            "Gemini {Operation} request failed ({Status}, {Kind}, {Code}, attempts {Attempts})",
            operation,
            failure.StatusCode is { } status ? (int)status : 0,
            failure.Kind,
            failure.ProviderErrorCode,
            failure.Attempts);

    /// <summary>
    /// Gemini answers a prompt its safety system blocked with HTTP 200, no candidates, and
    /// <c>promptFeedback.blockReason</c>. That is a refusal of the request, not an empty answer, so it surfaces as an
    /// <see cref="AdapterFailureKind.InvalidRequest"/> failure instead of an empty text.
    /// </summary>
    private void ThrowIfPromptBlocked(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(Constants.Wire.PromptFeedback, out var feedback) ||
            feedback.ValueKind != JsonValueKind.Object ||
            TryGetString(feedback, Constants.Wire.BlockReason) is not { Length: > 0 } rawReason)
        {
            return;
        }

        if (root.TryGetProperty(Constants.Wire.Candidates, out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            return;
        }

        var reason = IsBlockReasonToken(rawReason) ? rawReason : Constants.Wire.UnknownBlockReason;
        var failure = new AiProviderException(
            Id,
            AdapterFailureKind.InvalidRequest,
            statusCode: null,
            string.Format(System.Globalization.CultureInfo.InvariantCulture, Constants.Messages.PromptBlocked, Id, reason),
            retryAfter: null,
            providerErrorCode: reason,
            providerMessage: null,
            attempts: 1);
        LogFailure(failure, Constants.Operations.Chat);
        throw failure;
    }

    private static bool IsBlockReasonToken(string value)
        => value.Length <= Constants.Wire.MaxBlockReasonLength &&
           value.All(static ch => char.IsAsciiLetterUpper(ch) || ch == '_' || char.IsAsciiDigit(ch));

    private HttpRequestMessage CreatePostRequest(string relativePath, string jsonBody)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, relativePath)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        AttachApiKey(req);
        return req;
    }

    private void AttachApiKey(HttpRequestMessage request)
    {
        var apiKey = _options.ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "Gemini API key is missing. Set Koan:Ai:Gemini:ApiKey, GEMINI_API_KEY, or GOOGLE_API_KEY.");
        }

        request.Headers.Remove(Constants.Headers.ApiKey);
        request.Headers.TryAddWithoutValidation(Constants.Headers.ApiKey, apiKey);
    }

    private HttpClient GetHttpClientForRequest(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var endpoint = EnsureTrailingSlash(connectionString);
            if (_http.BaseAddress is not null &&
                string.Equals(
                    EnsureTrailingSlash(_http.BaseAddress.ToString()),
                    endpoint,
                    StringComparison.OrdinalIgnoreCase))
            {
                return _http;
            }

            var timeoutSeconds = _options.RequestTimeoutSeconds > 0 ? _options.RequestTimeoutSeconds : 120;
            return _endpointClients.GetOrAdd(endpoint, value => AiHttpClientFactory.Create(
                _retry,
                _timeProvider,
                TimeSpan.FromSeconds(timeoutSeconds),
                new Uri(value, UriKind.Absolute)));
        }

        if (_http.BaseAddress is null)
        {
            var fallback = string.IsNullOrWhiteSpace(_options.BaseUrl)
                ? Constants.Defaults.BaseUrl
                : _options.BaseUrl;
            _http.BaseAddress = new Uri(EnsureTrailingSlash(fallback), UriKind.Absolute);
        }

        return _http;
    }

    private static string NormalizeModelId(string? requested, string fallback)
    {
        var candidate = !string.IsNullOrWhiteSpace(requested) ? requested.Trim() : fallback?.Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            throw new InvalidOperationException("Gemini adapter requires a model name.");
        }

        return candidate.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? candidate["models/".Length..]
            : candidate;
    }

    private static string EnsureTrailingSlash(string url) => url.Trim().TrimEnd('/') + "/";

    private static JsonElement ParseJsonObjectOrEmpty(string? json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.Clone();
    }

    private static object ParseFunctionResponseObject(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new Dictionary<string, object?> { ["result"] = "" };
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc.RootElement.Clone();
            }

            return new Dictionary<string, object?> { ["result"] = doc.RootElement.Clone() };
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?> { ["result"] = raw };
        }
    }

    private static void ApplyVendorOptionsDictionary(
        Dictionary<string, object?> target,
        IDictionary<string, object>? vendorOptions)
    {
        if (vendorOptions is not { Count: > 0 })
        {
            return;
        }

        foreach (var kvp in vendorOptions)
        {
            if (kvp.Value is null)
            {
                target.Remove(kvp.Key);
                continue;
            }

            target[kvp.Key] = kvp.Value;
        }
    }

    private static string DetectImageMimeType(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return "image/webp";
        }

        return "image/png";
    }

    private static ImageFormat MapMimeToFormat(string? mimeType, ImageFormat fallback)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return fallback;
        }

        if (mimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ||
            mimeType.Contains("jpg", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.Jpeg;
        }

        if (mimeType.Contains("webp", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.WebP;
        }

        if (mimeType.Contains("png", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.Png;
        }

        return fallback;
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static async IAsyncEnumerable<string> ReadServerSentEventData(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new StringBuilder();

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                if (buffer.Length > 0)
                {
                    var trailing = buffer.ToString().Trim();
                    buffer.Clear();
                    if (!string.IsNullOrWhiteSpace(trailing) &&
                        !string.Equals(trailing, "[DONE]", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return trailing;
                    }
                }

                break;
            }

            if (line.Length == 0)
            {
                if (buffer.Length > 0)
                {
                    var eventData = buffer.ToString().Trim();
                    buffer.Clear();
                    if (!string.IsNullOrWhiteSpace(eventData) &&
                        !string.Equals(eventData, "[DONE]", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return eventData;
                    }
                }

                continue;
            }

            if (line.StartsWith(':'))
            {
                continue;
            }

            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var dataLine = line[5..].TrimStart();
                if (buffer.Length > 0)
                {
                    buffer.Append('\n');
                }

                buffer.Append(dataLine);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var client in _endpointClients.Values)
        {
            client.Dispose();
        }

        _endpointClients.Clear();
        _http.Dispose();
    }
}
