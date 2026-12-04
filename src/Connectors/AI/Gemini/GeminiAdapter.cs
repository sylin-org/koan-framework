using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.AI.Adapters;
using Koan.AI.Catalog;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Limits;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;

namespace Koan.AI.Connector.Gemini;

/// <summary>
/// The Gemini REST API (Ai§2): what is Google's own and nothing else. The layer resolves the model, overlays vendor
/// options, reads media, frames and assembles the stream, gates and records the call; the node holds the client and the
/// key. This adapter keeps the <c>generateContent</c> routes, <c>x-goog-api-key</c>, role and part shapes, function
/// shapes, <c>generationConfig</c>, <c>thinkingConfig</c> with the <c>gemini-3</c> switch, block reasons, image
/// modalities, its failure codes and the finish map.
/// </summary>
internal sealed class GeminiAdapter : IChatStream, IToolCalls, INativeSchema, IEmbed, IImagine, IEdit, IAiModelCatalog
{
    /// <summary>Gemini's <c>finishReason</c> values (Ai§3 Finish reason). Gemini answers a function call with
    /// <c>STOP</c>, so an answer that carries tool calls finishes <see cref="AiFinishReason.ToolCalls"/>. A prompt
    /// blocked before any candidate finishes <see cref="AiFinishReason.Blocked"/> with its <c>blockReason</c>.</summary>
    internal static FinishMap Finishes { get; } = new(
        ("STOP", AiFinishReason.Stop),
        ("MAX_TOKENS", AiFinishReason.Length),
        ("SAFETY", AiFinishReason.Blocked),
        ("RECITATION", AiFinishReason.Blocked),
        ("BLOCKLIST", AiFinishReason.Blocked),
        ("PROHIBITED_CONTENT", AiFinishReason.Blocked),
        ("SPII", AiFinishReason.Blocked),
        ("IMAGE_SAFETY", AiFinishReason.Blocked),
        ("IMAGE_PROHIBITED_CONTENT", AiFinishReason.Blocked),
        ("IMAGE_RECITATION", AiFinishReason.Blocked));

    /// <summary>What a generative model takes: images, audio and PDF in, native tools and schema.</summary>
    private static readonly AiModelLimits Generative = new()
    {
        Sees = true, Hears = true, Reads = true, CallsTools = true, Constrains = true
    };

    // batchEmbedContents takes at most 100 requests.
    private const int EmbedBatch = 100;

    // The request members that sit beside generationConfig; every other vendor option goes inside it.
    private static readonly string[] RequestMembers =
        ["contents", "tools", "toolConfig", "safetySettings", "systemInstruction", "generationConfig", "cachedContent"];

    private readonly AdapterGraph _graph;
    private AdapterNode? _node;

