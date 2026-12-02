namespace Koan.Data.Core.Pipeline;

internal interface ITtlPurgeableRepository
{
    Task<long> PurgeExpired(DateTimeOffset now, int batchSize, CancellationToken ct);
}
