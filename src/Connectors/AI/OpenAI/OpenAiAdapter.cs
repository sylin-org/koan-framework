using Koan.AI.Limits;
using Koan.AI.Adapters.OpenAiWire;
using Koan.Core.Failures;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// The OpenAI chat-completions wire. One instance serves one provider id through its <see cref="OpenAiWireDialect"/>:
/// <c>openai</c> (<see cref="OpenAiWireDialect.OpenAi"/>, the default) or <c>glm</c> (wrapped by <see cref="GlmAdapter"/>).
/// Provider failures surface as <see cref="Koan.Core.Failures.AdapterFailureException"/> through <see cref="AiFailure"/>.
/// </summary>
internal sealed class OpenAiAdapter :
    IChatStream,
    IToolCalls,
    INativeSchema,
    IEmbed,
    IImagine,
    IEdit,
    ITranscribe,
    ISpeak,
    IAiModelCatalog,
    IAiSourceInspector,
    IDisposable
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly AdapterHttp _root;
    private readonly AdapterHttp _http;
    private readonly ILogger _logger;
    private readonly OpenAiOptions _options;
    private readonly OpenAiWireDialect _dialect;
    private int _disposed;

    /// <summary>Creates the OpenAI wire over <paramref name="http"/>, which <see cref="CreateHttp"/> bound to the
    /// configured base, key, timeout and <c>Koan:Ai:Retry</c> policy.</summary>
    public OpenAiAdapter(
        AdapterHttp http,
        ILogger<OpenAiAdapter> logger,
        OpenAiOptions? options = null)
        : this(http, logger, options ?? new OpenAiOptions(), OpenAiWireDialect.OpenAi)
    {
    }

    /// <summary>Creates the wire for an explicit dialect (GLM).</summary>
    internal OpenAiAdapter(
        AdapterHttp http,
        ILogger logger,
        OpenAiOptions options,
        OpenAiWireDialect dialect)
    {
        _root = http ?? throw new ArgumentNullException(nameof(http));
        _http = http;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        Ai = BuildProfile(_options, _dialect);
    }

    /// <summary>
    /// The client this wire is handed: bound to the configured base (or the dialect's default), the first configured
    /// key as a bearer credential, the request timeout, and <paramref name="retry"/> on <paramref name="time"/>.
    /// </summary>
    internal static AdapterHttp CreateHttp(
        OpenAiOptions options,
        OpenAiWireDialect dialect,
        AiRetryOptions retry,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dialect);
        var timeoutSeconds = options.RequestTimeoutSeconds > 0
            ? options.RequestTimeoutSeconds
            : Constants.Defaults.RequestTimeoutSeconds;
        var profile = AiFailure.Profile(
            dialect.Id,
            dialect.SetupHint,
            retry,
            TimeSpan.FromSeconds(timeoutSeconds)) with
        {
            CredentialHeader = Constants.Headers.Authorization,
            CredentialScheme = Constants.Headers.BearerScheme
        };
        var configuredBase = string.IsNullOrWhiteSpace(options.BaseUrl) ? dialect.DefaultBaseUrl : options.BaseUrl;
        var key = dialect.ResolveApiKey(options.ApiKey);
        return AdapterHttp.Create(
            profile,
            new Uri(NormalizeBase(dialect, configuredBase), UriKind.Absolute),
            string.IsNullOrWhiteSpace(key) ? null : new Secret(key),
            time);
    }

    public string Id => _dialect.Id;
    public string Name => _dialect.Name;
    public string Type => _dialect.Id;
    public IAiModelManager? ModelManager => null;
    public AiProfile Ai { get; }

    /// <summary>The profile of the source this wire serves: a cloud API at the configured base, keyed from the options
    /// then the dialect's environment variables (optional for a custom base on a dialect that allows a keyless proxy),
    /// serving the models the options name.</summary>
    private static AiProfile BuildProfile(OpenAiOptions options, OpenAiWireDialect dialect)
    {
        var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl) ? dialect.DefaultBaseUrl : options.BaseUrl.Trim();
        var customBase = !string.Equals(baseUrl.TrimEnd('/'), dialect.DefaultBaseUrl, StringComparison.OrdinalIgnoreCase);
        var credential = dialect.KeylessOnCustomBase && customBase ? CredentialResolver.Optional : new CredentialResolver();

        var models = new Dictionary<AiVerb, string>();
        void Name(AiVerb verb, string? model)
        {
            if (!string.IsNullOrWhiteSpace(model)) models[verb] = model.Trim();
        }

        Name(AiVerb.Chat, options.DefaultModel);
        if (dialect.EmbeddingsPath is not null) Name(AiVerb.Embed, options.EmbeddingModel);
        if (dialect.ServesMedia)
        {
            Name(AiVerb.Imagine, options.ImageModel);
            Name(AiVerb.Edit, options.ImageModel);
            Name(AiVerb.Transcribe, options.TranscribeModel);
            Name(AiVerb.Speak, options.SpeakModel);
        }

        return new AiProfile
        {
            Transport = AiTransport.Cloud,
            Priority = options.Priority,
            Route = baseUrl,
            Node = new AdapterProfile
            {
                Credential = credential
                    .FromOptions(dialect.ApiKeyConfigurationKey, options.ApiKey)
                    .FromEnvironment([.. dialect.ApiKeyEnvironmentVariables])
            },
            DefaultLimits = dialect.EmbeddingsPath is null
                ? dialect.DefaultLimits
                : dialect.DefaultLimits with { Dimension = dialect.EmbeddingDimension(options.EmbeddingModel) },
            DefaultModels = models
        };
    }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveChatModel(request);
        var payload = BuildChatPayload(request, model, stream: false);

        using var message = new HttpRequestMessage(HttpMethod.Post, _dialect.ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Chat, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ChatCompletionResponse>(body, WireJsonOptions)
            ?? throw AiFailure.Empty(Id, $"{_dialect.ProductLabel} returned an empty chat response.");

        var first = doc.choices?.FirstOrDefault();
        var toolCalls = first?.message?.tool_calls is { Count: > 0 }
            ? first.message.tool_calls.Select(MapToolCall).ToArray()
            : null;

        return new AiChatResponse
        {
            Text = first?.message?.content ?? "",
            Finish = OpenAiCompatibleAdapterBase.WireFinish.Map(first?.finish_reason),
            NativeFinish = first?.finish_reason,
            TokensIn = doc.usage?.prompt_tokens,
            TokensOut = doc.usage?.completion_tokens,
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
        var model = ResolveChatModel(request);
        var payload = BuildChatPayload(request, model, stream: true);

        using var message = new HttpRequestMessage(HttpMethod.Post, _dialect.ChatPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Stream, ct, stream: true)
            .ConfigureAwait(false);

        var index = 0;
        await foreach (var chunk in ReadServerSentEvents(response, ct).ConfigureAwait(false))
        {
            if (chunk.choices is null || chunk.choices.Count == 0)
            {
                continue;
            }

            var delta = chunk.choices[0].delta;
            if (delta?.content is { Length: > 0 } content)
            {
                yield return new AiChatChunk
                {
                    DeltaText = content,
                    Index = index++,
                    Model = chunk.model ?? model,
                    AdapterId = Id
                };
            }
        }
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var embeddingsPath = _dialect.EmbeddingsPath
            ?? throw new NotSupportedException(
                $"AI provider '{Id}' at '{NormalizeBase(_http.Route.ToString())}' documents no embeddings route. " +
                $"Use the mainland base {Constants.Glm.BaseUrl} or route Embed to another source (Koan:Providers:Ai.Embed).");

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model, _options.EmbeddingModel, Constants.Operations.Embedding);

        var payload = new
        {
            model,
            input = request.Input.ToArray()
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, embeddingsPath)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, WireJsonOptions), Encoding.UTF8, "application/json")
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Embedding, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<EmbeddingResponse>(body, WireJsonOptions)
            ?? throw AiFailure.Empty(Id, $"{_dialect.ProductLabel} returned an empty embedding response.");

        var vectors = doc.data?.Select(d => d.embedding?.ToArray() ?? []).ToList() ?? [];
        var dimension = vectors.FirstOrDefault()?.Length ?? 0;

        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = doc.model ?? model,
            Dimension = dimension
        };
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model, _options.ImageModel, Constants.Operations.Imagine);

        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["prompt"] = request.Prompt
        };

        if (request.Width is > 0 && request.Height is > 0)
        {
            payload["size"] = $"{request.Width.Value}x{request.Height.Value}";
        }

        if (model.StartsWith("gpt-image", StringComparison.OrdinalIgnoreCase))
        {
            payload["output_format"] = FormatToWire(request.Format);
        }
        else if (model.StartsWith("dall-e", StringComparison.OrdinalIgnoreCase))
        {
            payload["response_format"] = "b64_json";
        }

        ApplyVendorOptions(payload, request.VendorOptions);

        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.ImagesGenerationsPath)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, WireJsonOptions), Encoding.UTF8, "application/json")
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Imagine, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ImageGenerationResponse>(body, WireJsonOptions)
            ?? throw AiFailure.Empty(Id, "OpenAI returned an empty image generation response.");

        var first = doc.data?.FirstOrDefault()
            ?? throw AiFailure.Empty(Id, "OpenAI image generation response contained no image items.");

        var imageBytes = await ResolveImageBytes(httpClient, first, ct).ConfigureAwait(false);

        return new ImagineResponse
        {
            Image = imageBytes,
            Format = request.Format,
            Model = model,
            Seed = request.Seed,
            Width = request.Width,
            Height = request.Height,
            RevisedPrompt = first.revised_prompt
        };
    }

    public async Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model, _options.ImageModel, Constants.Operations.Edit);
        var (mime, ext) = MapImageFormat(request.Format);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(model), "model");
        form.Add(new StringContent(request.Instruction), "prompt");

        var imageContent = new ByteArrayContent(request.Image);
        imageContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(imageContent, "image", $"image.{ext}");

        if (request.Mask is { Length: > 0 } mask)
        {
            var maskContent = new ByteArrayContent(mask);
            maskContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
            form.Add(maskContent, "mask", $"mask.{ext}");
        }

        if (model.StartsWith("dall-e", StringComparison.OrdinalIgnoreCase))
        {
            form.Add(new StringContent("b64_json"), "response_format");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.ImagesEditsPath)
        {
            Content = form
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Edit, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<ImageGenerationResponse>(body, WireJsonOptions)
            ?? throw AiFailure.Empty(Id, "OpenAI returned an empty image edit response.");

        var first = doc.data?.FirstOrDefault()
            ?? throw AiFailure.Empty(Id, "OpenAI image edit response contained no image items.");

        var imageBytes = await ResolveImageBytes(httpClient, first, ct).ConfigureAwait(false);

        return new EditResponse
        {
            Image = imageBytes,
            Format = request.Format,
            Model = model
        };
    }

    public async Task<TranscribeResponse> Transcribe(TranscribeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model, _options.TranscribeModel, Constants.Operations.Transcribe);
        var (mime, fileName) = DetectAudioFileMetadata(request.Audio);

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(request.Audio);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(fileContent, "file", fileName);
        form.Add(new StringContent(model), "model");

        if (!string.IsNullOrWhiteSpace(request.Language))
        {
            form.Add(new StringContent(request.Language), "language");
        }

        var wantsVerbose = (request.Timestamps == true || request.Format == TranscriptFormat.Segments)
            && model.Contains("whisper", StringComparison.OrdinalIgnoreCase);
        form.Add(new StringContent(wantsVerbose ? "verbose_json" : "json"), "response_format");

        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.AudioTranscriptionsPath)
        {
            Content = form
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Transcribe, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var doc = JsonSerializer.Deserialize<TranscriptionResponseWire>(body, WireJsonOptions)
            ?? throw AiFailure.Empty(Id, "OpenAI returned an empty transcription response.");

        var segments = doc.segments is { Count: > 0 }
            ? doc.segments.Select(static s => new TranscribeSegment
            {
                Text = s.text ?? "",
                Start = TimeSpan.FromSeconds(s.start),
                End = TimeSpan.FromSeconds(s.end)
            }).ToArray()
            : null;

        return new TranscribeResponse
        {
            Text = doc.text ?? "",
            Language = doc.language ?? request.Language,
            Duration = doc.duration is double seconds ? TimeSpan.FromSeconds(seconds) : null,
            Model = model,
            Segments = segments
        };
    }

    public IAsyncEnumerable<TranscribeSegment>? StreamTranscribe(
        Stream audioStream,
        TranscribeRequest request,
        CancellationToken ct = default) => null;

    public async Task<SpeakResponse> Speak(SpeakRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpClient = GetHttpClientForRequest(request.InternalConnectionString);
        var model = ResolveModel(request.Model, _options.SpeakModel, Constants.Operations.Speak);
        var voice = !string.IsNullOrWhiteSpace(request.Voice) ? request.Voice : _options.DefaultVoice;
        var responseFormat = MapAudioFormat(request.Format);

        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["input"] = request.Text,
            ["voice"] = voice,
            ["response_format"] = responseFormat
        };

        if (request.Speed is double speed)
        {
            payload["speed"] = speed;
        }

        if (!string.IsNullOrWhiteSpace(request.Style))
        {
            payload["instructions"] = request.Style;
        }

        ApplyVendorOptions(payload, request.VendorOptions);

        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.AudioSpeechPath)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, WireJsonOptions), Encoding.UTF8, "application/json")
        };
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Speak, ct).ConfigureAwait(false);

        var audioBytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

        return new SpeakResponse
        {
            Audio = audioBytes,
            Format = request.Format,
            Model = model,
            Voice = voice
        };
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>>? StreamSpeak(
        SpeakRequest request,
        CancellationToken ct = default) => null;

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => ListModels(GetHttpClientForRequest(null), ct);

    public async Task<AiSourceInspection> Inspect(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        if (_dialect.ModelsPath is null)
        {
            // No documented model-listing or free probe route (GLM). Available stays true because the health monitor
            // reads Available as "the probe succeeded" and would otherwise open the circuit of every working source;
            // ModelsAvailable is false and Detail says nothing was network-verified.
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Models = ConfiguredModels().Select(static m => m.Name).Where(static name => name.Length > 0).ToArray(),
                ModelsAvailable = false,
                Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase),
                Detail = Constants.Adapter.UnprobedInspectionDetail
            };
        }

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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _root.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<IReadOnlyList<AiModelDescriptor>> ListModels(AdapterHttp httpClient, CancellationToken ct)
    {
        if (_dialect.ModelsPath is not { } modelsPath)
        {
            // The provider documents no model-listing route (GLM): report the configured models without a probe.
            return ConfiguredModels();
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, modelsPath);
        AttachAccountHeaders(message);

        using var response = await Send(httpClient, message, Constants.Operations.Models, ct).ConfigureAwait(false);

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

    private async Task<byte[]> ResolveImageBytes(AdapterHttp httpClient, ImageDataWire item, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(item.b64_json))
        {
            return Convert.FromBase64String(item.b64_json);
        }

        if (!string.IsNullOrWhiteSpace(item.url))
        {
            // A signed URL on another origin: it is sent no credential, and a failed download is never captured.
            using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(item.url, UriKind.Absolute));
            using var downloadResponse = await Send(httpClient, downloadRequest, Constants.Operations.Imagine, ct, neverCapture: true)
                .ConfigureAwait(false);
            return await downloadResponse.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }

        throw AiFailure.Empty(Id, "OpenAI image response returned neither b64_json nor url.");
    }

    private string BuildChatPayload(AiChatRequest request, string model, bool stream)
    {
        IReadOnlyList<AiMessage> messages = request.Messages;
        if (_dialect.StructuredOutput == OpenAiStructuredOutputMode.JsonObjectWithSchemaInstruction &&
            request.Options?.ResponseSchema is JsonElement instructedSchema)
        {
            messages = WithSchemaInstruction(request.Messages, instructedSchema);
        }

        var content = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["model"] = model,
            ["stream"] = stream,
            ["messages"] = messages.Select(MapMessage).ToArray()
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

            if (options.Effort is AiReasoningEffort effort)
            {
                content[Constants.Reasoning.ReasoningEffortField] = MapReasoningEffort(effort);
            }

            if (options.ResponseSchema is JsonElement &&
                _dialect.StructuredOutput == OpenAiStructuredOutputMode.JsonObjectWithSchemaInstruction)
            {
                // GLM documents response_format {type: text | json_object} only; the schema travels as an instruction.
                content["response_format"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["type"] = Constants.ResponseFormats.JsonObject
                };
            }
            else if (options.ResponseSchema is JsonElement schemaElement)
            {
                content["response_format"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["name"] = string.IsNullOrWhiteSpace(options.ResponseSchemaName)
                            ? "koan_output"
                            : options.ResponseSchemaName,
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

            // OpenAI reasoning models (o1/o3/o4) and requests setting reasoning_effort reject temperature/top_p
            // with HTTP 400; omit mapped sampling parameters unless the caller explicitly supplied them in VendorOptions.
            if (IsReasoningEffortSet(content) || IsReasoningFamilyModel(model))
            {
                if (!HasVendorOption(options.VendorOptions, Constants.Reasoning.TemperatureField))
                {
                    content.Remove(Constants.Reasoning.TemperatureField);
                }

                if (!HasVendorOption(options.VendorOptions, Constants.Reasoning.TopPField))
                {
                    content.Remove(Constants.Reasoning.TopPField);
                }
            }
        }

        return JsonSerializer.Serialize(content, WireJsonOptions);
    }

    private static string MapReasoningEffort(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => "minimal",
        AiReasoningEffort.Low => "low",
        AiReasoningEffort.Medium => "medium",
        AiReasoningEffort.High or AiReasoningEffort.Max => "high",
        _ => "medium"
    };

    private static bool IsReasoningEffortSet(Dictionary<string, object?> content) =>
        content.TryGetValue(Constants.Reasoning.ReasoningEffortField, out var value) &&
        value is not null &&
        (value is not JsonElement el || el.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));

    private static bool IsReasoningFamilyModel(string model)
    {
        var slashIndex = model.LastIndexOf('/');
        var baseName = slashIndex >= 0 ? model[(slashIndex + 1)..] : model;
        foreach (var prefix in Constants.Reasoning.ReasoningModelPrefixes)
        {
            if (baseName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasVendorOption(IDictionary<string, JsonElement>? vendorOptions, string key) =>
        vendorOptions is { Count: > 0 } &&
        vendorOptions.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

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
                .Select(TryReadToolCall)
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
        if (part.Data is AiAttachment attachment)
        {
            return MapAttachment(attachment);
        }

        var isImage = part.Type.Equals("image", StringComparison.OrdinalIgnoreCase) ||
            (IsAttachmentContainerType(part.Type) &&
             part.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true);
        if (isImage)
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

        var isPdf = part.Type.Equals("pdf", StringComparison.OrdinalIgnoreCase) ||
            (IsAttachmentContainerType(part.Type) &&
             string.Equals(part.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase));
        if (isPdf)
        {
            var fileData = ResolveDataUri(part, "application/pdf");
            if (!string.IsNullOrWhiteSpace(fileData))
            {
                var filename = !string.IsNullOrWhiteSpace(part.FileName)
                    ? part.FileName
                    : (!string.IsNullOrWhiteSpace(part.Text) ? part.Text : "document.pdf");
                return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["type"] = "file",
                    ["file"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["filename"] = filename,
                        ["file_data"] = fileData
                    }
                };
            }
        }

        if (IsAttachmentContainerType(part.Type) && TryResolveTextAttachment(part, out var attachmentText))
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["type"] = "text",
                ["text"] = attachmentText
            };
        }

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["type"] = "text",
            ["text"] = part.Text ?? ""
        };
    }

    private static object MapAttachment(AiAttachment attachment)
    {
        var mime = string.IsNullOrWhiteSpace(attachment.MimeType) ? "application/octet-stream" : attachment.MimeType.Trim();
        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["type"] = "image_url",
                ["image_url"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["url"] = $"data:{mime};base64,{Convert.ToBase64String(attachment.Data)}"
                }
            };
        }

        if (string.Equals(mime, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            var filename = !string.IsNullOrWhiteSpace(attachment.FileName) ? attachment.FileName : "document.pdf";
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["type"] = "file",
                ["file"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["filename"] = filename,
                    ["file_data"] = $"data:application/pdf;base64,{Convert.ToBase64String(attachment.Data)}"
                }
            };
        }

        var text = Encoding.UTF8.GetString(attachment.Data);
        var formatted = !string.IsNullOrWhiteSpace(attachment.FileName)
            ? $"--- {attachment.FileName} ---\n{text}"
            : text;

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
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

    private static string? ResolveDataUri(AiMessagePart part, string defaultMime)
    {
        var mime = string.IsNullOrWhiteSpace(part.MimeType) ? defaultMime : part.MimeType;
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
            return str.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? str
                : $"data:{mime};base64,{str}";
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

    private static JsonElement ParseSchemaElement(string? schema)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(schema) ? "{}" : schema);
        return doc.RootElement.Clone();
    }

    private AdapterHttp GetHttpClientForRequest(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return _http;
        }

        var endpoint = new Uri(NormalizeBase(connectionString), UriKind.Absolute);
        return _http.Route.Equals(endpoint) ? _http : _root.At(endpoint);
    }

    private string NormalizeBase(string baseUrl) => NormalizeBase(_dialect, baseUrl);

    private static string NormalizeBase(OpenAiWireDialect dialect, string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (dialect.StripVersionSuffix &&
            trimmed.EndsWith(Constants.Adapter.VersionSuffix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^Constants.Adapter.VersionSuffix.Length].TrimEnd('/');
        }

        return trimmed;
    }

    /// <summary>The OpenAI account headers; the key itself is attached by <see cref="AdapterHttp"/>.</summary>
    private void AttachAccountHeaders(HttpRequestMessage request)
    {
        if (!_dialect.SendsAccountHeaders)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.Organization))
        {
            request.Headers.TryAddWithoutValidation(Constants.Headers.Organization, _options.Organization.Trim());
        }

        if (!string.IsNullOrWhiteSpace(_options.Project))
        {
            request.Headers.TryAddWithoutValidation(Constants.Headers.Project, _options.Project.Trim());
        }
    }

    private string ResolveModel(string? requested, string? configuredDefault, string operation)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim();
        }

        if (!string.IsNullOrWhiteSpace(configuredDefault))
        {
            return configuredDefault.Trim();
        }

        throw new InvalidOperationException($"{_dialect.ProductLabel} adapter requires a model name for {operation} when no default is configured.");
    }

    /// <summary>The chat model: the requested or default model, except that a dialect with a vision model (GLM, whose
    /// text models do not accept images) answers image-bearing requests that name only the text default with it.</summary>
    private string ResolveChatModel(AiChatRequest request)
    {
        var model = ResolveModel(request.Model, _options.DefaultModel, Constants.Operations.Chat);
        if (_dialect.VisionModel is { } visionModel &&
            string.Equals(model, _options.DefaultModel?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            HasImageContent(request))
        {
            return visionModel;
        }

        return model;
    }

    private static bool HasImageContent(AiChatRequest request)
        => request.Messages.Any(static message => message.Parts?.Any(static part =>
            part.Type.Equals(Constants.MessageParts.Image, StringComparison.OrdinalIgnoreCase) ||
            part.MimeType?.StartsWith(Constants.MessageParts.ImageMimePrefix, StringComparison.OrdinalIgnoreCase) == true ||
            (part.Data is AiAttachment attachment &&
             attachment.MimeType?.StartsWith(Constants.MessageParts.ImageMimePrefix, StringComparison.OrdinalIgnoreCase) == true)) == true);

    /// <summary>Carries a requested JSON Schema as a system instruction for dialects without native json_schema:
    /// appended to a leading plain system message, otherwise inserted as a new first system message.</summary>
    private static IReadOnlyList<AiMessage> WithSchemaInstruction(IReadOnlyList<AiMessage> messages, JsonElement schema)
    {
        var instruction = $"{Constants.Glm.SchemaInstructionPrefix}:\n{schema.GetRawText()}";
        var result = new List<AiMessage>(messages.Count + 1);
        result.AddRange(messages);

        if (result.Count > 0 &&
            result[0].Role.Equals(Constants.MessageParts.SystemRole, StringComparison.OrdinalIgnoreCase) &&
            result[0].Parts is not { Count: > 0 })
        {
            var existing = result[0].Content;
            result[0] = result[0] with
            {
                Content = string.IsNullOrWhiteSpace(existing) ? instruction : $"{existing}\n\n{instruction}"
            };
            return result;
        }

        result.Insert(0, new AiMessage(Constants.MessageParts.SystemRole, instruction));
        return result;
    }

    private IReadOnlyList<AiModelDescriptor> ConfiguredModels()
        => new[] { _options.DefaultModel, _dialect.VisionModel, _options.EmbeddingModel }
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new AiModelDescriptor
            {
                Name = name,
                AdapterId = Id,
                AdapterType = Type
            })
            .ToList();

    /// <summary>Sends an inference call, declared safe to repeat, and logs a provider failure before it surfaces.</summary>
    private async Task<HttpResponseMessage> Send(
        AdapterHttp http,
        HttpRequestMessage message,
        string operation,
        CancellationToken ct,
        bool stream = false,
        bool neverCapture = false)
    {
        try
        {
            return await http.Send(message, RetryScope.Safe, stream, neverCapture, ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException failure)
        {
            Logged(failure, operation);
            throw;
        }
    }

    private AdapterFailureException Logged(AdapterFailureException failure, string operation)
    {
        // Kind and the redacted native code only: never the upstream body or a request header.
        _logger.LogWarning(
            "AI provider {Provider} {Operation} request failed ({Kind}, {NativeCode})",
            Id,
            operation,
            failure.Kind,
            failure.NativeCode);
        return failure;
    }

    private static string FormatToWire(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "jpeg",
        ImageFormat.WebP => "webp",
        _ => "png"
    };

    private static (string MimeType, string Extension) MapImageFormat(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => ("image/jpeg", "jpg"),
        ImageFormat.WebP => ("image/webp", "webp"),
        _ => ("image/png", "png")
    };

    private static string MapAudioFormat(AudioFormat format) => format switch
    {
        AudioFormat.Wav => "wav",
        AudioFormat.Flac => "flac",
        AudioFormat.Ogg => "opus",
        _ => "mp3"
    };

    private static (string MimeType, string FileName) DetectAudioFileMetadata(byte[] audio)
    {
        if (audio.Length >= 4)
        {
            // RIFF....WAVE
            if (audio[0] == (byte)'R' && audio[1] == (byte)'I' && audio[2] == (byte)'F' && audio[3] == (byte)'F')
            {
                return ("audio/wav", "audio.wav");
            }

            // OggS
            if (audio[0] == (byte)'O' && audio[1] == (byte)'g' && audio[2] == (byte)'g' && audio[3] == (byte)'S')
            {
                return ("audio/ogg", "audio.ogg");
            }

            // fLaC
            if (audio[0] == (byte)'f' && audio[1] == (byte)'L' && audio[2] == (byte)'a' && audio[3] == (byte)'C')
            {
                return ("audio/flac", "audio.flac");
            }

            // ID3 or MP3 frame sync
            if ((audio[0] == (byte)'I' && audio[1] == (byte)'D' && audio[2] == (byte)'3') ||
                (audio[0] == 0xFF && (audio[1] & 0xE0) == 0xE0))
            {
                return ("audio/mpeg", "audio.mp3");
            }
        }

        return ("audio/wav", "audio.wav");
    }

    private static void ApplyVendorOptions(
        Dictionary<string, object?> payload,
        IDictionary<string, object>? vendorOptions)
    {
        if (vendorOptions is null || vendorOptions.Count == 0)
        {
            return;
        }

        foreach (var kvp in vendorOptions)
        {
            if (kvp.Value is null)
            {
                payload.Remove(kvp.Key);
                continue;
            }

            payload[kvp.Key] = kvp.Value;
        }
    }

    private async IAsyncEnumerable<ChatCompletionChunk> ReadServerSentEvents(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? eventName = null;

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            if (line.Length == 0)
            {
                // A blank line ends the event; a following event names itself again.
                eventName = null;
                continue;
            }

            if (line.StartsWith(Constants.ServerSentEvents.EventField, StringComparison.OrdinalIgnoreCase))
            {
                eventName = line[Constants.ServerSentEvents.EventField.Length..].Trim();
                continue;
            }

            if (!line.StartsWith(Constants.ServerSentEvents.DataField, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var payload = line[Constants.ServerSentEvents.DataField.Length..].Trim();
            if (payload == Constants.ServerSentEvents.Done)
            {
                yield break;
            }

            if (string.IsNullOrWhiteSpace(payload))
            {
                continue;
            }

            // A provider error delivered inside the 200 stream (data: {"error":{...}} or event: error).
            if (AiFailure.TryCreateFromStreamEvent(Id, _dialect.SetupHint, eventName, payload, out var failure))
            {
                Logged(failure, Constants.Operations.Stream);
                throw failure;
            }

            ChatCompletionChunk? chunk = null;
            try
            {
                chunk = JsonSerializer.Deserialize<ChatCompletionChunk>(payload, WireJsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Skipped a malformed {Provider} stream payload ({Length} chars)", Id, payload.Length);
            }

            if (chunk is not null)
            {
                yield return chunk;
            }
        }
    }

    private sealed class ChatCompletionResponse
    {
        public string? id { get; set; }
        public string? model { get; set; }
        public List<ChatChoice>? choices { get; set; }
        public UsageWire? usage { get; set; }
    }

    private sealed class ChatChoice
    {
        public int index { get; set; }
        public ChatMessageWire? message { get; set; }
        public string? finish_reason { get; set; }
    }

    private sealed class ChatMessageWire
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
        public List<EmbeddingData>? data { get; set; }
        public string? model { get; set; }
    }

    private sealed class EmbeddingData
    {
        public int index { get; set; }
        public IList<float>? embedding { get; set; }
    }

    private sealed class ImageGenerationResponse
    {
        public List<ImageDataWire>? data { get; set; }
    }

    private sealed class ImageDataWire
    {
        public string? b64_json { get; set; }
        public string? url { get; set; }
        public string? revised_prompt { get; set; }
    }

    private sealed class TranscriptionResponseWire
    {
        public string? text { get; set; }
        public string? language { get; set; }
        public double? duration { get; set; }
        public List<TranscriptionSegmentWire>? segments { get; set; }
    }

    private sealed class TranscriptionSegmentWire
    {
        public string? text { get; set; }
        public double start { get; set; }
        public double end { get; set; }
    }

    private sealed class ModelsResponse
    {
        public List<ModelItem>? data { get; set; }
    }

    private sealed class ModelItem
    {
        public string? id { get; set; }
        public string? owned_by { get; set; }
    }
}
