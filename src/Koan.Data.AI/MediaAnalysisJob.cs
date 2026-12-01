using Koan.Core.Context;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Options;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.AI;

/// <summary>
/// Represents a queued media analysis job orchestrated by <c>Koan.Jobs</c> for entities tagged
/// with <c>[MediaAnalysis(Async = true)]</c>.
/// </summary>
/// <typeparam name="TEntity">Entity type with <c>[MediaAnalysis]</c> attribute.</typeparam>
[Storage(Name = "MediaAnalysisJobs")]
[JobIdempotent(nameof(TargetVersion))]
[FrameworkEntity]
public sealed class MediaAnalysisJob<TEntity> : Entity, IKoanJob<MediaAnalysisJob<TEntity>>, IAmbientExempt
    where TEntity : class, IEntity<string>
{
    /// <summary>Entity ID of the media item to analyze.</summary>
    public required string EntityId { get; set; }

    /// <summary>Target analysis schema version from <c>[MediaAnalysis(Version = ...)]</c>.</summary>
    public int TargetVersion { get; set; }

    /// <summary>Durable Koan context captured at enqueue for cross-tenant restoration.</summary>
    public Dictionary<string, string>? AmbientCarrier { get; set; }

    /// <summary>Current analysis status.</summary>
    public MediaAnalysisStatus Status { get; set; } = MediaAnalysisStatus.Queued;

    /// <summary>Number of attempts made.</summary>
    public int AttemptCount { get; set; }

    /// <summary>Error message if failed.</summary>
    public string? Error { get; set; }

    /// <summary>When job was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When job completed.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Creates the durable queue identity for one Entity in the supplied captured Koan context.</summary>
    public static string MakeId(string entityId, IReadOnlyDictionary<string, string>? capturedContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        var entityType = typeof(TEntity).Name;
        if (capturedContext is null || capturedContext.Count == 0)
            return $"mediajob:{entityType}:{entityId}";

        var fingerprint = KoanContextFingerprint.Compute(
            capturedContext,
            typeof(TEntity).FullName ?? entityType,
            entityId);
        return $"koan-context-mediajob:v1:{fingerprint}";
    }

    /// <inheritdoc />
    public static async Task Execute(MediaAnalysisJob<TEntity> job, JobContext ctx, CancellationToken ct)
    {
        var mediaOptions = ctx.Services.GetService<IOptions<MediaAnalysisOptions>>()?.Value;
        if (mediaOptions is { Enabled: false })
        {
            return;
        }

        var contextCarriers = ctx.Services.GetRequiredService<KoanContextCarrierRegistry>();
        using var _ambient = contextCarriers.Restore(job.AmbientCarrier, ContextIngressTrust.HostTrusted);

        var metadata = MediaAnalysisMetadata.Resolve<TEntity>();
        if (metadata is null)
        {
            return;
        }

        var stateId = MediaAnalysisState<TEntity>.MakeId(job.EntityId);
        var state = await MediaAnalysisState<TEntity>.Get(stateId, ct).ConfigureAwait(false);
        if (state is not null && state.AnalyzedVersion >= metadata.Version && state.Status == MediaAnalysisStatus.Completed)
        {
            job.Status = MediaAnalysisStatus.Completed;
            job.CompletedAt = DateTimeOffset.UtcNow;
            return;
        }

        var attempt = job.AttemptCount + 1;
        var attemptAt = DateTimeOffset.UtcNow;
        job.AttemptCount = attempt;
        job.Status = MediaAnalysisStatus.Processing;

        await new MediaAnalysisState<TEntity>
        {
            Id = stateId,
            EntityId = job.EntityId,
            Status = MediaAnalysisStatus.Processing,
            AnalyzedVersion = state?.AnalyzedVersion ?? 0,
            AttemptCount = attempt,
            LastAttemptAt = attemptAt,
            ModeStatuses = state?.ModeStatuses ?? new Dictionary<Attributes.MediaAnalysis, ModeStatus>(),
        }.Save(ct).ConfigureAwait(false);

        var entity = await Data<TEntity, string>.Get(job.EntityId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            await SaveTerminalFailureAsync(job, stateId, state, attempt, attemptAt, "Entity not found", ct).ConfigureAwait(false);
            return;
        }

        var bytes = await EntityAi.ExtractBytesAsync(entity, ct).ConfigureAwait(false);
        if ((bytes is null || bytes.Length == 0) && metadata.UnderstandTargets.Count == 0)
        {
            await SaveTerminalFailureAsync(job, stateId, state, attempt, attemptAt, "No binary content found", ct).ConfigureAwait(false);
            return;
        }

        var modeResults = await Workers.MediaAnalysisExecutor.Execute(entity, metadata, bytes, ct).ConfigureAwait(false);

        // Write back extracted outputs without re-triggering [MediaAnalysis] lifecycle hooks.
        using (MediaAnalysisReentrancyGuard.Suppress())
        {
            await entity.Save(ct).ConfigureAwait(false);
        }

        var overallStatus = MediaAnalysisState<TEntity>.EvaluateOverallStatus(modeResults);
        var completedAt = DateTimeOffset.UtcNow;

        if (overallStatus == MediaAnalysisStatus.Failed)
        {
            var firstError = modeResults.Values.FirstOrDefault(m => !m.Completed && m.Error is not null)?.Error
                ?? "Media analysis failed.";
            var maxRetries = mediaOptions?.MaxRetries ?? 3;
            if (attempt < maxRetries)
            {
                var initial = mediaOptions?.InitialRetryDelay ?? TimeSpan.FromSeconds(2);
                var multiplier = mediaOptions?.RetryBackoffMultiplier ?? 2.0;
                var maxDelay = mediaOptions?.MaxRetryDelay ?? TimeSpan.FromMinutes(5);
                var delaySeconds = Math.Min(initial.TotalSeconds * Math.Pow(multiplier, attempt - 1), maxDelay.TotalSeconds);
                var delay = TimeSpan.FromSeconds(delaySeconds);

                await new MediaAnalysisState<TEntity>
                {
                    Id = stateId,
                    EntityId = job.EntityId,
                    Status = MediaAnalysisStatus.Queued,
                    AnalyzedVersion = state?.AnalyzedVersion ?? 0,
                    AttemptCount = attempt,
                    LastAttemptAt = attemptAt,
                    FailureReason = firstError,
                    ModeStatuses = modeResults,
                }.Save(ct).ConfigureAwait(false);

                job.Status = MediaAnalysisStatus.Queued;
                job.Error = firstError;
                ctx.Reschedule(delay);
                return;
            }

            await new MediaAnalysisState<TEntity>
            {
                Id = stateId,
                EntityId = job.EntityId,
                Status = MediaAnalysisStatus.Failed,
                AnalyzedVersion = state?.AnalyzedVersion ?? 0,
                AttemptCount = attempt,
                LastAttemptAt = attemptAt,
                FailureReason = firstError,
                ModeStatuses = modeResults,
            }.Save(ct).ConfigureAwait(false);

            job.Status = MediaAnalysisStatus.Failed;
            job.Error = firstError;
            job.CompletedAt = completedAt;
            return;
        }

        await new MediaAnalysisState<TEntity>
        {
            Id = stateId,
            EntityId = job.EntityId,
            Status = overallStatus,
            AnalyzedVersion = metadata.Version,
            AttemptCount = attempt,
            LastAttemptAt = attemptAt,
            CompletedAt = completedAt,
            ModeStatuses = modeResults,
        }.Save(ct).ConfigureAwait(false);

        job.Status = overallStatus;
        job.Error = null;
        job.CompletedAt = completedAt;
    }

    private static async Task SaveTerminalFailureAsync(
        MediaAnalysisJob<TEntity> job,
        string stateId,
        MediaAnalysisState<TEntity>? state,
        int attempt,
        DateTimeOffset attemptAt,
        string reason,
        CancellationToken ct)
    {
        await new MediaAnalysisState<TEntity>
        {
            Id = stateId,
            EntityId = job.EntityId,
            Status = MediaAnalysisStatus.Failed,
            AnalyzedVersion = state?.AnalyzedVersion ?? 0,
            AttemptCount = attempt,
            LastAttemptAt = attemptAt,
            FailureReason = reason,
            ModeStatuses = state?.ModeStatuses ?? new Dictionary<Attributes.MediaAnalysis, ModeStatus>(),
        }.Save(ct).ConfigureAwait(false);

        job.Status = MediaAnalysisStatus.Failed;
        job.Error = reason;
        job.CompletedAt = DateTimeOffset.UtcNow;
    }
}
