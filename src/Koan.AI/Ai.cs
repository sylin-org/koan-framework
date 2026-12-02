using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Caching;
using Koan.AI.Context;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resolution;
using Koan.AI.Sources;
using Koan.Core.Hosting.App;
using Koan.Core.Json;

namespace Koan.AI;

/// <summary>
/// Static facade for Koan AI operations.
/// Single entry point for Chat, Understand, Judge, Embed, OCR, Imagine, Transcribe,
/// Speak, Describe, Classify, Extract, Rerank, Translate, Moderate, Edit, Render, and Traced execution
/// with capability-aware routing.
/// </summary>
public static class Ai
{
    private const string ClientOperation = "AI client";
    private const string AdapterSelectionOperation = "AI adapter selection";

    private static readonly AsyncLocal<IAiPipeline?> _override = new();

    /// <summary>
    /// Discovery catalog and live runtime source selection for Cloud, CLI, and Local AI endpoints.
    /// </summary>
    public static AiSourceSelector Sources { get; } = new();

    /// <summary>
    /// Override the AI pipeline for the current async context (useful for testing).
    /// </summary>
    public static IDisposable With(IAiPipeline @override)
    {
        var prev = _override.Value;
        _override.Value = @override;
        return new Reset(() => _override.Value = prev);
    }

    // ========================================================================
    // Traced
    // ========================================================================

    /// <summary>
    /// Execute an async AI workflow while capturing step-level latency, tokens, and provider receipts.
    /// </summary>
    public static Task<AiTraced<T>> Traced<T>(Func<Task<T>> operation)
        => AiTraceScope.RunAsync(operation);

