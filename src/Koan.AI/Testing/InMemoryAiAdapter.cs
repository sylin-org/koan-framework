using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Testing;

public sealed class InMemoryAiBuilder
{
    internal readonly ConcurrentDictionary<string, Func<string, string>> TypedStubs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When true, structured requests carrying a <c>ResponseSchema</c> or <c>ResponseSchemaName</c>
    /// without a matching configured stub throw <see cref="InvalidOperationException"/> immediately
    /// instead of returning generic <c>"inmemory: ..."</c> text.
    /// </summary>
    public bool StrictSchemaStubs { get; set; }

    internal Func<AiChatRequest, string>? ChatResponder { get; private set; }
    internal Func<AiChatRequest, AiChatResponse>? ChatResponseResponder { get; private set; }
    internal Func<EvaluateRequest, (double Score, string? Reason)>? JudgeEvaluator { get; private set; }
    internal Func<ImagineRequest, byte[]>? ImageGenerator { get; private set; }
    internal Func<RerankRequest, IReadOnlyList<RankedDocument>>? RerankEvaluator { get; private set; }
    internal Func<string, float[]>? Embedder { get; private set; }
    internal byte[]? SpeechAudio { get; private set; }
    internal string? TranscriptionText { get; private set; }
    internal string? OcrText { get; private set; }

    public InMemoryAiBuilder Stub<T>(Func<string, T> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        TypedStubs[AiShape<T>.SchemaName] = input =>
        {
            var value = factory(input);
            return JsonSerializer.Serialize(value, KoanJson.WireOptions);
        };
        return this;
    }

    public InMemoryAiBuilder Stub<T>(T fixedInstance)
        => Stub(_ => fixedInstance);

    public InMemoryAiBuilder StubChat(Func<AiChatRequest, string> responder)
    {
        ChatResponder = responder ?? throw new ArgumentNullException(nameof(responder));
        return this;
    }

    public InMemoryAiBuilder StubChat(string fixedText)
    {
        ArgumentNullException.ThrowIfNull(fixedText);
        ChatResponder = _ => fixedText;
        return this;
    }

    public InMemoryAiBuilder StubChatResponse(Func<AiChatRequest, AiChatResponse> responder)
    {
        ChatResponseResponder = responder ?? throw new ArgumentNullException(nameof(responder));
        return this;
    }

    public InMemoryAiBuilder StubJudge(Func<EvaluateRequest, (double Score, string? Reason)> evaluator)
    {
        JudgeEvaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        return this;
    }

    public InMemoryAiBuilder StubJudge(double fixedScore, string? reason = null)
    {
        JudgeEvaluator = _ => (fixedScore, reason);
        return this;
    }

    public InMemoryAiBuilder StubImage(Func<ImagineRequest, byte[]> generator)
    {
        ImageGenerator = generator ?? throw new ArgumentNullException(nameof(generator));
        return this;
    }

    public InMemoryAiBuilder StubImage(byte[] fixedBytes)
    {
        ArgumentNullException.ThrowIfNull(fixedBytes);
        ImageGenerator = _ => fixedBytes;
        return this;
    }

    public InMemoryAiBuilder StubSpeech(byte[]? audio = null)
    {
        SpeechAudio = audio ?? InMemoryAiAdapter.DefaultAudioBytes;
        return this;
    }

    public InMemoryAiBuilder StubTranscription(string text)
    {
        TranscriptionText = text ?? throw new ArgumentNullException(nameof(text));
        return this;
    }

    public InMemoryAiBuilder StubOcr(string text)
    {
        OcrText = text ?? throw new ArgumentNullException(nameof(text));
        return this;
    }

    public InMemoryAiBuilder StubRerank(Func<RerankRequest, IReadOnlyList<RankedDocument>> reranker)
    {
        RerankEvaluator = reranker ?? throw new ArgumentNullException(nameof(reranker));
        return this;
    }

    public InMemoryAiBuilder StubEmbed(Func<string, float[]> embedder)
    {
        Embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));
        return this;
    }

    public InMemoryAiBuilder StrictSchemas(bool enabled = true)
    {
        StrictSchemaStubs = enabled;
        return this;
    }
}

