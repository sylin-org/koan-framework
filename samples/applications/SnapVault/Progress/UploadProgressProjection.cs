using System.Runtime.CompilerServices;
using System.Text.Json;
using Koan.Core.Json;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Web.Sse;
using SnapVault.Models;

namespace SnapVault.Progress;

/// <summary>
/// Upload progress as a read-projection of the durable jobs ledger — the SSE replacement for the SignalR hub.
/// </summary>
public static class UploadProgressProjection
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxStreamDuration = TimeSpan.FromMinutes(30);

    public sealed record Snapshot(
        IReadOnlyList<PhotoProgressEvent> Photos,
        bool IsComplete,
        JobCompletionEvent? Completion);

    public static async Task<Snapshot> SnapshotAsync(string batchId, CancellationToken ct = default)
    {
        var items = await PhotoProcessingJob.Query(j => j.BatchJobId == batchId, ct);
        if (items.Count == 0)
            return new Snapshot(Array.Empty<PhotoProgressEvent>(), IsComplete: true,
                new JobCompletionEvent { JobId = batchId, Status = "completed" });

        var photos = new List<PhotoProgressEvent>(items.Count);
        var records = new List<JobRecord?>(items.Count);

        foreach (var item in items)
        {
            var recs = await PhotoProcessingJob.Jobs.Query(new JobQuery(WorkId: item.Id), ct);
            var rec = recs.OrderByDescending(r => r.FirstSubmittedAt).FirstOrDefault();
            records.Add(rec);
            photos.Add(new PhotoProgressEvent
            {
                JobId = batchId,
                WorkItemId = item.Id,
                PhotoId = item.PhotoId ?? "",
                FileName = item.OriginalFileName,
                Status = MapStatus(rec),
                Stage = MapStage(rec),
                Error = SafeError(rec),
            });
        }

        var allTerminal = records.All(r => r is { IsTerminal: true });
        if (!allTerminal)
            return new Snapshot(photos, IsComplete: false, Completion: null);

        var success = records.Count(r => r!.Status == JobStatus.Completed);
        var failure = records.Count - success;
        var errors = records.Select(SafeError).Where(e => e is not null).Select(e => e!).ToArray();
        var completion = new JobCompletionEvent
        {
            JobId = batchId,
            Status = failure == 0 ? "completed" : success == 0 ? "failed" : "partial-success",
            TotalPhotos = records.Count,
            SuccessCount = success,
            FailureCount = failure,
            Errors = errors,
        };
        return new Snapshot(photos, IsComplete: true, completion);
    }

    public static async IAsyncEnumerable<SseEnvelope> StreamAsync(
        string batchId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(MaxStreamDuration);
        var token = cts.Token;

        var lastByItem = new Dictionary<string, string>(StringComparer.Ordinal);

        while (true)
        {
            Snapshot snap;
            try { snap = await SnapshotAsync(batchId, token); }
            catch (OperationCanceledException) { yield break; }

            foreach (var ev in snap.Photos)
            {
                var json = JsonSerializer.Serialize(ev, KoanJson.WireOptions);
                if (lastByItem.TryGetValue(ev.WorkItemId, out var prev) && prev == json) continue;
                lastByItem[ev.WorkItemId] = json;
                yield return new SseEnvelope("PhotoProgress", json);
            }

            if (snap.IsComplete)
            {
                yield return new SseEnvelope("JobCompleted", JsonSerializer.Serialize(snap.Completion, KoanJson.WireOptions));
                yield break;
            }

            try { await Task.Delay(PollInterval, token); }
            catch (OperationCanceledException) { yield break; }
        }
    }

    private static string MapStatus(JobRecord? rec) => rec?.Status switch
    {
        null or JobStatus.Created or JobStatus.Queued => "queued",
        JobStatus.Running => "processing",
        JobStatus.Completed => "completed",
        JobStatus.Cancelled => "cancelled",
        _ => "failed",
    };

    private static string MapStage(JobRecord? rec)
        => !string.IsNullOrEmpty(rec?.ProgressMessage) ? rec!.ProgressMessage! : MapStatus(rec);

    private static string? SafeError(JobRecord? rec)
        => rec is { IsTerminal: true } && rec.Status is not JobStatus.Completed and not JobStatus.Cancelled
            ? "Processing failed. Please retry; if it persists, check the server logs."
            : null;
}
