using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Core.Context;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.AI;

/// <summary>
/// Represents a queued embedding generation job for async processing.
/// Part of ARCH-0070: Attribute-Driven AI Embeddings (Phase 3).
/// </summary>
/// <typeparam name="TEntity">Entity type with [Embedding] attribute</typeparam>
[Storage(Name = "EmbedJobs")]
[JobIdempotent(nameof(ContentSignature))]
[FrameworkEntity]
public class EmbedJob<TEntity> : Entity, IKoanJob<EmbedJob<TEntity>>, IAmbientExempt
    where TEntity : class, IEntity<string>
{
    /// <summary>
    /// Entity ID of the item to embed
    /// </summary>
    public required string EntityId { get; set; }

    /// <summary>
    /// The durable Koan service context (tenant and other registered carrier axes) captured at enqueue, keyed by axis. The embedding worker is a
/// global background service with no context of its own, so it restores this before loading the
    /// entity + writing the vector/state — without it, a tenant-scoped entity reads back as "not found" and its
    /// embedding never lands. Request-only Web filters are intentionally not durable job context; a job that needs
    /// authorization must re-resolve its own application capability. Null when no carrier axis was in scope.
    /// Carried opaquely (this record names no axis), mirroring <c>JobRecord.AmbientCarrier</c>.
    /// The property name is retained for persisted-wire compatibility.
    /// </summary>
    public Dictionary<string, string>? AmbientCarrier { get; set; }

    /// <summary>
    /// Content signature (SHA256 hash) of the entity content at time of queueing
    /// </summary>
    public required string ContentSignature { get; set; }

    /// <summary>
    /// Job status: Pending, Processing, Completed, Failed
    /// </summary>
    [Index(Group = "ix_embed_jobs_claim", Order = 0)]
    public required EmbedJobStatus Status { get; set; }

    /// <summary>
    /// Number of retry attempts (0 for first attempt)
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// Error message if job failed
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// When job was created/queued
    /// </summary>
    [Index(Group = "ix_embed_jobs_claim", Order = 2)]
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// When job started processing (null if not yet started)
    /// </summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>
    /// Process-unique owner of the current processing claim. Null outside <see cref="EmbedJobStatus.Processing"/>.
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// Durable processing lease. An expired lease makes an interrupted job eligible for another worker to reclaim.
    /// </summary>
    [Index(Group = "ix_embed_jobs_claim", Order = 1)]
    public DateTimeOffset? LeaseUntil { get; set; }

    /// <summary>
    /// When job completed or failed (null if not finished)
    /// </summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Earliest time a failed legacy-worker attempt becomes eligible for retry without blocking the poll loop.
    /// </summary>
    public DateTimeOffset? NextRetryAt { get; set; }

    /// <summary>
    /// True when this job is dispatched and leased through <c>Koan.Jobs</c>.
    /// </summary>
    public bool IsJobsManaged { get; set; }

    /// <summary>Executes one embedding work-item via <c>Koan.Jobs</c>.</summary>
    public static async Task Execute(EmbedJob<TEntity> job, JobContext ctx, CancellationToken ct)
    {
        var workerOptions = ctx.Services.GetService<IOptions<EmbeddingWorkerOptions>>()?.Value;
        if (workerOptions is { Enabled: false })
        {
            return;
        }

        var contextCarriers = ctx.Services.GetRequiredService<KoanContextCarrierRegistry>();
        var telemetry = ctx.Services.GetService<Telemetry.EmbeddingTelemetry>();

        job.Status = EmbedJobStatus.Processing;
        job.StartedAt = DateTimeOffset.UtcNow;

        try
        {
            await Workers.EmbeddingJobRunner.RunAsync(job, contextCarriers, telemetry, ctx.Logger, ct).ConfigureAwait(false);
            job.Status = EmbedJobStatus.Completed;
            job.Error = null;
            job.NextRetryAt = null;
            job.CompletedAt = DateTimeOffset.UtcNow;
            job.Owner = null;
            job.LeaseUntil = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
            job.RetryCount++;

            var maxRetries = workerOptions?.MaxRetries ?? 3;
            if (job.RetryCount >= maxRetries)
            {
                job.Status = EmbedJobStatus.FailedPermanent;
                job.NextRetryAt = null;
                job.CompletedAt = DateTimeOffset.UtcNow;
                job.Owner = null;
                job.LeaseUntil = null;
                await job.Save(ct).ConfigureAwait(false);
                throw;
            }

            var initial = workerOptions?.InitialRetryDelay ?? TimeSpan.FromSeconds(1);
            var multiplier = workerOptions?.RetryBackoffMultiplier ?? 2.0;
            var maxDelay = workerOptions?.MaxRetryDelay ?? TimeSpan.FromMinutes(5);
            var delaySeconds = Math.Min(initial.TotalSeconds * Math.Pow(multiplier, job.RetryCount - 1), maxDelay.TotalSeconds);
            var delay = TimeSpan.FromSeconds(delaySeconds);

            job.Status = EmbedJobStatus.Pending;
            job.StartedAt = null;
            job.CompletedAt = null;
            job.Owner = null;
            job.LeaseUntil = null;
            ctx.Reschedule(delay);
        }
    }

    /// <summary>
    /// Creates the durable queue identity for one Entity in one captured Koan context. The unscoped form retains the
    /// original <c>embedjob:{EntityType}:{EntityId}</c> shape; a scoped form uses a value-opaque context fingerprint so
    /// equal Entity ids in different tenants/subjects cannot overwrite or suppress one another.
    /// </summary>
    public static string MakeId(string entityId)
        => MakeId(entityId, null);

    /// <summary>
    /// Creates the durable queue identity for one Entity in the supplied captured Koan context.
    /// </summary>
    public static string MakeId(
        string entityId,
        IReadOnlyDictionary<string, string>? capturedContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        var entityType = typeof(TEntity).Name;
        if (capturedContext is null || capturedContext.Count == 0)
            return $"embedjob:{entityType}:{entityId}";

        var fingerprint = KoanContextFingerprint.Compute(
            capturedContext,
            typeof(TEntity).FullName ?? entityType,
            entityId);
        return $"koan-context-embedjob:v1:{fingerprint}";
    }
}

/// <summary>
/// Status of an embedding job
/// </summary>
public enum EmbedJobStatus
{
    /// <summary>
    /// Job is queued and waiting to be processed
    /// </summary>
    Pending = 0,

    /// <summary>
    /// Job is currently being processed by a worker
    /// </summary>
    Processing = 1,

    /// <summary>
    /// Job completed successfully
    /// </summary>
    Completed = 2,

    /// <summary>
    /// Job failed (may be retried)
    /// </summary>
    Failed = 3,

    /// <summary>
    /// Job failed permanently after max retries
    /// </summary>
    FailedPermanent = 4
}
