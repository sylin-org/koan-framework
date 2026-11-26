namespace Koan.Jobs;

/// <summary>
/// Centralizes legal <see cref="JobStatus"/> state transitions across both <see cref="InMemoryJobLedger"/>
/// and <see cref="DataJobLedger"/> as well as <see cref="JobOrchestrator"/>.
/// </summary>
internal static class JobStateMachine
{
    public static bool CanTransition(JobStatus from, JobStatus to) => (from, to) switch
    {
        (JobStatus.Created, JobStatus.Queued) => true,
        (JobStatus.Queued, JobStatus.Running) => true,
        (JobStatus.Queued, JobStatus.Cancelled) => true,
        (JobStatus.Running, JobStatus.Queued) => true,
        (JobStatus.Running, JobStatus.Completed) => true,
        (JobStatus.Running, JobStatus.Failed) => true,
        (JobStatus.Running, JobStatus.Cancelled) => true,
        (JobStatus.Running, JobStatus.Dead) => true,
        _ => false,
    };

    public static bool IsValidLedgerUpdate(JobStatus previous, JobStatus next)
        => previous == next || CanTransition(previous, next);

    public static void DemandTransition(JobStatus from, JobStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOperationException(
                $"Illegal job status transition from '{from}' to '{to}'.");
        }
    }

    public static void DemandLedgerUpdate(JobStatus previous, JobStatus next)
    {
        if (!IsValidLedgerUpdate(previous, next))
        {
            throw new InvalidOperationException(
                $"Illegal job ledger transition from '{previous}' to '{next}'.");
        }
    }

    public static void DemandTransitionsValid(JobRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        foreach (var transition in record.Transitions)
        {
            DemandTransition(transition.From, transition.To);
        }
    }

    public static void Transition(JobRecord record, JobStatus to, DateTimeOffset at, string? note)
    {
        ArgumentNullException.ThrowIfNull(record);
        DemandTransition(record.Status, to);
        record.Transitions.Add(new JobTransition { At = at, From = record.Status, To = to, Note = note });
        record.Status = to;
    }
}
