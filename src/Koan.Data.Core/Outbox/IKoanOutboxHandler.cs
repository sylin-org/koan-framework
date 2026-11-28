namespace Koan.Data.Core.Outbox;

/// <summary>
/// Dispatches committed outbox entries of a given <see cref="Kind"/>.
/// </summary>
public interface IKoanOutboxHandler
{
    string Kind { get; }
    Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct);
}
