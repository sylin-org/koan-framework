using System.Diagnostics;
using Koan.Core.Context;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.AI.Telemetry;
using Microsoft.Extensions.Logging;

namespace Koan.Data.AI.Workers;

/// <summary>
/// Shared execution core for async embedding generation, used by both <see cref="EmbedJob{TEntity}"/>
/// (when orchestrated via Koan.Jobs) and <see cref="EmbeddingWorker"/> (for legacy lease recovery).
/// </summary>
internal static class EmbeddingJobRunner
{
    public static async Task RunAsync<TEntity>(
        EmbedJob<TEntity> job,
        KoanContextCarrierRegistry contextCarriers,
        EmbeddingTelemetry? telemetry,
        ILogger? logger,
        CancellationToken ct)
        where TEntity : class, IEntity<string>
    {
        var stopwatch = Stopwatch.StartNew();
        EmbeddingContent? content = null;

        try
        {
            // Restore durable service context (tenant + registered carrier axes) captured at enqueue so
            // reads/writes of the entity, vector, and state land in the scope they belong to.
            using var _ambient = contextCarriers.Restore(job.AmbientCarrier, ContextIngressTrust.HostTrusted);

            var entity = await Data<TEntity, string>.Get(job.EntityId, ct).ConfigureAwait(false);
            if (entity is null)
            {
                throw new InvalidOperationException($"Entity {job.EntityId} not found");
            }

            var metadata = EmbeddingMetadata.Resolve<TEntity>();
            content = EmbeddingWriter.Describe(entity, metadata);

            if (content.Value.Signature != job.ContentSignature)
            {
                logger?.LogWarning(
                    "Content signature changed for entity {EntityId}; indexing the current Entity state",
                    job.EntityId);

                job.ContentSignature = content.Value.Signature;
                telemetry?.RecordCacheInvalidation(typeof(TEntity).Name, "content_changed");
            }

            var estimatedTokens = EmbeddingMetadata.EstimateTokens(content.Value.Text);
            var write = await EmbeddingWriter.Write(
                entity,
                metadata,
                content.Value,
                ct: ct).ConfigureAwait(false);

            var estimatedCost = EmbeddingCostEstimator.EstimateCost(
                write.Model,
                write.Source?.Split('-').FirstOrDefault(),
                estimatedTokens);

            stopwatch.Stop();

            telemetry?.RecordEmbeddingGeneration(
                entityType: typeof(TEntity).Name,
                model: write.Model,
                provider: write.Source?.Split('-').FirstOrDefault(),
                source: write.Source,
                latencyMs: write.ProviderLatency.TotalMilliseconds,
                tokens: estimatedTokens,
                estimatedCost: estimatedCost,
                success: true);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            var metadata = EmbeddingMetadata.Resolve<TEntity>();
            var estimatedTokens = content is { } prepared
                ? EmbeddingMetadata.EstimateTokens(prepared.Text)
                : 0;

            telemetry?.RecordEmbeddingGeneration(
                entityType: typeof(TEntity).Name,
                model: metadata.Model,
                provider: metadata.Source?.Split('-').FirstOrDefault(),
                source: metadata.Source,
                latencyMs: stopwatch.Elapsed.TotalMilliseconds,
                tokens: estimatedTokens,
                estimatedCost: 0.0,
                success: false,
                errorMessage: ex.Message);

            throw;
        }
    }
}
