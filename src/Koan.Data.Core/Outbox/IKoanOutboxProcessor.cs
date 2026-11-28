namespace Koan.Data.Core.Outbox;

/// <summary>
/// Processes pending outbox entries for crash recovery and retry sweep.
/// </summary>
public interface IKoanOutboxProcessor
{
    Task<int> FlushPendingAsync(CancellationToken ct = default);
}