    /// <summary>The adapter for <paramref name="options"/>; its node, declared by the AI layer in
    /// <paramref name="graph"/>, holds the client, bound to the route and key with <paramref name="retry"/>.</summary>
    public GeminiAdapter(AdapterGraph graph, GeminiOptions options, AiRetryOptions retry)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        Ai = Profile(
            options ?? throw new ArgumentNullException(nameof(options)),
            retry ?? throw new ArgumentNullException(nameof(retry)));
    }

    public string Id => Constants.Adapter.Type;
    public string Name => Constants.Adapter.Name;
    public string Type => Constants.Adapter.Type;
    public AiProfile Ai { get; }

    private AdapterNode Node => _node ??= _graph.Node(AiSourceSlot.NodeId(Id));

    /// <summary>A cloud source at the configured base, keyed from the options then <c>GEMINI_API_KEY</c> or
    /// <c>GOOGLE_API_KEY</c> and sent as <c>x-goog-api-key</c>, serving the configured models; Google's own codes and
    /// stated waits read from its error bodies.</summary>
    private static AiProfile Profile(GeminiOptions options, AiRetryOptions retry)
    {
        var models = new Dictionary<AiVerb, string>();
        foreach (var (verb, model) in (ReadOnlySpan<(AiVerb, string?)>)
                 [(AiVerb.Chat, options.DefaultModel), (AiVerb.Embed, options.EmbeddingModel),
                  (AiVerb.Imagine, options.ImageModel), (AiVerb.Edit, options.ImageModel)])
        {
            if (!string.IsNullOrWhiteSpace(model)) models[verb] = model.Trim();
        }

        return new AiProfile
        {
            Transport = AiTransport.Cloud,
            Priority = options.Priority,
            Routes = [Base(string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Defaults.BaseUrl : options.BaseUrl)],
            RouteSetting = Constants.Section + ":BaseUrl",
            Usage = UsageShape.Cumulative,
            Node = new AdapterProfile
            {
                Credential = new CredentialResolver()
                    .FromOptions(Constants.Section + ":ApiKey", options.ApiKey)
                    .FromEnvironment(Constants.EnvVars.GeminiApiKey, Constants.EnvVars.GoogleApiKey),
                Http = AiFailure.Profile(
                    Constants.Adapter.Type,
                    Constants.Adapter.SetupHint,
                    retry,
                    TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0
                        ? options.RequestTimeoutSeconds
                        : Constants.Defaults.RequestTimeoutSeconds)) with
                    {
                        CredentialHeader = Constants.Headers.ApiKey,
                        Failures = GeminiFailures.Map,
                        ReadCodes = GeminiFailures.Codes,
                        RetryWait = GeminiFailures.Wait
                    }
            },
            DefaultLimits = Generative with { MaxBatch = EmbedBatch, Dimension = Dimension(options.EmbeddingModel) },
            DefaultModels = models
        };
    }

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Chat, request.Model);
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        using var response = await Send(http, Path(model, Constants.Paths.Generate), Payload(request, model), stream: false, ct)
            .ConfigureAwait(false);
        var answer = await Read(response, GeminiJson.Default.GeminiAnswer, ct).ConfigureAwait(false);

        var candidate = answer.Candidates is { Count: > 0 } candidates ? candidates[0] : null;
        var parts = candidate?.Content?.Parts ?? [];
        var calls = parts.Where(static part => part.FunctionCall is not null).Select(static part => Call(part.FunctionCall!)).ToArray();
        var (finish, native) = FinishOf(answer, candidate, calls.Length > 0);
        return new AiChatResponse
        {
            Text = string.Concat(parts.Where(static part => part.Thought != true).Select(static part => part.Text)),
            Finish = finish,
            NativeFinish = native,
            TokensIn = answer.UsageMetadata?.PromptTokenCount,
            TokensOut = answer.UsageMetadata?.CandidatesTokenCount,
            Model = answer.ModelVersion ?? model,
            AdapterId = Id,
            ToolCalls = calls.Length > 0 ? calls : null
        };
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Chat, request.Model);
        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        using var response = await Send(http, Path(model, Constants.Paths.Stream), Payload(request, model), stream: true, ct)
            .ConfigureAwait(false);

        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, model);
        var calls = 0;
        await foreach (var item in AiStreamReader.Read(response, AiStreamFraming.ServerSentEvents, ct).ConfigureAwait(false))
        {
            if (AiFailure.TryCreateFromStreamEvent(Id, Constants.Adapter.SetupHint, item.Name, item.Data, out var failure))
                throw failure;

            var evt = item.Read(Id, GeminiJson.Default.GeminiAnswer);
            answer.Text(null, evt.ModelVersion);
            answer.Usage(evt.UsageMetadata?.PromptTokenCount, evt.UsageMetadata?.CandidatesTokenCount);

            var candidate = evt.Candidates is { Count: > 0 } candidates ? candidates[0] : null;
            foreach (var part in candidate?.Content?.Parts ?? [])
            {
                if (part.FunctionCall is { } function)
                {
                    var call = Call(function);
                    answer.ToolCallDelta(calls++, call.Id, call.Name, call.ArgumentsJson);
                }
                else if (part.Thought != true && answer.Text(part.Text) is { } chunk)
                {
                    yield return chunk;
                }
            }

            if (candidate?.FinishReason is not null || evt.PromptFeedback?.BlockReason is not null)
            {
                var (finish, native) = FinishOf(evt, candidate, calls > 0);
                answer.Finish(finish, native);
            }
        }

        yield return answer.Final();
    }

    public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Embed, request.Model);
        if (request.Input.Count == 0) return new AiEmbeddingsResponse { Vectors = [], Model = model, Dimension = 0 };

        var resource = "models/" + model;
        var payload = new JsonObject
        {
            ["requests"] = new JsonArray([.. request.Input.Select(text => (JsonNode)new JsonObject
            {
                ["model"] = resource,
                ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) }
            })])
        };

        var http = await Http(request.InternalConnectionString, ct).ConfigureAwait(false);
        using var response = await Send(http, Path(model, Constants.Paths.Embed), payload, stream: false, ct).ConfigureAwait(false);
        var answer = await Read(response, GeminiJson.Default.GeminiEmbeddings, ct).ConfigureAwait(false);

        var vectors = (answer.Embeddings ?? []).Select(static embedding => embedding.Values ?? []).ToList();
        if (vectors.Count == 0 || vectors.Any(static vector => vector.Length == 0))
            throw AiFailure.Empty(Id, $"Gemini model '{model}' answered with no embedding.");

        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = model,
            Dimension = vectors[0].Length,
            TokensIn = answer.UsageMetadata?.PromptTokenCount
        };
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Imagine, request.Model);
        var parts = new JsonArray();
        if (request.Reference is { Length: > 0 } reference) parts.Add(Inline(reference));
        parts.Add(new JsonObject
        {
            ["text"] = string.IsNullOrWhiteSpace(request.Negative) ? request.Prompt : $"{request.Prompt}\nAvoid: {request.Negative}"
        });

        var (image, mime, text, version) = await Picture(request.InternalConnectionString, model, parts, request.Seed, request.VendorOptions, ct)
            .ConfigureAwait(false);
        return new ImagineResponse
        {
            Image = image,
            Format = FormatOf(mime, request.Format),
            Model = version,
            Seed = request.Seed,
            Width = request.Width,
            Height = request.Height,
            RevisedPrompt = text
        };
    }

    public async Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Edit, request.Model);
        var parts = new JsonArray(Inline(request.Image));
        if (request.Mask is { Length: > 0 } mask) parts.Add(Inline(mask));
        parts.Add(new JsonObject { ["text"] = request.Instruction });

        var (image, mime, _, version) = await Picture(request.InternalConnectionString, model, parts, seed: null, request.VendorOptions, ct)
            .ConfigureAwait(false);
        return new EditResponse { Image = image, Format = FormatOf(mime, request.Format), Model = version };
    }

    /// <summary>The models <c>v1beta/models</c> lists, every page, each with the limits Gemini states for it. It runs
    /// inside the node's validate step, so it speaks through the node's client without waiting for the node.</summary>
    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        var http = Node.Http ?? throw Unbound();
        var listed = new List<AiModelDescriptor>();
        string? page = null;
        do
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Paths.Models +
                (page is null ? "" : "?pageToken=" + Uri.EscapeDataString(page)));
            using var response = await http.Send(request, ct: ct).ConfigureAwait(false);
            var models = await Read(response, GeminiJson.Default.GeminiModels, ct).ConfigureAwait(false);
            foreach (var model in models.Models ?? [])
            {
                if (string.IsNullOrWhiteSpace(model.Name)) continue;
                var name = Short(model.Name);
                listed.Add(new AiModelDescriptor
                {
                    Name = name,
                    Family = model.BaseModelId ?? "gemini",
                    AdapterId = Id,
                    AdapterType = Type,
                    Limits = LimitsOf(model, name)
                });
            }

            page = string.IsNullOrWhiteSpace(models.NextPageToken) ? null : models.NextPageToken;
        }
        while (page is not null);

        return listed;
    }

    // An embedding model states its dimension and batch; a generative one its output limit.
    private static AiModelLimits LimitsOf(GeminiModel model, string name)
    {
        var embeds = model.SupportedGenerationMethods is { } methods
            ? methods.Any(static method => method.Contains("embed", StringComparison.OrdinalIgnoreCase))
            : Dimension(name) is not null;
        return embeds
            ? new AiModelLimits { Dimension = Dimension(name), MaxBatch = EmbedBatch }
            : Generative with { MaxOutput = model.OutputTokenLimit };
    }

    /// <summary>The vector width of Gemini's embedding models, which its model list does not state.</summary>
    private static int? Dimension(string? model) => model?.Trim().ToLowerInvariant() switch
    {
        "gemini-embedding-001" => 3072,
        "text-embedding-004" or "embedding-001" => 768,
        { } value when value.StartsWith("gemini-embedding", StringComparison.Ordinal) => 768,
        _ => null
    };

    // ---- the generateContent payload -----------------------------------------------------------------------------

    private JsonObject Payload(AiChatRequest request, string model)
    {
        var system = new JsonArray();
        var contents = new JsonArray();
        (string Role, JsonArray Parts)? last = null;
        foreach (var message in request.Messages)
        {
            if (message.Role.Equals("system", StringComparison.OrdinalIgnoreCase))
            {
                if (SystemText(message) is { Length: > 0 } text) system.Add(new JsonObject { ["text"] = text });
                continue;
            }

            var (role, parts) = Turn(message);
            if (parts.Count == 0) continue;
            // Consecutive turns of one role merge: Gemini alternates user and model.
            if (last is { } open && open.Role == role)
            {
                foreach (var part in parts) open.Parts.Add(part);
                continue;
            }

            var list = new JsonArray([.. parts]);
            contents.Add(new JsonObject { ["role"] = role, ["parts"] = list });
            last = (role, list);
        }

        var payload = new JsonObject { ["contents"] = contents };
        if (system.Count > 0) payload["systemInstruction"] = new JsonObject { ["parts"] = system };
        if (request.Tools is { Count: > 0 } tools)
        {
            payload["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = new JsonArray([.. tools.Select(static tool => (JsonNode)new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? "",
                    ["parameters"] = Json(tool.ParametersSchema)
                })])
            });
        }

        var config = new JsonObject();
        payload["generationConfig"] = config;
        if (request.Options is { } options)
        {
            if (options.Temperature is double temperature) config["temperature"] = temperature;
            if (options.TopP is double topP) config["topP"] = topP;
            if (options.MaxOutputTokens is int maxTokens) config["maxOutputTokens"] = maxTokens;
            if (options.Stop is { Length: > 0 } stop) config["stopSequences"] = new JsonArray([.. stop.Select(static s => (JsonNode?)s)]);
            if (options.Seed is int seed) config["seed"] = seed;
            if (Thinking(options, model) is { } thinking) config[Constants.Thinking.ThinkingConfigField] = thinking;

            if (options.ResponseSchema is JsonElement schema)
            {
                config["responseMimeType"] = "application/json";
                config["responseJsonSchema"] = JsonNode.Parse(schema.GetRawText());
            }
            else if (options.ResponseFormat?.Trim().ToLowerInvariant() is "json" or "json_object")
            {
                config["responseMimeType"] = "application/json";
            }
            else if (options.ResponseFormat?.Trim().ToLowerInvariant() is "text")
            {
                config["responseMimeType"] = "text/plain";
            }

            // A caller's thinkingConfig replaces the one mapped from Effort and ThinkingBudgetTokens.
            if (options.VendorOptions?.ContainsKey(Constants.Thinking.ThinkingConfigField) == true)
                config.Remove(Constants.Thinking.ThinkingConfigField);
            Overlay(payload, config, options.VendorOptions);
        }

        if (config.Count == 0) payload.Remove("generationConfig");
        return payload;
    }

    // Request members lay over the request; every other vendor option over generationConfig.
    private void Overlay(JsonObject payload, JsonObject config, IEnumerable<KeyValuePair<string, JsonElement>>? vendor)
    {
        if (vendor is null) return;
        var options = vendor.ToArray();
        VendorOptionsOverlay.Apply(payload, options.Where(static o => RequestMembers.Contains(o.Key, StringComparer.Ordinal)), Id);
        VendorOptionsOverlay.Apply(config, options.Where(static o => !RequestMembers.Contains(o.Key, StringComparer.Ordinal)), Id);
    }

    private static JsonObject? Thinking(AiPromptOptions options, string model)
    {
        if (model.StartsWith(Constants.Thinking.Gemini3ModelPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (options.Effort is AiReasoningEffort level)
                return new JsonObject { [Constants.Thinking.ThinkingLevelField] = Level(level) };
            return options.ThinkingBudgetTokens is >= -1 and var budget3
                ? new JsonObject { [Constants.Thinking.ThinkingBudgetField] = budget3 }
                : null;
        }

        if (options.ThinkingBudgetTokens is >= -1 and var budget)
            return new JsonObject { [Constants.Thinking.ThinkingBudgetField] = budget };
        return options.Effort is AiReasoningEffort effort
            ? new JsonObject { [Constants.Thinking.ThinkingBudgetField] = Budget(effort) }
            : null;
    }

    private static string Level(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => "MINIMAL",
        AiReasoningEffort.Low => "LOW",
        AiReasoningEffort.High or AiReasoningEffort.Max => "HIGH",
        _ => "MEDIUM"
    };

    private static int Budget(AiReasoningEffort effort) => effort switch
    {
        AiReasoningEffort.Minimal => 512,
        AiReasoningEffort.Low => 1024,
        AiReasoningEffort.High => 16384,
        AiReasoningEffort.Max => 24576,
        _ => 8192
    };

    private static string? SystemText(AiMessage message)
    {
        var text = message.Parts is { Count: > 0 } parts
            ? string.Concat(parts.Where(static p => p.Type.Equals("text", StringComparison.OrdinalIgnoreCase)).Select(static p => p.Text))
            : null;
        return string.IsNullOrEmpty(text) ? message.Content : text;
    }

    private static (string Role, List<JsonNode> Parts) Turn(AiMessage message)
    {
        var parts = new List<JsonNode>();
        if (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in message.Parts ?? [])
            {
                if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                    parts.Add(FunctionResponse(message, part.Text ?? Serialized(part.Data)));
            }

            if (parts.Count == 0) parts.Add(FunctionResponse(message, message.Content));
            return ("user", parts);
        }

        foreach (var part in message.Parts ?? [])
        {
            if (Part(part, message) is { } node) parts.Add(node);
        }

        if (parts.Count == 0 && !string.IsNullOrEmpty(message.Content)) parts.Add(new JsonObject { ["text"] = message.Content });
        var model = message.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                    message.Role.Equals("model", StringComparison.OrdinalIgnoreCase);
        return (model ? "model" : "user", parts);
    }

    private static JsonNode? Part(AiMessagePart part, AiMessage parent)
    {
        if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
        {
            return ToolCallOf(part) is { } call
                ? new JsonObject { ["functionCall"] = new JsonObject { ["name"] = call.Name, ["args"] = Json(call.ArgumentsJson) } }
                : null;
        }

        if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
            return FunctionResponse(parent, part.Text ?? Serialized(part.Data));

        return AiMedia.Of(part) switch
        {
            null => string.IsNullOrEmpty(part.Text) ? null : new JsonObject { ["text"] = part.Text },
            { Url: { } url } media => new JsonObject
            {
                ["fileData"] = new JsonObject { ["mimeType"] = media.MimeType, ["fileUri"] = url.ToString() }
            },
            { Kind: AiMediaKind.Text } text => new JsonObject { ["text"] = text.Text },
            { Bytes.IsEmpty: false } media => new JsonObject
            {
                ["inlineData"] = new JsonObject { ["mimeType"] = media.MimeType, ["data"] = media.Base64 }
            },
            _ => null
        };
    }

    // A function's answer is an object: JSON that is one stays one, anything else is wrapped as its result.
    private static JsonObject FunctionResponse(AiMessage message, string? raw)
    {
        JsonNode? parsed = null;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                parsed = JsonNode.Parse(raw);
            }
            catch (JsonException)
            {
                parsed = JsonValue.Create(raw);
            }
        }

        return new JsonObject
        {
            ["functionResponse"] = new JsonObject
            {
                ["name"] = message.Name ?? message.ToolCallId ?? "tool",
                ["response"] = parsed as JsonObject ?? new JsonObject { ["result"] = parsed ?? JsonValue.Create("") }
            }
        };
    }

    private static AiToolCall? ToolCallOf(AiMessagePart part) => part.Data switch
    {
        AiToolCall call => call,
        JsonElement { ValueKind: JsonValueKind.Object } element => element.Deserialize(GeminiJson.Default.AiToolCall),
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

    // ---- answers -------------------------------------------------------------------------------------------------

    // A prompt blocked before any candidate finishes Blocked with its blockReason; an answer that calls a function
    // finishes ToolCalls (Gemini says STOP); otherwise the candidate's finishReason through the map.
    private static (AiFinishReason? Finish, string? Native) FinishOf(GeminiAnswer answer, GeminiCandidate? candidate, bool called)
    {
        if (candidate is null && answer.PromptFeedback?.BlockReason is { Length: > 0 } blocked)
            return (AiFinishReason.Blocked, blocked);

        var native = candidate?.FinishReason;
        var finish = Finishes.Map(native);
        return (called && finish is null or AiFinishReason.Stop ? AiFinishReason.ToolCalls : finish, native);
    }

    private static AiToolCall Call(GeminiFunctionCall call) => new()
    {
        Id = string.IsNullOrWhiteSpace(call.Id) ? call.Name : call.Id,
        Name = call.Name ?? "",
        ArgumentsJson = call.Args is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } args ? args.GetRawText() : "{}"
    };

    // The image verbs: one user turn, text and image out. A blocked prompt or a blocked image fails as Blocked; an
    // answer with no image part is empty.
    private async Task<(byte[] Image, string? Mime, string? Text, string Model)> Picture(
        string? endpoint,
        string model,
        JsonArray parts,
        long? seed,
        IDictionary<string, object>? vendor,
        CancellationToken ct)
    {
        var config = new JsonObject { ["responseModalities"] = new JsonArray("TEXT", "IMAGE") };
        if (seed is long value) config["seed"] = value;
        var payload = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = config
        };
        Overlay(payload, config, Elements(vendor));

        var http = await Http(endpoint, ct).ConfigureAwait(false);
        using var response = await Send(http, Path(model, Constants.Paths.Generate), payload, stream: false, ct).ConfigureAwait(false);
        var answer = await Read(response, GeminiJson.Default.GeminiAnswer, ct).ConfigureAwait(false);

        var candidate = answer.Candidates is { Count: > 0 } candidates ? candidates[0] : null;
        var answered = candidate?.Content?.Parts ?? [];
        var blob = answered.FirstOrDefault(static part => !string.IsNullOrWhiteSpace(part.InlineData?.Data))?.InlineData;
        var text = string.Concat(answered.Where(static part => part.Thought != true && part.InlineData is null).Select(static part => part.Text));
        if (blob is null)
        {
            if (FinishOf(answer, candidate, called: false) is (AiFinishReason.Blocked, var reason))
            {
                throw new AdapterFailureException(
                    AiFailure.Meaning(AiFailureKind.Blocked),
                    reason,
                    retrySafe: false,
                    string.Format(CultureInfo.InvariantCulture, Constants.Messages.ImageBlocked, Id, model, reason),
                    nodeId: AiFailure.NodeIdOf(Id));
            }

            throw AiFailure.Empty(Id, $"Gemini model '{model}' did not return an image part.");
        }

        return (Convert.FromBase64String(blob.Data!), blob.MimeType, text.Length > 0 ? text : null, answer.ModelVersion ?? model);
    }

    private static JsonObject Inline(byte[] bytes) => new()
    {
        ["inlineData"] = new JsonObject { ["mimeType"] = AiMedia.Sniff(bytes) ?? "image/png", ["data"] = Convert.ToBase64String(bytes) }
    };

    private static ImageFormat FormatOf(string? mime, ImageFormat fallback) => mime?.ToLowerInvariant() switch
    {
        "image/jpeg" or "image/jpg" => ImageFormat.Jpeg,
        "image/webp" => ImageFormat.WebP,
        "image/png" => ImageFormat.Png,
        _ => fallback
    };

    // The image verbs carry their vendor options as objects; each value must be JSON, a string, a number or a bool.
    private List<KeyValuePair<string, JsonElement>>? Elements(IDictionary<string, object>? vendor)
        => vendor?.Select(option => KeyValuePair.Create(option.Key, option.Value switch
        {
            null => default,
            JsonElement element => element,
            JsonNode node => JsonSerializer.SerializeToElement(node, GeminiJson.Default.JsonNode),
            var value when Scalar(value) is { } scalar => JsonSerializer.SerializeToElement(scalar, GeminiJson.Default.JsonNode),
            _ => throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                nativeCode: null,
                retrySafe: false,
                $"The vendor option '{option.Key}' for '{Id}' is a {option.Value.GetType().Name}; pass JSON, a string, a number or a bool.",
                nodeId: AiFailure.NodeIdOf(Id))
        })).ToList();

    private static JsonNode? Scalar(object value) => value switch
    {
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        float number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        _ => null
    };

    // ---- the wire ------------------------------------------------------------------------------------------------

    // The request's model, else the profile's default for the verb (the layer's resolution); Gemini's "models/" prefix
    // is its own resource spelling and is dropped.
    private string ModelOf(AiVerb verb, string? requested)
        => AiModelCatalog.Resolve(this, verb, requested) is { } model
            ? Short(model)
            : throw new AdapterFailureException(
                AdapterFailureKind.InvalidRequest,
                nativeCode: null,
                retrySafe: false,
                $"Gemini needs a model for {verb}: name one on the request, or set its default under {Constants.Section}.",
                nodeId: AiFailure.NodeIdOf(Id));

    private static string Short(string model)
        => model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? model["models/".Length..] : model;

    private static string Path(string model, string method) => $"{Constants.Paths.Models}/{Uri.EscapeDataString(model)}:{method}";

    // First use waits for the node (core 5.3), then speaks through the client it binds: at the endpoint a request
    // names (another origin gets no key) or at the node's route.
    private async ValueTask<AdapterHttp> Http(string? endpoint, CancellationToken ct)
    {
        await Node.Ready(ct).ConfigureAwait(false);
        var http = Node.Http ?? throw Unbound();
        return string.IsNullOrWhiteSpace(endpoint) ? http : http.At(new Uri(Base(endpoint), UriKind.Absolute));
    }

    private InvalidOperationException Unbound() => new($"The node of '{Id}' holds no client; its profile declares HTTP.");

    // Inference calls are declared safe to repeat (core step 1).
    private static Task<HttpResponseMessage> Send(AdapterHttp http, string path, JsonObject payload, bool stream, CancellationToken ct)
        => http.Send(HttpMethod.Post, path, payload, GeminiJson.Default.JsonObject, RetryScope.Safe, stream, neverCapture: false, ct);

    private async Task<T> Read<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false)
                   ?? throw AiFailure.Empty(Id, "Gemini answered with an empty body.");
        }
        catch (JsonException error)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.InvalidResponse,
                nativeCode: null,
                retrySafe: false,
                "Gemini answered with a body that is not its JSON.",
                innerException: error,
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    private static string Base(string route) => route.Trim().TrimEnd('/');
}
