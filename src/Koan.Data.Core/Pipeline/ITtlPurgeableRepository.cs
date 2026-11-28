namespace Koan.Data.Core.Pipeline;

internal interface ITtlPurgeableRepository
{
    Task<long> PurgeExpiredAsync(DateTimeOffset now, int batchSize, CancellationToken ct);
}
