using Koan.Data.Abstractions;

namespace Koan.Data.Core.Querying;

/// <summary>
/// Keeps provider candidates and application-visible Entity materialization as distinct stages.
/// Repositories outside Data's facade remain self-contained and are assumed to own their materialization.
/// </summary>
internal static class DataQueryExecution<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public static void ValidateEvidence(IQueryReadEvidence? evidence, IEnumerable<TEntity> rows)
    {
        if (evidence is not null && (!evidence.CoversRows(rows.Cast<object>()) || !evidence.IsCurrentScope()))
            throw new InvalidOperationException("Counterpart read evidence no longer covers the returned identities or Data scope. Keep load projections within the selected rows and scope.");
    }
}
