using System;
using System.Collections.Generic;
using FastBertTokenizer;
using Koan.AI.Connector.Onnx.Infrastructure;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;

namespace Koan.AI.Connector.Onnx.Initialization;

/// <summary>
/// Builds and registers the in-process ONNX embedding adapter at startup. Reference = Intent with an opt-in:
/// the connector activates only when a model is configured (<c>Koan:Ai:Onnx:ModelPath</c>), because an
/// embedder with no model is meaningless. A configured-but-missing model/vocab fails loud — silent
/// no-embedding would be worse than a clear boot error.
/// </summary>
internal sealed class OnnxAdapterContributor : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(IServiceProvider services, CancellationToken cancellationToken)
    {
        var options = services.GetService<IOptions<OnnxOptions>>()?.Value ?? new OnnxOptions();
        var logger = services.GetService<ILogger<OnnxAdapterContributor>>() ?? NullLogger<OnnxAdapterContributor>.Instance;

        if (string.IsNullOrWhiteSpace(options.ModelPath))
        {
            KoanLog.BootInfo(logger, LogAction, "inactive",
                ("reason", "model-not-configured"));
            return ValueTask.FromResult<AiProviderActivation?>(null);
        }

        var adapter = services.GetRequiredService<OnnxEmbeddingAdapter>();
        var source = BuildSource(adapter);

        KoanLog.BootInfo(logger, LogAction, "ready",
            ("model", options.ModelName),
            ("dimension", adapter.Dimension),
            ("path", Resolve(options.ModelPath)));

        return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        });
    }

    internal static OnnxEmbeddingAdapter CreateAdapter(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<OnnxOptions>>().Value;
        var configuredModelPath = options.ModelPath
            ?? throw new InvalidOperationException("Koan:Ai:Onnx:ModelPath is required when the ONNX provider activates.");
        var modelPath = Resolve(configuredModelPath);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException(
                $"ONNX embedding model not found at '{modelPath}'. Set Koan:Ai:Onnx:ModelPath to a valid ONNX sentence-embedding model.",
                modelPath);

        var vocabPath = options.VocabPath is { Length: > 0 } v
            ? Resolve(v)
            : Path.Combine(Path.GetDirectoryName(modelPath) ?? ".", "vocab.txt");
        if (!File.Exists(vocabPath))
            throw new FileNotFoundException(
                $"ONNX WordPiece vocabulary not found at '{vocabPath}'. Set Koan:Ai:Onnx:VocabPath, or place vocab.txt beside the model.",
                vocabPath);

        var tokenizer = new BertTokenizer();
        using (var reader = File.OpenText(vocabPath))
            tokenizer.LoadVocabularyAsync(reader, convertInputToLowercase: options.LowercaseInput)
                .GetAwaiter().GetResult();

        var session = new InferenceSession(modelPath);
        InferenceSession? evaluatorSession = null;
        BertTokenizer? evaluatorTokenizer = null;

        if (!string.IsNullOrWhiteSpace(options.EvaluatorModelPath))
        {
            try
            {
                var evalModelPath = Resolve(options.EvaluatorModelPath);
                if (!File.Exists(evalModelPath))
                    throw new FileNotFoundException(
                        $"ONNX evaluator model not found at '{evalModelPath}'. Set Koan:Ai:Onnx:EvaluatorModelPath to a valid ONNX cross-encoder model.",
                        evalModelPath);

                if (options.EvaluatorVocabPath is { Length: > 0 } ev)
                {
                    var evalVocabPath = Resolve(ev);
                    if (!File.Exists(evalVocabPath))
                        throw new FileNotFoundException(
                            $"ONNX evaluator vocabulary not found at '{evalVocabPath}'. Set Koan:Ai:Onnx:EvaluatorVocabPath to a valid vocab.txt.",
                            evalVocabPath);

                    evaluatorTokenizer = new BertTokenizer();
                    using var evalReader = File.OpenText(evalVocabPath);
                    evaluatorTokenizer.LoadVocabularyAsync(evalReader, convertInputToLowercase: options.LowercaseInput)
                        .GetAwaiter().GetResult();
                }
                else
                {
                    var siblingVocab = Path.Combine(Path.GetDirectoryName(evalModelPath) ?? ".", "vocab.txt");
                    if (File.Exists(siblingVocab))
                    {
                        evaluatorTokenizer = new BertTokenizer();
                        using var evalReader = File.OpenText(siblingVocab);
                        evaluatorTokenizer.LoadVocabularyAsync(evalReader, convertInputToLowercase: options.LowercaseInput)
                            .GetAwaiter().GetResult();
                    }
                }

                evaluatorSession = new InferenceSession(evalModelPath);
            }
            catch
            {
                evaluatorSession?.Dispose();
                session.Dispose();
                throw;
            }
        }

        return new OnnxEmbeddingAdapter(options, session, tokenizer, evaluatorSession, evaluatorTokenizer);
    }

    /// <summary>
    /// Publishes the in-process adapter as an AI <i>source</i> so the high-level facade
    /// (<c>Koan.AI.Ai.Embed</c>, <c>Koan.AI.Ai.Judge</c>, <c>Koan.AI.Ai.Rerank</c>) and the <c>[Embedding]</c>
    /// worker route to it. Mirrors the Ollama source: the router elects a source by capability and resolves its
    /// adapter via <c>IAiAdapterRegistry.Get(source.Provider)</c>. Priority is <c>60</c> so the in-process tier
    /// wins Embedding, Evaluate, and Rerank over priority-50 cloud connectors.
    /// </summary>
    internal static AiSourceDefinition BuildSource(OnnxEmbeddingAdapter adapter)
    {
        var capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            // AutoDownload is an Ollama-ism; the model travels with the app here, so it must be off.
            ["Embedding"] = new AiCapabilityConfig { Model = adapter.DefaultModel, AutoDownload = false },
            [AiCapability.Evaluate] = new AiCapabilityConfig { Model = adapter.DefaultModel, AutoDownload = false },
            [AiCapability.Rerank] = new AiCapabilityConfig { Model = adapter.DefaultModel, AutoDownload = false },
        };

        var source = new AiSourceDefinition
        {
            Name = Constants.Adapter.Type,
            Provider = adapter.Id, // "onnx" — provider-level, so the router resolves the adapter by Get(Provider)
            Priority = Constants.Source.Priority,
            Policy = Constants.Source.Policy,
            Members = new List<AiMemberDefinition>
            {
                new()
                {
                    Name = Constants.Source.Member,
                    ConnectionString = Constants.Source.ConnectionString,
                    Order = 0,
                    Capabilities = capabilities,
                    Origin = Constants.Source.Origin,
                    IsAutoDiscovered = false,
                    HealthState = MemberHealthState.Healthy,
                },
            },
            Capabilities = capabilities,
            Origin = Constants.Source.Origin,
            IsAutoDiscovered = false,
        };

        return source;
    }

    private static string Resolve(string path)
        => Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);

    private const string LogAction = Constants.LogActions.Activation;
}
