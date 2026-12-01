using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.AI;

/// <summary>
/// Execution status for a crash-resumable <see cref="PlaybookRunRecord"/>.
/// </summary>
public enum PlaybookRunStatus
{
    Running = 0,
    Completed = 1,
    Failed = 2
}

/// <summary>
/// Serialized output of a single completed <see cref="AiPlaybook.Step{TStep}(string, Func{CancellationToken, Task{TStep}}, CancellationToken)"/> inside a durable run.
/// </summary>
public sealed class PlaybookStepCheckpoint
{
    public string? ValueJson { get; set; }

    public bool IsVoid { get; set; }

    public DateTimeOffset CompletedAt { get; set; }

    public long ElapsedTicks { get; set; }
}

/// <summary>
/// Entity-backed durable run ledger for <see cref="AiPlaybook.RunDurable{TOut}"/> (AI-0046).
/// Persists completed step checkpoints and final serialized output in the application's configured data store.
/// </summary>
[Storage(Name = "PlaybookRuns")]
[FrameworkEntity]
public class PlaybookRunRecord : Entity, IAmbientExempt
{
    public PlaybookRunStatus Status { get; set; } = PlaybookRunStatus.Running;

    public Dictionary<string, PlaybookStepCheckpoint>? StepCheckpoints { get; set; }

    public string? OutputJson { get; set; }

    public string? LastError { get; set; }

    [Timestamp(OnSave = true)]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Ttl, ExpiresAfter("7d")]
    public DateTimeOffset? ExpiresAt { get; set; }
}