    /// <summary>
    /// Execute an async AI workflow while streaming live step-started, step-completed, and final completion events.
    /// </summary>
    public static IAsyncEnumerable<AiTraceEvent> StreamTrace<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken ct = default)
        => AiTraceScope.StreamAsync(operation, ct);

    // ========================================================================
    // Understand (input/media -> typed & validated object with 1 repair retry)
    // ========================================================================

    /// <summary>
    /// Extract and validate a strongly typed object <typeparamref name="T"/> from text input using
    /// compiled <see cref="AiShape{T}"/> JSON Schema constraints and one bounded repair retry.
    /// </summary>
    public static async Task<T> Understand<T>(
        string input,
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new ArgumentException("Input is required.", nameof(input));

        var effectiveInstruction = !string.IsNullOrWhiteSpace(instruction)
            ? instruction
            : AiShape<T>.DefaultPrompt;

        var systemPrompt = BuildUnderstandSystemPrompt<T>(effectiveInstruction, options?.SystemPrompt);
        var chatOptions = (options ?? new ChatOptions()) with
        {
            SystemPrompt = systemPrompt,
            ResponseFormat = options?.ResponseFormat ?? "json_object",
            ResponseSchema = options?.ResponseSchema ?? AiShape<T>.Schema,
            ResponseSchemaName = options?.ResponseSchemaName ?? AiShape<T>.SchemaName
        };

        if (AiCache.TryGetPolicy(typeof(T), out var cachePolicy) &&
            options?.Tools is not { Count: > 0 } &&
            options?.Messages is not { Count: > 0 } &&
            options?.Attachments is not { Count: > 0 })
        {
            var (scopeSource, _) = AiCategoryScope.ResolveMerged("Chat", options?.Source);
            var systemPromptHash = options?.SystemPrompt is { Length: > 0 } rawSystemPrompt
                ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawSystemPrompt)))
                : "";
            var modelOrSource = $"{scopeSource ?? ""}|{options?.Model ?? ""}|{systemPromptHash}|{options?.Temperature}";
            var cacheKey = AiCache.BuildKey(typeof(T), modelOrSource, input, effectiveInstruction);
            var sw = Stopwatch.StartNew();
            var (hit, cached) = await AiCache.TryGetAsync<T>(cacheKey, ct).ConfigureAwait(false);
            if (hit && cached is not null)
            {
                sw.Stop();
                var stepName = $"Understand<{typeof(T).Name}>";
                AiTraceScope.RecordStepStarted(new AiStepReceipt(stepName, "CacheHit", "cache", options?.Model, null, null, TimeSpan.Zero, "cache-hit"));
                AiTraceScope.Record(new AiStepReceipt(stepName, "CacheHit", "cache", options?.Model, 0, 0, sw.Elapsed, "cache-hit"));
                return cached;
            }

            var fresh = await ExecuteUnderstandWithRepairAsync<T>(BuildChatRequest(input, chatOptions), ct).ConfigureAwait(false);
            await AiCache.SetAsync(cacheKey, fresh, cachePolicy, ct).ConfigureAwait(false);
            return fresh;
        }

        var request = BuildChatRequest(input, chatOptions);
        return await ExecuteUnderstandWithRepairAsync<T>(request, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Extract and validate a strongly typed object <typeparamref name="T"/> from media bytes
    /// (image, PDF, audio) using compiled <see cref="AiShape{T}"/> JSON Schema constraints and one bounded repair retry.
    /// </summary>
    public static Task<T> Understand<T>(
        byte[] mediaBytes,
        string mimeType = "image/jpeg",
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        if (mediaBytes is null || mediaBytes.Length == 0)
            throw new ArgumentException("Media data is required.", nameof(mediaBytes));

        var effectiveMime = string.IsNullOrWhiteSpace(mimeType) ? "image/jpeg" : mimeType.Trim();
        var effectiveInstruction = !string.IsNullOrWhiteSpace(instruction)
            ? instruction
            : AiShape<T>.DefaultPrompt ?? $"Analyze the provided content and return a JSON object matching {typeof(T).Name}.";

        var systemPrompt = BuildUnderstandSystemPrompt<T>(null, options?.SystemPrompt);
        ChatOptions chatOptions;

        if (effectiveMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            chatOptions = (options ?? new ChatOptions()) with
            {
                SystemPrompt = systemPrompt,
                Image = mediaBytes,
                ImageMimeType = effectiveMime,
                ResponseFormat = options?.ResponseFormat ?? "json_object",
                ResponseSchema = options?.ResponseSchema ?? AiShape<T>.Schema,
                ResponseSchemaName = options?.ResponseSchemaName ?? AiShape<T>.SchemaName
            };
        }
        else
        {
            var partType = effectiveMime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
                ? "pdf"
                : effectiveMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                    ? "audio"
                    : "binary";

            var messages = new List<AiMessage>();
            if (options?.Messages is { Count: > 0 })
            {
                messages.AddRange(options.Messages);
            }

            messages.Add(new AiMessage("user", effectiveInstruction)
            {
                Parts =
                [
                    new AiMessagePart { Type = "text", Text = effectiveInstruction },
                    new AiMessagePart { Type = partType, Data = mediaBytes, MimeType = effectiveMime }
                ]
            });

            chatOptions = (options ?? new ChatOptions()) with
            {
                SystemPrompt = systemPrompt,
                Messages = messages,
                ResponseFormat = options?.ResponseFormat ?? "json_object",
                ResponseSchema = options?.ResponseSchema ?? AiShape<T>.Schema,
                ResponseSchemaName = options?.ResponseSchemaName ?? AiShape<T>.SchemaName
            };
        }

        var request = BuildChatRequest(effectiveInstruction, chatOptions);
        return ExecuteUnderstandWithRepairAsync<T>(request, ct);
    }

    /// <summary>
    /// Extract and validate a strongly typed object <typeparamref name="T"/> from text input and one or more
    /// <see cref="AiAttachment"/> payloads using compiled <see cref="AiShape{T}"/> JSON Schema constraints
    /// and one bounded repair retry.
    /// </summary>
    public static Task<T> Understand<T>(
        string input,
        IReadOnlyList<AiAttachment> attachments,
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        if (string.IsNullOrWhiteSpace(input) && attachments.Count == 0)
            throw new ArgumentException("Input or attachments are required.", nameof(input));

        var effectiveInput = string.IsNullOrWhiteSpace(input)
            ? (AiShape<T>.DefaultPrompt ?? $"Analyze the provided content and return a JSON object matching {typeof(T).Name}.")
            : input;

        var effectiveInstruction = !string.IsNullOrWhiteSpace(instruction)
            ? instruction
            : AiShape<T>.DefaultPrompt;

        var systemPrompt = BuildUnderstandSystemPrompt<T>(effectiveInstruction, options?.SystemPrompt);
        var mergedAttachments = AiAttachmentNormalizer.Merge(options?.Attachments, attachments);

        var chatOptions = (options ?? new ChatOptions()) with
        {
            SystemPrompt = systemPrompt,
            Attachments = mergedAttachments,
            ResponseFormat = options?.ResponseFormat ?? "json_object",
            ResponseSchema = options?.ResponseSchema ?? AiShape<T>.Schema,
            ResponseSchemaName = options?.ResponseSchemaName ?? AiShape<T>.SchemaName
        };

        var request = BuildChatRequest(effectiveInput, chatOptions);
        return ExecuteUnderstandWithRepairAsync<T>(request, ct);
    }

    // ========================================================================
    // Judge (candidate + optional reference -> JudgeVerdict)
    // ========================================================================

    /// <summary>
    /// Evaluate a candidate output using <see cref="IEvaluatorAdapter"/> when available,
    /// <see cref="IRerankAdapter"/> when a reference is supplied, or structured <see cref="Understand{T}(string, string?, ChatOptions?, CancellationToken)"/> fallback.
    /// When System-1 produces an <see cref="JudgeDisposition.Uncertain"/> verdict and <paramref name="escalateUncertain"/> is true,
    /// escalates to System-2 structured LLM evaluation when a Chat adapter is available.
    /// </summary>
    public static async Task<JudgeVerdict> Judge(
        string candidate,
        string? reference = null,
        string? instruction = null,
        double passAbove = 0.80,
        double rejectBelow = 0.35,
        string? source = null,
        string? model = null,
        bool escalateUncertain = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            throw new ArgumentException("Candidate is required.", nameof(candidate));

        if (TryFindAdapter<IEvaluatorAdapter>(AiCapability.Evaluate, source, out var evaluator) && evaluator is not null)
        {
            AiTraceScope.RecordStepStarted(new AiStepReceipt(
                Name: "Judge",
                Kind: "Evaluate",
                Provider: evaluator.Id,
                Model: model,
                TokensIn: null,
                TokensOut: null,
                Latency: TimeSpan.Zero));

            var sw = Stopwatch.StartNew();
            var eval = await evaluator.Evaluate(new EvaluateRequest
            {
                Candidate = candidate,
                Reference = reference,
                Instruction = instruction,
                Model = model
            }, ct).ConfigureAwait(false);
            sw.Stop();

            AiTraceScope.Record(new AiStepReceipt(
                Name: "Judge",
                Kind: "Evaluate",
                Provider: evaluator.Id,
                Model: eval.Model ?? model,
                TokensIn: null,
                TokensOut: null,
                Latency: sw.Elapsed));

            var verdict = ToJudgeVerdict(eval.Score, eval.Reason, eval.Model ?? model, passAbove, rejectBelow);
            return await TryEscalateUncertainJudgeAsync(
                verdict,
                evaluator,
                candidate,
                reference,
                instruction,
                passAbove,
                rejectBelow,
                source,
                model,
                escalateUncertain,
                ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(reference) &&
            TryFindAdapter<IRerankAdapter>(AiCapability.Rerank, source, out var reranker) &&
            reranker is not null)
        {
            AiTraceScope.RecordStepStarted(new AiStepReceipt(
                Name: "Judge",
                Kind: "Rerank",
                Provider: reranker.Id,
                Model: model,
                TokensIn: null,
                TokensOut: null,
                Latency: TimeSpan.Zero));

            var sw = Stopwatch.StartNew();
            var rerank = await reranker.Rerank(new RerankRequest
            {
                Query = reference,
                Documents = [candidate],
                Model = model
            }, ct).ConfigureAwait(false);
            sw.Stop();

            var score = rerank.Documents.FirstOrDefault()?.Score ?? 0.0;
            AiTraceScope.Record(new AiStepReceipt(
                Name: "Judge",
                Kind: "Rerank",
                Provider: reranker.Id,
                Model: rerank.Model ?? model,
                TokensIn: null,
                TokensOut: null,
                Latency: sw.Elapsed));

            var verdict = ToJudgeVerdict(score, $"Rerank score: {score:F3}", rerank.Model ?? model, passAbove, rejectBelow);
            return await TryEscalateUncertainJudgeAsync(
                verdict,
                reranker,
                candidate,
                reference,
                instruction,
                passAbove,
                rejectBelow,
                source,
                model,
                escalateUncertain,
                ct).ConfigureAwait(false);
        }

        var prompt = BuildJudgePrompt(candidate, reference, instruction);
        var dto = await Understand<JudgeScoreDto>(
            prompt,
            instruction: "Evaluate the candidate objectively and return JSON with score (0.0 to 1.0) and why.",
            options: new ChatOptions
            {
                Source = source,
                Model = model,
                Temperature = 0.0
            },
            ct: ct).ConfigureAwait(false);

        return ToJudgeVerdict(dto.Score, dto.Why, model, passAbove, rejectBelow);
    }

    // ========================================================================
    // Chat
    // ========================================================================

    /// <summary>
    /// Chat with AI using a simple message.
    /// </summary>
    public static async Task<string> Chat(string message, CancellationToken ct = default)
    {
        var response = await ExecutePromptAsync(BuildChatRequest(message, null), "Chat", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Chat with AI using detailed options.
    /// </summary>
    public static async Task<string> Chat(string message, ChatOptions options, CancellationToken ct = default)
    {
        var response = await ExecutePromptAsync(BuildChatRequest(message, options), "Chat", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Chat with AI attaching one or more files/images/documents.
    /// </summary>
    public static async Task<string> Chat(
        string message,
        IReadOnlyList<AiAttachment> attachments,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        var mergedAttachments = AiAttachmentNormalizer.Merge(options?.Attachments, attachments);
        var chatOptions = (options ?? new ChatOptions()) with
        {
            Attachments = mergedAttachments
        };

        var response = await ExecutePromptAsync(BuildChatRequest(message, chatOptions), "Chat", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Chat with AI and return a rich result with metadata.
    /// </summary>
    public static async Task<ChatResult> ChatResult(string message, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var response = await ExecutePromptAsync(BuildChatRequest(message, null), "Chat", ct).ConfigureAwait(false);
        sw.Stop();

        return new ChatResult
        {
            Text = response.Text,
            Model = response.Model,
            TokensIn = response.TokensIn,
            TokensOut = response.TokensOut,
            TokensUsed = (response.TokensIn ?? 0) + (response.TokensOut ?? 0),
            Latency = sw.Elapsed,
            AdapterId = response.AdapterId,
            FinishReason = response.FinishReason,
            ToolCalls = response.ToolCalls
        };
    }

    /// <summary>
    /// Chat with AI using detailed options and return a rich result with metadata.
    /// </summary>
    public static async Task<ChatResult> ChatResult(string message, ChatOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var response = await ExecutePromptAsync(BuildChatRequest(message, options), "Chat", ct).ConfigureAwait(false);
        sw.Stop();

        return new ChatResult
        {
            Text = response.Text,
            Model = response.Model,
            TokensIn = response.TokensIn,
            TokensOut = response.TokensOut,
            TokensUsed = (response.TokensIn ?? 0) + (response.TokensOut ?? 0),
            Latency = sw.Elapsed,
            AdapterId = response.AdapterId,
            FinishReason = response.FinishReason,
            ToolCalls = response.ToolCalls
        };
    }

    // ========================================================================
    // Chat with Prompt
    // ========================================================================

    /// <summary>
    /// Chat with AI using a Prompt and variables for resolution.
    /// </summary>
    public static async Task<string> Chat(
        Prompt.Prompt prompt, object? variables = null, CancellationToken ct = default)
    {
        var message = prompt.Resolve(variables);
        var options = BuildOptionsFromPrompt(prompt);
        var response = await ExecutePromptAsync(BuildChatRequest(message, options), "Chat", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Chat with AI using a Prompt and return a typed, parsed response.
    /// JSON schema constraint is sent to the model from Prompt.OutputFormat.
    /// </summary>
    public static async Task<T> Chat<T>(
        Prompt.Prompt prompt, object? variables = null, CancellationToken ct = default)
    {
        var message = prompt.Resolve(variables);
        var options = BuildOptionsFromPrompt(prompt);

        if (prompt.OutputFormat?.JsonSchema is not null)
        {
            options = options with
            {
                ResponseFormat = "json_object",
                ResponseSchema = AiShape<T>.Schema,
                ResponseSchemaName = AiShape<T>.SchemaName
            };
        }

        var response = await ExecutePromptAsync(BuildChatRequest(message, options), "Chat", ct).ConfigureAwait(false);
        var cleaned = AiShape.StripCodeFences(response.Text);
        return JsonSerializer.Deserialize<T>(cleaned, KoanJson.WireOptions)
            ?? throw new InvalidOperationException($"Failed to parse AI response as {typeof(T).Name}");
    }

    /// <summary>
    /// Chat with AI using a Prompt and return a typed, parsed response.
    /// Convenience overload: uses the prompt's raw text as the message.
    /// </summary>
    public static async Task<T> Chat<T>(string message, CancellationToken ct = default)
    {
        var options = new ChatOptions
        {
            ResponseFormat = "json_object",
            ResponseSchema = AiShape<T>.Schema,
            ResponseSchemaName = AiShape<T>.SchemaName
        };
        var response = await ExecutePromptAsync(BuildChatRequest(message, options), "Chat", ct).ConfigureAwait(false);
        var cleaned = AiShape.StripCodeFences(response.Text);
        return JsonSerializer.Deserialize<T>(cleaned, KoanJson.WireOptions)
            ?? throw new InvalidOperationException($"Failed to parse AI response as {typeof(T).Name}");
    }

    private static ChatOptions BuildOptionsFromPrompt(Prompt.Prompt prompt)
    {
        return new ChatOptions
        {
            SystemPrompt = prompt.System
        };
    }

    // ========================================================================
    // Stream
    // ========================================================================

    /// <summary>
    /// Stream chat responses from AI token-by-token.
    /// </summary>
    public static async IAsyncEnumerable<string> Stream(
        string message,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in Resolve().Stream(BuildChatRequest(message, null), ct))
        {
            if (!string.IsNullOrEmpty(chunk.DeltaText))
                yield return chunk.DeltaText;
        }
    }

    /// <summary>
    /// Stream chat responses from AI with detailed options.
    /// </summary>
    public static async IAsyncEnumerable<string> Stream(
        string message,
        ChatOptions options,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in Resolve().Stream(BuildChatRequest(message, options), ct))
        {
            if (!string.IsNullOrEmpty(chunk.DeltaText))
                yield return chunk.DeltaText;
        }
    }

    // ========================================================================
    // Embed
    // ========================================================================

    /// <summary>
    /// Generate an embedding vector for text.
    /// </summary>
    public static async Task<float[]> Embed(string text, CancellationToken ct = default)
    {
        var response = await ExecuteEmbedAsync(new AiEmbeddingsRequest
        {
            Input = new() { text }
        }, ct).ConfigureAwait(false);
        return response.Vectors.FirstOrDefault() ?? [];
    }

    /// <summary>
    /// Generate an embedding vector for text with options.
    /// </summary>
    public static async Task<float[]> Embed(string text, EmbedOptions options, CancellationToken ct = default)
    {
        using var _source = options.Source is not null ? Scope(embed: options.Source) : null;
        var response = await ExecuteEmbedAsync(new AiEmbeddingsRequest
        {
            Input = new() { text },
            Model = options.Model,
            OverrideUrl = options.OverrideUrl,
            OverrideProvider = options.OverrideProvider,
        }, ct).ConfigureAwait(false);
        return response.Vectors.FirstOrDefault() ?? [];
    }

    /// <summary>
    /// Generate embeddings for multiple texts in a single batch.
    /// </summary>
    public static async Task<float[][]> EmbedBatch(string[] texts, CancellationToken ct = default)
    {
        if (texts is null || texts.Length == 0)
            throw new ArgumentException("At least one text must be provided", nameof(texts));

        var response = await ExecuteEmbedAsync(new AiEmbeddingsRequest
        {
            Input = texts.ToList()
        }, ct).ConfigureAwait(false);

        return response.Vectors.ToArray();
    }

    /// <summary>
    /// Generate an embedding and return a rich result with metadata.
    /// </summary>
    public static async Task<EmbedResult> EmbedResult(string text, CancellationToken ct = default)
    {
        var response = await ExecuteEmbedAsync(new AiEmbeddingsRequest
        {
            Input = new() { text }
        }, ct).ConfigureAwait(false);

        var vector = response.Vectors.FirstOrDefault() ?? [];
        return new EmbedResult
        {
            Vector = vector,
            Model = response.Model,
            Dimension = vector.Length
        };
    }

    /// <summary>
    /// Low-level embed access for pipeline/internal use.
    /// </summary>
    public static Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest req, CancellationToken ct = default)
        => ExecuteEmbedAsync(req, ct);

    // ========================================================================
    // OCR
    // ========================================================================

    /// <summary>
    /// Extract text from an image using OCR (delegates through Chat with vision model).
    /// </summary>
    public static async Task<string> Ocr(byte[] image, CancellationToken ct = default)
    {
        return await Ocr(image, new OcrOptions(), ct);
    }

    /// <summary>
    /// Extract text from an image using OCR with options.
    /// </summary>
    public static async Task<string> Ocr(byte[] image, OcrOptions options, CancellationToken ct = default)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Image data is required", nameof(image));

        var prompt = GetOcrPrompt(options.Format);
        var chatOptions = new ChatOptions
        {
            Image = image,
            ImageMimeType = options.MimeType,
            Model = options.Model,
            Source = options.Source
        };

        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Ocr", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Extract text from an image and return a rich result.
    /// </summary>
    public static async Task<OcrResult> OcrResult(byte[] image, CancellationToken ct = default)
    {
        var text = await Ocr(image, ct);
        return new OcrResult { Text = text };
    }

    /// <summary>
    /// Extract text from an image with options and return a rich result.
    /// </summary>
    public static async Task<OcrResult> OcrResult(byte[] image, OcrOptions options, CancellationToken ct = default)
    {
        var text = await Ocr(image, options, ct);
        return new OcrResult
        {
            Text = text,
            Format = options.Format,
            Model = options.Model
        };
    }

    // ========================================================================
    // Imagine (text -> image) — Protocol verb via IImagineAdapter
    // ========================================================================

    /// <summary>
    /// Generate an image from a text prompt.
    /// </summary>
    public static async Task<byte[]> Imagine(string prompt, CancellationToken ct = default)
    {
        var artifact = await ImagineArtifact(prompt, null, ct).ConfigureAwait(false);
        return artifact.Data;
    }

    /// <summary>
    /// Generate an image from a text prompt with options.
    /// </summary>
    public static async Task<byte[]> Imagine(string prompt, ImagineOptions options, CancellationToken ct = default)
    {
        var artifact = await ImagineArtifact(prompt, options, ct).ConfigureAwait(false);
        return artifact.Data;
    }

    /// <summary>
    /// Generate an image from a text prompt and return a uniform <see cref="AiMediaArtifact"/>.
    /// </summary>
    public static async Task<AiMediaArtifact> ImagineArtifact(
        string prompt,
        ImagineOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt is required", nameof(prompt));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IImagineAdapter>(AiCapability.Imagine, options?.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Imagine", "Imagine", adapter.Id, options?.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Imagine(new ImagineRequest
        {
            Prompt = prompt,
            Model = options?.Model,
            Negative = options?.Negative,
            Width = options?.Width,
            Height = options?.Height,
            Guidance = options?.Guidance,
            Steps = options?.Steps,
            Seed = options?.Seed,
            Reference = options?.Reference,
            ReferenceWeight = options?.ReferenceWeight,
            Format = options?.Format ?? ImageFormat.Png,
            VendorOptions = options?.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt(
            Name: "Imagine",
            Kind: "Imagine",
            Provider: adapter.Id,
            Model: response.Model ?? options?.Model,
            TokensIn: null,
            TokensOut: null,
            Latency: sw.Elapsed));

        var (contentType, ext) = MapImageFormat(response.Format);
        return new AiMediaArtifact(
            response.Image,
            contentType,
            $"image.{ext}",
            response.Model ?? options?.Model,
            response.RevisedPrompt,
            response.Seed);
    }

    /// <summary>
    /// Generate an image and return a rich result with metadata.
    /// </summary>
    public static async Task<ImagineResult> ImagineResult(string prompt, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IImagineAdapter>(AiCapability.Imagine);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Imagine", "Imagine", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Imagine(new ImagineRequest { Prompt = prompt }, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt("Imagine", "Imagine", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new ImagineResult
        {
            Image = response.Image,
            Format = response.Format,
            Model = response.Model,
            Seed = response.Seed,
            Width = response.Width,
            Height = response.Height,
            RevisedPrompt = response.RevisedPrompt,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Generate an image with options and return a rich result with metadata.
    /// </summary>
    public static async Task<ImagineResult> ImagineResult(string prompt, ImagineOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IImagineAdapter>(AiCapability.Imagine, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Imagine", "Imagine", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Imagine(new ImagineRequest
        {
            Prompt = prompt,
            Model = options.Model,
            Negative = options.Negative,
            Width = options.Width,
            Height = options.Height,
            Guidance = options.Guidance,
            Steps = options.Steps,
            Seed = options.Seed,
            Reference = options.Reference,
            ReferenceWeight = options.ReferenceWeight,
            Format = options.Format ?? ImageFormat.Png,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt("Imagine", "Imagine", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new ImagineResult
        {
            Image = response.Image,
            Format = response.Format,
            Model = response.Model,
            Seed = response.Seed,
            Width = response.Width,
            Height = response.Height,
            RevisedPrompt = response.RevisedPrompt,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Transcribe (audio -> text) — Protocol verb via ITranscribeAdapter
    // ========================================================================

    /// <summary>
    /// Transcribe audio to text.
    /// </summary>
    public static async Task<string> Transcribe(byte[] audio, CancellationToken ct = default)
    {
        if (audio is null || audio.Length == 0)
            throw new ArgumentException("Audio data is required", nameof(audio));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ITranscribeAdapter>(AiCapability.Transcribe);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Transcribe(new TranscribeRequest { Audio = audio }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, response.Model, null, null, sw.Elapsed));
        return response.Text;
    }

    /// <summary>
    /// Transcribe audio to text with options.
    /// </summary>
    public static async Task<string> Transcribe(byte[] audio, TranscribeOptions options, CancellationToken ct = default)
    {
        if (audio is null || audio.Length == 0)
            throw new ArgumentException("Audio data is required", nameof(audio));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ITranscribeAdapter>(AiCapability.Transcribe, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Transcribe(new TranscribeRequest
        {
            Audio = audio,
            Model = options.Model,
            Language = options.Language,
            Format = options.Format ?? TranscriptFormat.PlainText,
            Diarize = options.Diarize,
            Timestamps = options.Timestamps,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));
        return response.Text;
    }

    /// <summary>
    /// Transcribe audio and return a rich result with segments and metadata.
    /// </summary>
    public static async Task<TranscribeResult> TranscribeResult(byte[] audio, CancellationToken ct = default)
    {
        if (audio is null || audio.Length == 0)
            throw new ArgumentException("Audio data is required", nameof(audio));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ITranscribeAdapter>(AiCapability.Transcribe);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Transcribe(new TranscribeRequest { Audio = audio }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new TranscribeResult
        {
            Text = response.Text,
            Language = response.Language,
            Duration = response.Duration,
            Model = response.Model,
            Segments = response.Segments,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Transcribe audio with options and return a rich result with segments and metadata.
    /// </summary>
    public static async Task<TranscribeResult> TranscribeResult(byte[] audio, TranscribeOptions options, CancellationToken ct = default)
    {
        if (audio is null || audio.Length == 0)
            throw new ArgumentException("Audio data is required", nameof(audio));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ITranscribeAdapter>(AiCapability.Transcribe, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Transcribe(new TranscribeRequest
        {
            Audio = audio,
            Model = options.Model,
            Language = options.Language,
            Format = options.Format ?? TranscriptFormat.PlainText,
            Diarize = options.Diarize,
            Timestamps = options.Timestamps,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Transcribe", "Transcribe", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new TranscribeResult
        {
            Text = response.Text,
            Language = response.Language,
            Duration = response.Duration,
            Model = response.Model,
            Segments = response.Segments,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Stream transcription segments from audio.
    /// Returns null if the adapter does not support streaming transcription.
    /// </summary>
    public static IAsyncEnumerable<TranscribeSegment>? StreamTranscribe(
        System.IO.Stream audioStream,
        TranscribeOptions? options = null,
        CancellationToken ct = default)
    {
        var adapter = FindAdapter<ITranscribeAdapter>(AiCapability.Transcribe, options?.Source);
        return adapter.StreamTranscribe(audioStream, new TranscribeRequest
        {
            Audio = [],
            Model = options?.Model,
            Language = options?.Language,
            Format = options?.Format ?? TranscriptFormat.PlainText,
            Diarize = options?.Diarize,
            Timestamps = options?.Timestamps,
            VendorOptions = options?.VendorOptions
        }, ct);
    }

    // ========================================================================
    // Speak (text -> audio) — Protocol verb via ISpeakAdapter
    // ========================================================================

    /// <summary>
    /// Generate speech audio from text.
    /// </summary>
    public static async Task<byte[]> Speak(string text, CancellationToken ct = default)
    {
        var artifact = await SpeakArtifact(text, null, ct).ConfigureAwait(false);
        return artifact.Data;
    }

    /// <summary>
    /// Generate speech audio from text with options.
    /// </summary>
    public static async Task<byte[]> Speak(string text, SpeakOptions options, CancellationToken ct = default)
    {
        var artifact = await SpeakArtifact(text, options, ct).ConfigureAwait(false);
        return artifact.Data;
    }

    /// <summary>
    /// Generate speech audio from text and return a uniform <see cref="AiMediaArtifact"/>.
    /// </summary>
    public static async Task<AiMediaArtifact> SpeakArtifact(
        string text,
        SpeakOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ISpeakAdapter>(AiCapability.Speak, options?.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Speak", "Speak", adapter.Id, options?.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Speak(new SpeakRequest
        {
            Text = text,
            Model = options?.Model,
            Voice = options?.Voice,
            Speed = options?.Speed,
            Format = options?.Format ?? AudioFormat.Mp3,
            Language = options?.Language,
            Style = options?.Style,
            VendorOptions = options?.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt(
            Name: "Speak",
            Kind: "Speak",
            Provider: adapter.Id,
            Model: response.Model ?? options?.Model,
            TokensIn: null,
            TokensOut: null,
            Latency: sw.Elapsed));

        var (contentType, ext) = MapAudioFormat(response.Format);
        return new AiMediaArtifact(
            response.Audio,
            contentType,
            $"speech.{ext}",
            response.Model ?? options?.Model);
    }

    /// <summary>
    /// Generate speech audio and return a rich result with metadata.
    /// </summary>
    public static async Task<SpeakResult> SpeakResult(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ISpeakAdapter>(AiCapability.Speak);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Speak", "Speak", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Speak(new SpeakRequest { Text = text }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Speak", "Speak", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new SpeakResult
        {
            Audio = response.Audio,
            Format = response.Format,
            Model = response.Model,
            Voice = response.Voice,
            Duration = response.Duration,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Generate speech audio with options and return a rich result with metadata.
    /// </summary>
    public static async Task<SpeakResult> SpeakResult(string text, SpeakOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<ISpeakAdapter>(AiCapability.Speak, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Speak", "Speak", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Speak(new SpeakRequest
        {
            Text = text,
            Model = options.Model,
            Voice = options.Voice,
            Speed = options.Speed,
            Format = options.Format ?? AudioFormat.Mp3,
            Language = options.Language,
            Style = options.Style,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Speak", "Speak", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new SpeakResult
        {
            Audio = response.Audio,
            Format = response.Format,
            Model = response.Model,
            Voice = response.Voice,
            Duration = response.Duration,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Stream speech audio chunks as they are generated.
    /// Returns null if the adapter does not support streaming.
    /// </summary>
    public static IAsyncEnumerable<ReadOnlyMemory<byte>>? StreamSpeak(
        string text,
        SpeakOptions? options = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var adapter = FindAdapter<ISpeakAdapter>(AiCapability.Speak, options?.Source);
        return adapter.StreamSpeak(new SpeakRequest
        {
            Text = text,
            Model = options?.Model,
            Voice = options?.Voice,
            Speed = options?.Speed,
            Format = options?.Format ?? AudioFormat.Mp3,
            Language = options?.Language,
            Style = options?.Style,
            VendorOptions = options?.VendorOptions
        }, ct);
    }

    // ========================================================================
    // Describe (media -> text) — Task verb delegating via Chat with vision
    // ========================================================================

    /// <summary>
    /// Describe media content (image, video, audio) using AI vision.
    /// </summary>
    public static async Task<string> Describe(byte[] content, CancellationToken ct = default)
    {
        if (content is null || content.Length == 0)
            throw new ArgumentException("Content data is required", nameof(content));

        var response = await ExecutePromptAsync(
            BuildChatRequest("Describe this image in detail.", new ChatOptions { Image = content }),
            "Describe",
            ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Describe media content with options controlling detail, purpose, and modality.
    /// </summary>
    public static async Task<string> Describe(byte[] content, DescribeOptions options, CancellationToken ct = default)
    {
        if (content is null || content.Length == 0)
            throw new ArgumentException("Content data is required", nameof(content));

        var prompt = BuildDescribePrompt(options);
        var chatOptions = new ChatOptions
        {
            Image = content,
            Model = options.Model,
            Source = options.Source
        };

        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Describe", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Describe media content and return a rich result with metadata.
    /// </summary>
    public static async Task<DescribeResult> DescribeResult(byte[] content, CancellationToken ct = default)
    {
        if (content is null || content.Length == 0)
            throw new ArgumentException("Content data is required", nameof(content));

        var sw = Stopwatch.StartNew();
        var text = await Describe(content, ct);
        sw.Stop();

        return new DescribeResult
        {
            Text = text,
            Modality = Modality.Image,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Describe media content with options and return a rich result with metadata.
    /// </summary>
    public static async Task<DescribeResult> DescribeResult(byte[] content, DescribeOptions options, CancellationToken ct = default)
    {
        if (content is null || content.Length == 0)
            throw new ArgumentException("Content data is required", nameof(content));

        var sw = Stopwatch.StartNew();
        var text = await Describe(content, options, ct);
        sw.Stop();

        return new DescribeResult
        {
            Text = text,
            Model = options.Model,
            Modality = options.Modality ?? Modality.Image,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Classify (content -> label) — Task verb delegating via Chat with JSON mode
    // ========================================================================

    /// <summary>
    /// Classify content into one of the provided labels.
    /// </summary>
    public static async Task<string> Classify(string content, string[] labels, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));
        if (labels is null || labels.Length == 0)
            throw new ArgumentException("At least one label is required", nameof(labels));

        var prompt = BuildClassifyPrompt(content, labels, multiLabel: false);
        var result = await Understand<ClassifyResponse>(prompt, ct: ct).ConfigureAwait(false);
        return result.Label;
    }

    /// <summary>
    /// Classify content with options (multi-label, confidence scores, custom labels).
    /// </summary>
    public static async Task<string[]> Classify(string content, ClassifyOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));
        if (options.Labels is null || options.Labels.Length == 0)
            throw new ArgumentException("At least one label is required via ClassifyOptions.Labels");

        var prompt = BuildClassifyPrompt(content, options.Labels, options.MultiLabel ?? false);
        var chatOptions = new ChatOptions
        {
            ResponseFormat = "json_object",
            Model = options.Model,
            Source = options.Source
        };
        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Classify", ct).ConfigureAwait(false);
        var parsed = JsonSerializer.Deserialize<ClassifyMultiResponse>(AiShape.StripCodeFences(response.Text), KoanJson.WireOptions)
            ?? throw new InvalidOperationException("Failed to parse classification response");
        return parsed.Labels;
    }

    /// <summary>
    /// Classify content and return a rich typed result with confidence scores.
    /// </summary>
    public static async Task<ClassifyResult<string>> ClassifyResult(
        string content, ClassifyOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));
        if (options.Labels is null || options.Labels.Length == 0)
            throw new ArgumentException("At least one label is required via ClassifyOptions.Labels");

        var sw = Stopwatch.StartNew();
        var prompt = BuildClassifyPrompt(content, options.Labels, options.MultiLabel ?? false, withConfidence: true);
        var chatOptions = new ChatOptions
        {
            ResponseFormat = "json_object",
            Model = options.Model,
            Source = options.Source
        };
        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Classify", ct).ConfigureAwait(false);
        sw.Stop();

        var parsed = JsonSerializer.Deserialize<ClassifyDetailedResponse>(AiShape.StripCodeFences(response.Text), KoanJson.WireOptions)
            ?? throw new InvalidOperationException("Failed to parse classification response");

        return new ClassifyResult<string>
        {
            Label = parsed.Label,
            Confidence = parsed.Confidence,
            AllScores = parsed.Scores,
            Model = options.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Extract (content -> typed object) — Task verb delegating via Understand
    // ========================================================================

    /// <summary>
    /// Extract a typed object from text content using AI.
    /// The generic type parameter defines the extraction schema.
    /// </summary>
    public static Task<T> Extract<T>(string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        return Understand<T>(content, instruction: $"Extract structured data matching {typeof(T).Name}.", ct: ct);
    }

    /// <summary>
    /// Extract a typed object from text content with options.
    /// </summary>
    public static Task<T> Extract<T>(string content, ExtractOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var systemPrompt = options.Strict == true
            ? "You are a strict data extraction agent. All fields must be populated accurately."
            : "You are a data extraction agent. Populate as many fields as possible from the content.";

        var chatOptions = new ChatOptions
        {
            SystemPrompt = systemPrompt,
            Model = options.Model,
            Source = options.Source
        };

        return Understand<T>(content, instruction: options.Prompt, options: chatOptions, ct: ct);
    }

    /// <summary>
    /// Extract a typed object and return a rich result with confidence metadata.
    /// </summary>
    public static async Task<ExtractResult<T>> ExtractResult<T>(
        string content, ExtractOptions? options = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var sw = Stopwatch.StartNew();
        var value = options is not null
            ? await Extract<T>(content, options, ct)
            : await Extract<T>(content, ct);
        sw.Stop();

        return new ExtractResult<T>
        {
            Value = value,
            Model = options?.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Rerank (query + docs -> scored docs) — Protocol verb via IRerankAdapter
    // ========================================================================

    /// <summary>
    /// Rerank documents by relevance to a query.
    /// </summary>
    public static async Task<RankedDocument[]> Rerank(
        string query, IReadOnlyList<string> documents, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query is required", nameof(query));
        if (documents is null || documents.Count == 0)
            throw new ArgumentException("At least one document is required", nameof(documents));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRerankAdapter>(AiCapability.Rerank);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Rerank", "Rerank", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Rerank(new RerankRequest
        {
            Query = query,
            Documents = documents
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Rerank", "Rerank", adapter.Id, response.Model, null, null, sw.Elapsed));
        return response.Documents.ToArray();
    }

    /// <summary>
    /// Rerank documents by relevance with options (top-N, threshold).
    /// </summary>
    public static async Task<RankedDocument[]> Rerank(
        string query, IReadOnlyList<string> documents, RerankOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query is required", nameof(query));
        if (documents is null || documents.Count == 0)
            throw new ArgumentException("At least one document is required", nameof(documents));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRerankAdapter>(AiCapability.Rerank, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Rerank", "Rerank", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Rerank(new RerankRequest
        {
            Query = query,
            Documents = documents,
            Model = options.Model,
            TopN = options.TopN,
            Threshold = options.Threshold,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Rerank", "Rerank", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));
        return response.Documents.ToArray();
    }

    /// <summary>
    /// Rerank documents and return a rich result with metadata.
    /// </summary>
    public static async Task<RerankResult> RerankResult(
        string query, IReadOnlyList<string> documents, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query is required", nameof(query));
        if (documents is null || documents.Count == 0)
            throw new ArgumentException("At least one document is required", nameof(documents));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRerankAdapter>(AiCapability.Rerank);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Rerank", "Rerank", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Rerank(new RerankRequest
        {
            Query = query,
            Documents = documents
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Rerank", "Rerank", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new RerankResult
        {
            Documents = response.Documents,
            Model = response.Model,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Rerank documents with options and return a rich result with metadata.
    /// </summary>
    public static async Task<RerankResult> RerankResult(
        string query, IReadOnlyList<string> documents, RerankOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query is required", nameof(query));
        if (documents is null || documents.Count == 0)
            throw new ArgumentException("At least one document is required", nameof(documents));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRerankAdapter>(AiCapability.Rerank, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Rerank", "Rerank", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Rerank(new RerankRequest
        {
            Query = query,
            Documents = documents,
            Model = options.Model,
            TopN = options.TopN,
            Threshold = options.Threshold,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Rerank", "Rerank", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new RerankResult
        {
            Documents = response.Documents,
            Model = response.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Translate (text -> translated text) — Task verb delegating via Chat
    // ========================================================================

    /// <summary>
    /// Translate text to a target language.
    /// </summary>
    public static async Task<string> Translate(string text, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));
        if (string.IsNullOrWhiteSpace(targetLanguage))
            throw new ArgumentException("Target language is required", nameof(targetLanguage));

        var prompt = $"Translate the following text to {targetLanguage}. " +
                     "Return only the translated text, nothing else.\n\n" + text;
        var response = await ExecutePromptAsync(BuildChatRequest(prompt, null), "Translate", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Translate text with options (tone, source language hint).
    /// </summary>
    public static async Task<string> Translate(string text, TranslateOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var prompt = BuildTranslatePrompt(text, options);
        var chatOptions = new ChatOptions
        {
            Model = options.Model,
            Source = options.Source
        };

        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Translate", ct).ConfigureAwait(false);
        return response.Text;
    }

    /// <summary>
    /// Translate text with options and return a rich result with metadata.
    /// </summary>
    public static async Task<TranslateResult> TranslateResult(
        string text, TranslateOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text is required", nameof(text));

        var sw = Stopwatch.StartNew();
        var translated = await Translate(text, options, ct);
        sw.Stop();

        return new TranslateResult
        {
            Text = translated,
            Target = options.Target,
            Model = options.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Moderate (content -> verdict) — Task verb delegating via Chat with JSON mode
    // ========================================================================

    /// <summary>
    /// Moderate content and return a simple verdict.
    /// </summary>
    public static async Task<ModerationVerdict> Moderate(string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var prompt = BuildModeratePrompt(content, policy: null, threshold: null);
        var result = await Understand<ModerationVerdictInternal>(prompt, ct: ct).ConfigureAwait(false);
        return new ModerationVerdict
        {
            Allowed = result.Allowed,
            Flags = result.Flags ?? []
        };
    }

    /// <summary>
    /// Moderate content with options (custom policy, threshold).
    /// </summary>
    public static async Task<ModerationVerdict> Moderate(string content, ModerateOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var prompt = BuildModeratePrompt(content, options.Policy, options.Threshold);
        var chatOptions = new ChatOptions
        {
            ResponseFormat = "json_object",
            Model = options.Model,
            Source = options.Source
        };
        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Moderate", ct).ConfigureAwait(false);
        var result = JsonSerializer.Deserialize<ModerationVerdictInternal>(AiShape.StripCodeFences(response.Text), KoanJson.WireOptions)
            ?? throw new InvalidOperationException("Failed to parse moderation response");

        return new ModerationVerdict
        {
            Allowed = result.Allowed,
            Flags = result.Flags ?? []
        };
    }

    /// <summary>
    /// Moderate content and return a rich result with category scores.
    /// </summary>
    public static async Task<ModerateResult> ModerateResult(string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var sw = Stopwatch.StartNew();
        var prompt = BuildModeratePrompt(content, policy: null, threshold: null, detailed: true);
        var result = await Understand<ModerateDetailedResponse>(prompt, ct: ct).ConfigureAwait(false);
        sw.Stop();

        return new ModerateResult
        {
            Allowed = result.Allowed,
            Flags = result.Flags,
            CategoryScores = result.CategoryScores,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Moderate content with options and return a rich result with category scores.
    /// </summary>
    public static async Task<ModerateResult> ModerateResult(string content, ModerateOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("Content is required", nameof(content));

        var sw = Stopwatch.StartNew();
        var prompt = BuildModeratePrompt(content, options.Policy, options.Threshold, detailed: true);
        var chatOptions = new ChatOptions
        {
            ResponseFormat = "json_object",
            Model = options.Model,
            Source = options.Source
        };
        var response = await ExecutePromptAsync(BuildChatRequest(prompt, chatOptions), "Moderate", ct).ConfigureAwait(false);
        sw.Stop();

        var result = JsonSerializer.Deserialize<ModerateDetailedResponse>(AiShape.StripCodeFences(response.Text), KoanJson.WireOptions)
            ?? throw new InvalidOperationException("Failed to parse moderation response");

        return new ModerateResult
        {
            Allowed = result.Allowed,
            Flags = result.Flags,
            CategoryScores = result.CategoryScores,
            Model = options.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Edit (image + instruction -> image) — Protocol verb via IEditAdapter
    // ========================================================================

    /// <summary>
    /// Edit an image based on a text instruction.
    /// </summary>
    public static async Task<byte[]> Edit(byte[] image, string instruction, CancellationToken ct = default)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Image data is required", nameof(image));
        if (string.IsNullOrWhiteSpace(instruction))
            throw new ArgumentException("Instruction is required", nameof(instruction));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IEditAdapter>(AiCapability.Edit);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Edit", "Edit", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Edit(new EditRequest
        {
            Image = image,
            Instruction = instruction
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Edit", "Edit", adapter.Id, response.Model, null, null, sw.Elapsed));
        return response.Image;
    }

    /// <summary>
    /// Edit an image with options (mask, strength, format).
    /// </summary>
    public static async Task<byte[]> Edit(byte[] image, string instruction, EditOptions options, CancellationToken ct = default)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Image data is required", nameof(image));
        if (string.IsNullOrWhiteSpace(instruction))
            throw new ArgumentException("Instruction is required", nameof(instruction));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IEditAdapter>(AiCapability.Edit, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Edit", "Edit", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Edit(new EditRequest
        {
            Image = image,
            Instruction = instruction,
            Model = options.Model,
            Mask = options.Mask,
            Strength = options.Strength,
            Format = options.Format ?? ImageFormat.Png,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Edit", "Edit", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));
        return response.Image;
    }

    /// <summary>
    /// Edit an image and return a rich result with metadata.
    /// </summary>
    public static async Task<EditResult> EditResult(byte[] image, string instruction, CancellationToken ct = default)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Image data is required", nameof(image));
        if (string.IsNullOrWhiteSpace(instruction))
            throw new ArgumentException("Instruction is required", nameof(instruction));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IEditAdapter>(AiCapability.Edit);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Edit", "Edit", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Edit(new EditRequest
        {
            Image = image,
            Instruction = instruction
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Edit", "Edit", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new EditResult
        {
            Image = response.Image,
            Format = response.Format,
            Model = response.Model,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Edit an image with options and return a rich result with metadata.
    /// </summary>
    public static async Task<EditResult> EditResult(byte[] image, string instruction, EditOptions options, CancellationToken ct = default)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Image data is required", nameof(image));
        if (string.IsNullOrWhiteSpace(instruction))
            throw new ArgumentException("Instruction is required", nameof(instruction));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IEditAdapter>(AiCapability.Edit, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Edit", "Edit", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Edit(new EditRequest
        {
            Image = image,
            Instruction = instruction,
            Model = options.Model,
            Mask = options.Mask,
            Strength = options.Strength,
            Format = options.Format ?? ImageFormat.Png,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Edit", "Edit", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new EditResult
        {
            Image = response.Image,
            Format = response.Format,
            Model = response.Model,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Render (text -> video) — Protocol verb via IRenderAdapter [Experimental]
    // ========================================================================

    /// <summary>
    /// Generate a video from a text prompt. Experimental.
    /// </summary>
    public static async Task<byte[]> Render(string prompt, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt is required", nameof(prompt));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRenderAdapter>(AiCapability.Render);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Render", "Render", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Render(new RenderRequest { Prompt = prompt }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Render", "Render", adapter.Id, response.Model, null, null, sw.Elapsed));
        return response.Video;
    }

    /// <summary>
    /// Generate a video from a text prompt with options. Experimental.
    /// </summary>
    public static async Task<byte[]> Render(string prompt, RenderOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt is required", nameof(prompt));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRenderAdapter>(AiCapability.Render, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Render", "Render", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Render(new RenderRequest
        {
            Prompt = prompt,
            Model = options.Model,
            Duration = options.Duration,
            Width = options.Width,
            Height = options.Height,
            Fps = options.Fps,
            Reference = options.Reference,
            WithAudio = options.WithAudio,
            Seed = options.Seed,
            Format = options.Format ?? VideoFormat.Mp4,
            Timeout = options.Timeout,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Render", "Render", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));
        return response.Video;
    }

    /// <summary>
    /// Generate a video and return a rich result with metadata. Experimental.
    /// </summary>
    public static async Task<RenderResult> RenderResult(string prompt, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt is required", nameof(prompt));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRenderAdapter>(AiCapability.Render);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Render", "Render", adapter.Id, null, null, null, TimeSpan.Zero));
        var response = await adapter.Render(new RenderRequest { Prompt = prompt }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Render", "Render", adapter.Id, response.Model, null, null, sw.Elapsed));

        return new RenderResult
        {
            Video = response.Video,
            Format = response.Format,
            Model = response.Model,
            Duration = response.Duration,
            Width = response.Width,
            Height = response.Height,
            Fps = response.Fps,
            Seed = response.Seed,
            Latency = sw.Elapsed
        };
    }

    /// <summary>
    /// Generate a video with options and return a rich result with metadata. Experimental.
    /// </summary>
    public static async Task<RenderResult> RenderResult(string prompt, RenderOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt is required", nameof(prompt));

        var sw = Stopwatch.StartNew();
        var adapter = FindAdapter<IRenderAdapter>(AiCapability.Render, options.Source);
        AiTraceScope.RecordStepStarted(new AiStepReceipt("Render", "Render", adapter.Id, options.Model, null, null, TimeSpan.Zero));
        var response = await adapter.Render(new RenderRequest
        {
            Prompt = prompt,
            Model = options.Model,
            Duration = options.Duration,
            Width = options.Width,
            Height = options.Height,
            Fps = options.Fps,
            Reference = options.Reference,
            WithAudio = options.WithAudio,
            Seed = options.Seed,
            Format = options.Format ?? VideoFormat.Mp4,
            Timeout = options.Timeout,
            VendorOptions = options.VendorOptions
        }, ct).ConfigureAwait(false);
        sw.Stop();
        AiTraceScope.Record(new AiStepReceipt("Render", "Render", adapter.Id, response.Model ?? options.Model, null, null, sw.Elapsed));

        return new RenderResult
        {
            Video = response.Video,
            Format = response.Format,
            Model = response.Model,
            Duration = response.Duration,
            Width = response.Width,
            Height = response.Height,
            Fps = response.Fps,
            Seed = response.Seed,
            Latency = sw.Elapsed
        };
    }

    // ========================================================================
    // Scope (per-category routing)
    // ========================================================================

    /// <summary>
    /// Create a scoped routing context directing all AI categories to <paramref name="sourceId"/>
    /// within the current async flow.
    /// </summary>
    public static AiCategoryScope Scope(string sourceId)
        => Scope(all: sourceId);

    /// <summary>
    /// Create a scoped routing context with per-category overrides.
    /// Categories: "all" applies to all categories; named parameters target specific categories.
    /// </summary>
    public static AiCategoryScope Scope(
        string? all = null,
        string? chat = null,
        string? embed = null,
        string? ocr = null,
        string? imagine = null,
        string? transcribe = null,
        string? speak = null,
        string? describe = null,
        string? classify = null,
        string? extract = null,
        string? rerank = null,
        string? translate = null,
        string? moderate = null,
        string? edit = null,
        string? render = null)
    {
        return new AiCategoryScope(
            all: all,
            chatSource: chat,
            embedSource: embed,
            ocrSource: ocr,
            imagineSource: imagine,
            transcribeSource: transcribe,
            speakSource: speak,
            describeSource: describe,
            classifySource: classify,
            extractSource: extract,
            rerankSource: rerank,
            translateSource: translate,
            moderateSource: moderate,
            editSource: edit,
            renderSource: render);
    }

    // ========================================================================
    // Conversation Builder
    // ========================================================================

    public static AiConversationBuilder Conversation()
        => new(Resolve());

    // ========================================================================
    // Discovery
    // ========================================================================

    public static bool IsAvailable
        => _override.Value is not null || TryResolveCurrent() is not null;

    public static IAiPipeline? TryResolve()
        => _override.Value ?? TryResolveCurrent();

    // ========================================================================
    // Internal — Pipeline, Tracing, & Chat
    // ========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static IAiPipeline Resolve()
    {
        if (_override.Value is IAiPipeline o) return o;
        return AppHost.GetRequiredService<IAiPipeline>(ClientOperation);
    }

    private static IAiPipeline? TryResolveCurrent()
    {
        var services = AppHost.Current;
        if (services is null) return null;

        try
        {
            return services.GetService(typeof(IAiPipeline)) as IAiPipeline;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static async Task<AiChatResponse> ExecutePromptAsync(
        AiChatRequest request,
        string stepName,
        CancellationToken ct)
    {
        AiTraceScope.RecordStepStarted(new AiStepReceipt(
            Name: stepName,
            Kind: stepName,
            Provider: request.Route?.Source,
            Model: request.Model,
            TokensIn: null,
            TokensOut: null,
            Latency: TimeSpan.Zero));

        var sw = Stopwatch.StartNew();
        var response = await Resolve().Prompt(request, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt(
            Name: stepName,
            Kind: stepName,
            Provider: response.AdapterId,
            Model: response.Model ?? request.Model,
            TokensIn: response.TokensIn,
            TokensOut: response.TokensOut,
            Latency: sw.Elapsed));

        return response;
    }

    private static async Task<AiEmbeddingsResponse> ExecuteEmbedAsync(
        AiEmbeddingsRequest request,
        CancellationToken ct)
    {
        AiTraceScope.RecordStepStarted(new AiStepReceipt(
            Name: "Embed",
            Kind: "Embed",
            Provider: null,
            Model: request.Model,
            TokensIn: null,
            TokensOut: null,
            Latency: TimeSpan.Zero,
            Note: $"count={request.Input.Count}"));

        var sw = Stopwatch.StartNew();
        var response = await Resolve().Embed(request, ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt(
            Name: "Embed",
            Kind: "Embed",
            Provider: null,
            Model: response.Model ?? request.Model,
            TokensIn: null,
            TokensOut: null,
            Latency: sw.Elapsed,
            Note: $"count={request.Input.Count}"));

        return response;
    }

    private static async Task<T> ExecuteUnderstandWithRepairAsync<T>(
        AiChatRequest initialRequest,
        CancellationToken ct)
    {
        var response = await ExecutePromptAsync(initialRequest, $"Understand<{typeof(T).Name}>", ct).ConfigureAwait(false);

        if (AiShape<T>.TryParse(response.Text, out var parsed, out var errors) && parsed is not null)
        {
            return parsed;
        }

        var repairMessages = new List<AiMessage>(initialRequest.Messages)
        {
            new("assistant", response.Text),
            new("user",
                $"Your previous response failed JSON/schema validation for {typeof(T).Name}:\n" +
                $"- {string.Join("\n- ", errors)}\n\n" +
                "Return ONLY valid JSON matching the schema.")
        };

        var repairRequest = initialRequest with { Messages = repairMessages };
        var retryResponse = await ExecutePromptAsync(repairRequest, $"Understand<{typeof(T).Name}>.Repair", ct).ConfigureAwait(false);

        if (AiShape<T>.TryParse(retryResponse.Text, out var retryParsed, out var retryErrors) && retryParsed is not null)
        {
            return retryParsed;
        }

        throw new InvalidOperationException(
            $"Failed to parse and validate AI response as {typeof(T).Name} after repair retry: {string.Join("; ", retryErrors)}");
    }

    private static string BuildUnderstandSystemPrompt<T>(string? instruction, string? existingSystemPrompt)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(existingSystemPrompt))
        {
            parts.Add(existingSystemPrompt.Trim());
        }

        if (!string.IsNullOrWhiteSpace(instruction))
        {
            parts.Add(instruction.Trim());
        }

        parts.Add($"Respond ONLY with valid JSON matching the {typeof(T).Name} schema.");
        return string.Join("\n\n", parts);
    }

    private static AiChatRequest BuildChatRequest(string message, ChatOptions? options)
    {
        var messages = new List<AiMessage>();

        if (options?.Messages is { Count: > 0 })
        {
            messages.AddRange(options.Messages);
        }
        else
        {
            messages.Add(new AiMessage("user", message));
        }

        if (!string.IsNullOrWhiteSpace(options?.SystemPrompt))
        {
            messages.Insert(0, new AiMessage("system", options.SystemPrompt));
        }

        var directAttachments = AiAttachmentNormalizer.Merge(
            options?.Image is { Length: > 0 } imageBytes
                ? [new AiAttachment(
                    imageBytes,
                    string.IsNullOrWhiteSpace(options.ImageMimeType) ? "image/jpeg" : options.ImageMimeType.Trim())]
                : null,
            options?.Attachments);

        if (directAttachments.Count > 0)
        {
            var idx = messages.FindLastIndex(static m => m.Role.Equals("user", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                var userMsg = messages[idx];
                var parts = userMsg.Parts is { Count: > 0 }
                    ? new List<AiMessagePart>(userMsg.Parts)
                    : !string.IsNullOrEmpty(userMsg.Content)
                        ? [new AiMessagePart { Type = "text", Text = userMsg.Content }]
                        : new List<AiMessagePart>();

                foreach (var attachment in directAttachments)
                {
                    if (parts.Any(p => ReferenceEquals(p.Data, attachment.Data)))
                    {
                        continue;
                    }

                    parts.Add(new AiMessagePart
                    {
                        Type = AiAttachmentNormalizer.MapPartType(attachment.MimeType),
                        Data = attachment.Data,
                        MimeType = attachment.MimeType,
                        FileName = attachment.FileName
                    });
                }

                messages[idx] = userMsg with { Parts = parts };
            }
        }

        AiPromptOptions? promptOpts = null;
        if (options is not null)
        {
            promptOpts = new AiPromptOptions
            {
                Temperature = options.Temperature,
                MaxOutputTokens = options.MaxTokens,
                TopP = options.TopP,
                Stop = options.Stop,
                Seed = options.Seed,
                Think = options.Think,
                Effort = options.Effort,
                ThinkingBudgetTokens = options.ThinkingBudgetTokens,
                ResponseFormat = options.ResponseFormat,
                ResponseSchema = options.ResponseSchema,
                ResponseSchemaName = options.ResponseSchemaName,
                VendorOptions = ToVendorElements(options.VendorOptions)
            };
        }

        var (scopeSource, _) = AiCategoryScope.ResolveMerged("Chat", options?.Source);
        var model = options?.Model;

        return new AiChatRequest
        {
            Messages = messages,
            Model = model,
            Options = promptOpts,
            Tools = options?.Tools is { Count: > 0 } ? options.Tools : null,
            Route = scopeSource is not null
                ? new AiRouteHints { Source = scopeSource }
                : null
        };
    }

    /// <summary>
    /// Converts <see cref="ChatOptions.VendorOptions"/> into the adapter wire form (<see cref="AiPromptOptions.VendorOptions"/>):
    /// a <see cref="JsonElement"/> is cloned, any other non-null value is serialized with the Koan wire options, and a null
    /// value is dropped (dogfood #9a).
    /// </summary>
    private static IDictionary<string, JsonElement>? ToVendorElements(IDictionary<string, object>? vendorOptions)
    {
        if (vendorOptions is not { Count: > 0 })
        {
            return null;
        }

        var elements = new Dictionary<string, JsonElement>(vendorOptions.Count, StringComparer.Ordinal);
        foreach (var pair in vendorOptions)
        {
            if (pair.Value is JsonElement element)
            {
                elements[pair.Key] = element.Clone();
            }
            else if (pair.Value is not null)
            {
                elements[pair.Key] = JsonSerializer.SerializeToElement(pair.Value, pair.Value.GetType(), KoanJson.WireOptions);
            }
        }

        return elements.Count == 0 ? null : elements;
    }

    private static string GetOcrPrompt(OcrFormat format) => format switch
    {
        OcrFormat.Markdown =>
            "Extract all text from this image. Format the output as Markdown, preserving headings, lists, and structure.",
        OcrFormat.Structured =>
            "Extract all text from this image. Return a JSON object with regions, each containing: text, confidence (0-1), and bounding_box (x, y, width, height).",
        _ =>
            "Extract all text from this image. Return only the extracted text, preserving the original formatting."
    };

    // ========================================================================
    // Internal — Adapter Resolution
    // ========================================================================

    private static TAdapter FindAdapter<TAdapter>(string capability, string? sourceOverride = null)
        where TAdapter : class, IAiAdapter
    {
        var adapters = AppHost.GetRequiredService<IAiAdapterRegistry>(AdapterSelectionOperation);
        var sources = AppHost.GetRequiredService<IAiSourceRegistry>(AdapterSelectionOperation);
        var endpointCatalog = AppHost.Current?.GetService(typeof(IAiEndpointCatalog)) as IAiEndpointCatalog;

        var (source, _) = AiCategoryScope.ResolveMerged(capability, sourceOverride);

        return ProtocolAdapterResolver.Resolve<TAdapter>(adapters, sources, capability, source, endpointCatalog);
    }

    private static bool TryFindAdapter<TAdapter>(string capability, string? sourceOverride, out TAdapter? adapter)
        where TAdapter : class, IAiAdapter
    {
        adapter = null;
        var services = AppHost.Current;
        if (services is null)
        {
            return false;
        }

        IAiAdapterRegistry? adapters;
        IAiSourceRegistry? sources;
        IAiEndpointCatalog? endpointCatalog;
        try
        {
            adapters = services.GetService(typeof(IAiAdapterRegistry)) as IAiAdapterRegistry;
            sources = services.GetService(typeof(IAiSourceRegistry)) as IAiSourceRegistry;
            endpointCatalog = services.GetService(typeof(IAiEndpointCatalog)) as IAiEndpointCatalog;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (adapters is null || sources is null)
        {
            return false;
        }

        var (source, _) = AiCategoryScope.ResolveMerged(capability, sourceOverride);
        if (string.IsNullOrWhiteSpace(source))
        {
            source = endpointCatalog?.GetSelectedSource(capability);
        }

        if (!string.IsNullOrWhiteSpace(source))
        {
            var sep = source.IndexOf("::", StringComparison.Ordinal);
            var name = (sep < 0 ? source : source[..sep]).Trim();
            var definition = sources.GetSource(name);
            if (definition is null || !definition.IsEnabled)
            {
                return false;
            }

            adapter = adapters.Get(definition.Provider) as TAdapter;
            if (adapter is not null &&
                (string.IsNullOrWhiteSpace(capability) || adapter.Capabilities.Count == 0 || adapter.HasCapability(capability)))
            {
                return true;
            }

            adapter = null;
            return false;
        }

        // Default "Ai" fallback applies only when that source is enabled and supports the requested capability.
        var defaultSourceId = endpointCatalog?.SelectedSourceId;
        if (!string.IsNullOrWhiteSpace(defaultSourceId))
        {
            var defaultDefinition = sources.GetSource(defaultSourceId.Trim());
            if (defaultDefinition is not null && defaultDefinition.IsEnabled)
            {
                var defaultAdapter = adapters.Get(defaultDefinition.Provider) as TAdapter;
                if (defaultAdapter is not null &&
                    (string.IsNullOrWhiteSpace(capability) || defaultAdapter.Capabilities.Count == 0 || defaultAdapter.HasCapability(capability)))
                {
                    adapter = defaultAdapter;
                    return true;
                }
            }
        }

        var allSources = sources.GetAllSources();
        var hasCandidate = adapters.All
            .OfType<TAdapter>()
            .Where(candidate => string.IsNullOrWhiteSpace(capability)
                || candidate.Capabilities.Count == 0
                || candidate.HasCapability(capability))
            .Any(candidate =>
            {
                var providerSources = allSources
                    .Where(s => string.Equals(s.Provider?.Trim(), candidate.Id?.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return providerSources.Length == 0 || providerSources.Any(s => s.IsEnabled);
            });

        if (!hasCandidate)
        {
            return false;
        }

        adapter = ProtocolAdapterResolver.Resolve<TAdapter>(adapters, sources, capability, null, endpointCatalog);
        return true;
    }

    // ========================================================================
    // Internal — Prompt Builders & Helpers
    // ========================================================================

    private static async Task<JudgeVerdict> TryEscalateUncertainJudgeAsync(
        JudgeVerdict system1Verdict,
        IAiAdapter system1Adapter,
        string candidate,
        string? reference,
        string? instruction,
        double passAbove,
        double rejectBelow,
        string? source,
        string? model,
        bool escalateUncertain,
        CancellationToken ct)
    {
        if (system1Verdict.Disposition != JudgeDisposition.Uncertain || !escalateUncertain)
        {
            return system1Verdict;
        }

        var hasPipelineOverride = _override.Value is not null;
        IAiAdapter? chatAdapter = null;
        var hasChatAdapter = false;
        try
        {
            hasChatAdapter = TryFindAdapter<IAiAdapter>(AiCapability.Chat, source, out chatAdapter);
        }
        catch (InvalidOperationException)
        {
            hasChatAdapter = false;
            chatAdapter = null;
        }

        if (!hasPipelineOverride && (!hasChatAdapter || ReferenceEquals(chatAdapter, system1Adapter)))
        {
            return system1Verdict;
        }

        AiTraceScope.RecordStepStarted(new AiStepReceipt(
            Name: "Judge",
            Kind: "JudgeEscalation",
            Provider: chatAdapter?.Id,
            Model: model,
            TokensIn: null,
            TokensOut: null,
            Latency: TimeSpan.Zero,
            Note: $"system1={system1Verdict.Confidence:F3}"));

        var sw = Stopwatch.StartNew();
        var prompt = BuildJudgePrompt(candidate, reference, instruction);
        var dto = await Understand<JudgeScoreDto>(
            prompt,
            instruction: "Evaluate the candidate objectively and return JSON with score (0.0 to 1.0) and why.",
            options: new ChatOptions
            {
                Source = source,
                Model = model,
                Temperature = 0.0
            },
            ct: ct).ConfigureAwait(false);
        sw.Stop();

        AiTraceScope.Record(new AiStepReceipt(
            Name: "Judge",
            Kind: "JudgeEscalation",
            Provider: chatAdapter?.Id,
            Model: model,
            TokensIn: null,
            TokensOut: null,
            Latency: sw.Elapsed,
            Note: $"system1={system1Verdict.Confidence:F3}"));

        return ToJudgeVerdict(dto.Score, dto.Why, model, passAbove, rejectBelow);
    }

    private static JudgeVerdict ToJudgeVerdict(
        double rawScore,
        string? why,
        string? model,
        double passAbove,
        double rejectBelow)
    {
        var score = Math.Clamp(rawScore, 0.0, 1.0);
        var disposition = score >= passAbove
            ? JudgeDisposition.Passed
            : score <= rejectBelow
                ? JudgeDisposition.Rejected
                : JudgeDisposition.Uncertain;

        return new JudgeVerdict(disposition, score, why, model);
    }

    private static string BuildJudgePrompt(string candidate, string? reference, string? instruction)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(instruction))
        {
            sb.AppendLine($"Evaluation criteria: {instruction.Trim()}");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(reference))
        {
            sb.AppendLine("Reference:");
            sb.AppendLine(reference);
            sb.AppendLine();
        }

        sb.AppendLine("Candidate:");
        sb.AppendLine(candidate);
        sb.AppendLine();
        sb.Append("Score the candidate between 0.0 (worst) and 1.0 (best) and briefly explain why.");
        return sb.ToString();
    }

    private static (string ContentType, string Extension) MapImageFormat(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => ("image/jpeg", "jpg"),
        ImageFormat.WebP => ("image/webp", "webp"),
        _ => ("image/png", "png")
    };

    private static (string ContentType, string Extension) MapAudioFormat(AudioFormat format) => format switch
    {
        AudioFormat.Wav => ("audio/wav", "wav"),
        AudioFormat.Ogg => ("audio/ogg", "ogg"),
        AudioFormat.Flac => ("audio/flac", "flac"),
        _ => ("audio/mpeg", "mp3")
    };

    private static string BuildDescribePrompt(DescribeOptions options)
    {
        var detail = options.Detail switch
        {
            DescribeDetail.Brief => "briefly",
            DescribeDetail.Detailed => "in extensive detail",
            _ => "in a clear and thorough manner"
        };

        var purpose = options.Purpose switch
        {
            DescribePurpose.AltText => "Write alt text suitable for screen readers.",
            DescribePurpose.Caption => "Write a concise caption.",
            DescribePurpose.ProductListing => "Describe for an e-commerce product listing.",
            DescribePurpose.SearchIndex => "Describe for search indexing. Include all visible text, objects, colors, and spatial relationships.",
            _ => "Describe this image."
        };

        var focus = options.Focus is not null ? $" Focus on: {options.Focus}." : "";
        var language = options.Language is not null ? $" Respond in {options.Language}." : "";

        return $"{purpose} Describe {detail}.{focus}{language}";
    }

    private static string BuildClassifyPrompt(string content, string[] labels, bool multiLabel, bool withConfidence = false)
    {
        var labelsJoined = string.Join(", ", labels.Select(l => $"\"{l}\""));

        if (withConfidence)
        {
            return multiLabel
                ? $"Classify the following content into one or more of these labels: [{labelsJoined}]. " +
                  "Return a JSON object with: \"label\" (best match), \"labels\" (array of matching labels), " +
                  "\"confidence\" (0.0-1.0 for best match), \"scores\" (object mapping each label to its score).\n\nContent:\n" + content
                : $"Classify the following content into exactly one of these labels: [{labelsJoined}]. " +
                  "Return a JSON object with: \"label\" (the chosen label), " +
                  "\"confidence\" (0.0-1.0), \"scores\" (object mapping each label to its score).\n\nContent:\n" + content;
        }

        return multiLabel
            ? $"Classify the following content into one or more of these labels: [{labelsJoined}]. " +
              "Return a JSON object with a \"labels\" array containing the matching labels.\n\nContent:\n" + content
            : $"Classify the following content into exactly one of these labels: [{labelsJoined}]. " +
              "Return a JSON object with a \"label\" field containing the chosen label.\n\nContent:\n" + content;
    }

    private static string BuildTranslatePrompt(string text, TranslateOptions options)
    {
        var tone = options.Tone switch
        {
            TranslateTone.Formal => " Use formal register.",
            TranslateTone.Casual => " Use casual/informal register.",
            TranslateTone.Technical => " Preserve technical terminology accurately.",
            _ => ""
        };

        var sourceLang = options.SourceLanguage is not null
            ? $" The source language is {options.SourceLanguage}."
            : "";

        return $"Translate the following text to {options.Target}.{sourceLang}{tone} " +
               "Return only the translated text, nothing else.\n\n" + text;
    }

    private static string BuildModeratePrompt(string content, string? policy, double? threshold, bool detailed = false)
    {
        var policyClause = policy is not null ? $" Apply moderation policy: \"{policy}\"." : "";
        var thresholdClause = threshold.HasValue
            ? $" Flag content with a severity score above {threshold.Value:F2}."
            : "";

        if (detailed)
        {
            return "You are a content moderation system. Analyze the following content for policy violations." +
                   policyClause + thresholdClause +
                   " Return a JSON object with: \"allowed\" (boolean), \"flags\" (array of violation categories), " +
                   "\"category_scores\" (object mapping categories like \"violence\", \"hate\", \"sexual\", " +
                   "\"self_harm\", \"dangerous\" to severity scores 0.0-1.0).\n\nContent:\n" + content;
        }

        return "You are a content moderation system. Analyze the following content for policy violations." +
               policyClause + thresholdClause +
               " Return a JSON object with: \"allowed\" (boolean), \"flags\" (array of violation categories like " +
               "\"violence\", \"hate\", \"sexual\", \"self_harm\", \"dangerous\").\n\nContent:\n" + content;
    }

    // ========================================================================
    // Internal — JSON Deserialization Models
    // ========================================================================

    private sealed record JudgeScoreDto
    {
        [Range(0.0, 1.0)]
        public double Score { get; init; }
        public string? Why { get; init; }
    }

    private sealed record ClassifyResponse
    {
        public string Label { get; init; } = "";
    }

    private sealed record ClassifyMultiResponse
    {
        public string[] Labels { get; init; } = [];
    }

    private sealed record ClassifyDetailedResponse
    {
        public string Label { get; init; } = "";
        public double? Confidence { get; init; }
        public IReadOnlyDictionary<string, double>? Scores { get; init; }
    }

    private sealed record ModerationVerdictInternal
    {
        public bool Allowed { get; init; }
        public IReadOnlyList<string>? Flags { get; init; }
    }

    private sealed record ModerateDetailedResponse
    {
        public bool Allowed { get; init; }
        public IReadOnlyList<string>? Flags { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("category_scores")]
        public IReadOnlyDictionary<string, double>? CategoryScores { get; init; }
    }

    private sealed class Reset : IDisposable
    {
        private readonly Action _onDispose;
        public Reset(Action onDispose) => _onDispose = onDispose;
        public void Dispose() => _onDispose();
    }
}