public sealed class InMemoryAiAdapter :
    IChatAdapter,
    IEmbedAdapter,
    IEvaluatorAdapter,
    IRerankAdapter,
    IImagineAdapter,
    IEditAdapter,
    ISpeakAdapter,
    ITranscribeAdapter,
    IOcrAdapter,
    IAiSourceInspector
{
    internal const string ProviderId = "inmemory-ai";
    internal const int EmbeddingDimensions = 384;

    // Valid 1x1 transparent PNG
    internal static readonly byte[] DefaultPngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    // Minimal ID3-tagged MP3 stub payload
    internal static readonly byte[] DefaultAudioBytes =
        [0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    private static readonly IReadOnlySet<string> SupportedCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Embed,
            AiCapability.BatchEmbed,
            AiCapability.Vision,
            AiCapability.Streaming,
            AiCapability.Tools,
            AiCapability.JsonMode,
            AiCapability.JsonSchema,
            AiCapability.Evaluate,
            AiCapability.Rerank,
            AiCapability.Imagine,
            AiCapability.Edit,
            AiCapability.Speak,
            AiCapability.Transcribe,
            AiCapability.Ocr,
            AiCapability.AudioIn,
            AiCapability.PdfIn,
        };

    private readonly InMemoryAiBuilder _builder;

    public InMemoryAiAdapter(InMemoryAiBuilder? builder = null)
    {
        _builder = builder ?? new InMemoryAiBuilder();
    }

    public string Id => ProviderId;
    public string Name => "In-Memory AI Adapter";
    public string Type => ProviderId;
    public IReadOnlySet<string> Capabilities => SupportedCapabilities;

    public bool CanServe(AiChatRequest request) => true;

    public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (request.Options?.ResponseSchemaName is { Length: > 0 } schemaName &&
            _builder.TypedStubs.TryGetValue(schemaName, out var typedFactory))
        {
            var userInput = ExtractLastUserText(request);
            var json = typedFactory(userInput);
            return Task.FromResult(new AiChatResponse
            {
                Text = json,
                FinishReason = "stop",
                TokensIn = EstimateTokens(userInput),
                TokensOut = EstimateTokens(json),
                Model = request.Model ?? "inmemory-chat",
                AdapterId = Id
            });
        }

        if (_builder.ChatResponseResponder is not null)
        {
            var custom = _builder.ChatResponseResponder(request);
            return Task.FromResult(custom with
            {
                AdapterId = Id,
                Model = custom.Model ?? request.Model ?? "inmemory-chat"
            });
        }

        if (_builder.ChatResponder is null &&
            _builder.StrictSchemaStubs &&
            (request.Options?.ResponseSchema is not null || !string.IsNullOrWhiteSpace(request.Options?.ResponseSchemaName)))
        {
            var schemaLabel = string.IsNullOrWhiteSpace(request.Options?.ResponseSchemaName)
                ? "(unnamed JSON schema)"
                : request.Options.ResponseSchemaName;
            var promptPreview = ExtractLastUserText(request);
            if (promptPreview.Length > 80)
            {
                promptPreview = promptPreview[..80] + "...";
            }

            throw new InvalidOperationException(
                $"InMemoryAiAdapter has StrictSchemaStubs enabled and no configured stub matched structured request " +
                $"for schema '{schemaLabel}' (request: \"{promptPreview}\"). Register a stub via Stub<T>(...) or StubChat(...).");
        }

        var text = _builder.ChatResponder is not null
            ? _builder.ChatResponder(request)
            : $"inmemory: {ExtractLastUserText(request)}";

        return Task.FromResult(new AiChatResponse
        {
            Text = text,
            FinishReason = "stop",
            TokensIn = EstimateTokens(ExtractLastUserText(request)),
            TokensOut = EstimateTokens(text),
            Model = request.Model ?? "inmemory-chat",
            AdapterId = Id
        });
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var full = await Chat(request, ct).ConfigureAwait(false);
        var tokens = full.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            yield return new AiChatChunk { DeltaText = full.Text, Index = 0, Model = full.Model, AdapterId = Id };
            yield break;
        }

        for (var i = 0; i < tokens.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var delta = i == 0 ? tokens[i] : " " + tokens[i];
            yield return new AiChatChunk
            {
                DeltaText = delta,
                Index = i,
                Model = full.Model,
                AdapterId = Id
            };
        }
    }

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var vectors = request.Input
            .Select(text => _builder.Embedder is not null
                ? _builder.Embedder(text)
                : ComputeDeterministicEmbedding(text))
            .ToList();

        var dimension = vectors.FirstOrDefault()?.Length ?? EmbeddingDimensions;
        return Task.FromResult(new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = request.Model ?? "inmemory-embed",
            Dimension = dimension
        });
    }

    public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (_builder.JudgeEvaluator is not null)
        {
            var (score, reason) = _builder.JudgeEvaluator(request);
            return Task.FromResult(new EvaluateResponse
            {
                Score = Math.Clamp(score, 0.0, 1.0),
                Reason = reason,
                Model = request.Model ?? "inmemory-judge"
            });
        }

        double defaultScore;
        string defaultReason;
        if (!string.IsNullOrWhiteSpace(request.Reference))
        {
            defaultScore = string.Equals(request.Candidate.Trim(), request.Reference.Trim(), StringComparison.OrdinalIgnoreCase)
                ? 1.0
                : ComputeTokenOverlapSimilarity(request.Candidate, request.Reference);
            defaultReason = "Deterministic token overlap score against reference.";
        }
        else
        {
            defaultScore = 0.85;
            defaultReason = "Default in-memory judge pass.";
        }

        return Task.FromResult(new EvaluateResponse
        {
            Score = defaultScore,
            Reason = defaultReason,
            Model = request.Model ?? "inmemory-judge"
        });
    }

    public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (_builder.RerankEvaluator is not null)
        {
            return Task.FromResult(new RerankResponse
            {
                Documents = _builder.RerankEvaluator(request),
                Model = request.Model ?? "inmemory-rerank"
            });
        }

        var ranked = request.Documents
            .Select((doc, idx) => new RankedDocument
            {
                Index = idx,
                Document = doc,
                Score = ComputeTokenOverlapSimilarity(request.Query, doc)
            })
            .Where(d => request.Threshold is null || d.Score >= request.Threshold.Value)
            .OrderByDescending(static d => d.Score)
            .Take(request.TopN ?? request.Documents.Count)
            .ToArray();

        return Task.FromResult(new RerankResponse
        {
            Documents = ranked,
            Model = request.Model ?? "inmemory-rerank"
        });
    }

    public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var bytes = _builder.ImageGenerator is not null
            ? _builder.ImageGenerator(request)
            : DefaultPngBytes;

        return Task.FromResult(new ImagineResponse
        {
            Image = bytes,
            Format = request.Format,
            Model = request.Model ?? "inmemory-image",
            Seed = request.Seed ?? 42,
            Width = request.Width ?? 1,
            Height = request.Height ?? 1,
            RevisedPrompt = request.Prompt
        });
    }

    public Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var bytes = _builder.ImageGenerator is not null
            ? _builder.ImageGenerator(new ImagineRequest { Prompt = request.Instruction, Model = request.Model })
            : DefaultPngBytes;

        return Task.FromResult(new EditResponse
        {
            Image = bytes,
            Format = request.Format,
            Model = request.Model ?? "inmemory-edit"
        });
    }

    public Task<SpeakResponse> Speak(SpeakRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(new SpeakResponse
        {
            Audio = _builder.SpeechAudio ?? DefaultAudioBytes,
            Format = request.Format,
            Model = request.Model ?? "inmemory-tts",
            Voice = request.Voice ?? "alloy",
            Duration = TimeSpan.FromMilliseconds(250)
        });
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>>? StreamSpeak(SpeakRequest request, CancellationToken ct = default)
        => null;

    public Task<TranscribeResponse> Transcribe(TranscribeRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(new TranscribeResponse
        {
            Text = _builder.TranscriptionText ?? "inmemory transcription",
            Language = request.Language ?? "en",
            Duration = TimeSpan.FromMilliseconds(250),
            Model = request.Model ?? "inmemory-stt"
        });
    }

    public IAsyncEnumerable<TranscribeSegment>? StreamTranscribe(
        Stream audioStream,
        TranscribeRequest request,
        CancellationToken ct = default)
        => null;

    public Task<OcrResponse> Recognize(OcrRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(new OcrResponse
        {
            Text = _builder.OcrText ?? "inmemory ocr",
            Format = request.Format,
            Model = request.Model ?? "inmemory-ocr",
            Confidence = 1.0
        });
    }

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        IReadOnlyList<AiModelDescriptor> models =
        [
            new AiModelDescriptor { Name = "inmemory-chat", Family = "inmemory", AdapterId = Id, AdapterType = Type },
            new AiModelDescriptor { Name = "inmemory-embed", Family = "inmemory", AdapterId = Id, AdapterType = Type },
        ];
        return Task.FromResult(models);
    }

    public Task<AiSourceInspection> InspectAsync(AiSourceCandidate candidate, CancellationToken ct = default)
    {
        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = true,
            Models = ["inmemory-chat", "inmemory-embed"],
            ModelsAvailable = true,
            Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase)
        });
    }

    internal static float[] ComputeDeterministicEmbedding(string text)
    {
        var vector = new float[EmbeddingDimensions];
        var tokens = Tokenize(text);

        if (tokens.Length == 0)
        {
            vector[0] = 1f;
            return vector;
        }

        foreach (var token in tokens)
        {
            var h1 = Fnv1a64(token);
            var h2 = Fnv1a64("s:" + token);

            for (var k = 0; k < 4; k++)
            {
                var idx = (int)((h1 + (ulong)(k * 97)) % EmbeddingDimensions);
                var sign = ((h2 >> k) & 1UL) == 0 ? 1f : -1f;
                vector[idx] += sign;
            }
        }

        double sumSq = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            sumSq += vector[i] * vector[i];
        }

        if (sumSq <= 0)
        {
            vector[0] = 1f;
            return vector;
        }

        var invNorm = (float)(1.0 / Math.Sqrt(sumSq));
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] *= invNorm;
        }

        return vector;
    }

    private static double ComputeTokenOverlapSimilarity(string a, string b)
    {
        var ta = Tokenize(a).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tb = Tokenize(b).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ta.Count == 0 || tb.Count == 0)
        {
            return 0.0;
        }

        var intersection = ta.Count(tb.Contains);
        var union = ta.Count + tb.Count - intersection;
        return union == 0 ? 0.0 : (double)intersection / union;
    }

    private static string[] Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                current.Append(char.ToLowerInvariant(ch));
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens.ToArray();
    }

    private static ulong Fnv1a64(string value)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offset;
        foreach (var ch in value)
        {
            hash ^= ch;
            hash *= prime;
        }

        return hash;
    }

    private static string ExtractLastUserText(AiChatRequest request)
    {
        for (var i = request.Messages.Count - 1; i >= 0; i--)
        {
            var msg = request.Messages[i];
            if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(msg.Content))
                {
                    return msg.Content;
                }

                if (msg.Parts is { Count: > 0 })
                {
                    var joined = string.Concat(msg.Parts.Where(static p => p.Text is not null).Select(static p => p.Text));
                    if (!string.IsNullOrWhiteSpace(joined))
                    {
                        return joined;
                    }
                }
            }
        }

        return request.Messages.LastOrDefault()?.Content ?? "";
    }

    private static int EstimateTokens(string text)
        => string.IsNullOrEmpty(text) ? 0 : Math.Max(1, text.Length / 4);
}

internal sealed class InMemoryAiProviderActivator : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(IServiceProvider services, CancellationToken cancellationToken)
    {
        var adapter = services.GetRequiredService<InMemoryAiAdapter>();
        var capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = "inmemory-chat", AutoDownload = false },
            ["Embedding"] = new() { Model = "inmemory-embed", Dimensions = InMemoryAiAdapter.EmbeddingDimensions, AutoDownload = false },
            ["Ocr"] = new() { Model = "inmemory-ocr", AutoDownload = false },
            ["Vision"] = new() { Model = "inmemory-vision", AutoDownload = false },
            ["Evaluate"] = new() { Model = "inmemory-judge", AutoDownload = false },
            ["Rerank"] = new() { Model = "inmemory-rerank", AutoDownload = false },
            ["Imagine"] = new() { Model = "inmemory-image", AutoDownload = false },
            ["Edit"] = new() { Model = "inmemory-edit", AutoDownload = false },
            ["Speak"] = new() { Model = "inmemory-tts", AutoDownload = false },
            ["Transcribe"] = new() { Model = "inmemory-stt", AutoDownload = false },
            ["JsonSchema"] = new() { Model = "inmemory-chat", AutoDownload = false }
        };

        var source = new AiSourceDefinition
        {
            Name = InMemoryAiAdapter.ProviderId,
            Provider = InMemoryAiAdapter.ProviderId,
            Priority = 1000,
            Policy = "Fallback",
            Origin = "inmemory-testing",
            IsAutoDiscovered = false,
            Capabilities = capabilities,
            Members =
            [
                new AiMemberDefinition
                {
                    Name = $"{InMemoryAiAdapter.ProviderId}::local",
                    ConnectionString = "inmemory://local",
                    Order = 0,
                    Capabilities = capabilities,
                    Origin = "inmemory-testing",
                    IsAutoDiscovered = false,
                    HealthState = MemberHealthState.Healthy
                }
            ]
        };

        services.GetService<IAiEndpointCatalog>()?.Register(new AiEndpointDescriptor(
            Id: InMemoryAiAdapter.ProviderId,
            Name: adapter.Name,
            ProviderFamily: "inmemory",
            Transport: "inmemory",
            State: AiEndpointState.Functional,
            Version: "1.0",
            Capabilities: adapter.Capabilities.OrderBy(static c => c, StringComparer.OrdinalIgnoreCase).ToArray(),
            BaselinePriority: 1000));

        return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        });
    }
}
