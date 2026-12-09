using Koan.Data.Abstractions;

namespace Koan.Data.Core.Querying;

/// <summary>Validates that a provider result can safely satisfy or fall back from each requested query axis.</summary>
internal static class QueryReceiptValidator
{
    public static void Validate<TEntity>(QueryDefinition adapterQuery, RepositoryQueryResult<TEntity> result)
    {
        var entityType = typeof(TEntity).FullName ?? typeof(TEntity).Name;

        if (adapterQuery.Filter is not null && !result.FilterHandled)
            throw Reject(QueryReceiptAxis.Filter,
                "The adapter must apply the complete filter it received and report FilterHandled=true.");

        if (!adapterQuery.HasSelect && result.ProjectionHandled)
            throw Reject(QueryReceiptAxis.Projection,
                "The adapter reported provider projection for a definition that contained no Select projection.");

        // The window is sent only for an order the store declared it judges, and it is applied whole or not at all.
        if (adapterQuery.HasWindow && !result.WindowApplied)
            throw Reject(QueryReceiptAxis.Window,
                "The adapter received a window (order, seek and take) for an order it declares it judges and did not apply it. " +
                "Declare in WindowSupport only the orders the store applies whole.");

        if (!adapterQuery.HasWindow && result.WindowApplied)
            throw Reject(QueryReceiptAxis.Window,
                "The adapter reported applying a window for a definition that contained none.");

        if (adapterQuery.HasPagination && result.Items.Count > adapterQuery.EffectivePageSize())
            throw Reject(QueryReceiptAxis.Bound,
                "The adapter returned more records than the take it applied.");

        if (adapterQuery.CountStrategy is null)
        {
            if (result.TotalCount is not null || result.CountExecution != CountExecutionKind.None)
                throw Reject(QueryReceiptAxis.Count,
                    "The adapter performed or reported count work when the definition requested none.");
        }
        else
        {
            if (result.TotalCount is null && result.CountExecution != CountExecutionKind.None)
                throw Reject(QueryReceiptAxis.Count,
                    "The adapter reported count execution without a total.");
            if (result.TotalCount is not null && result.CountExecution == CountExecutionKind.None)
                throw Reject(QueryReceiptAxis.Count,
                    "The adapter returned a total without reporting the count work that produced it.");
            if (result.CountExecution is CountExecutionKind.Exact or CountExecutionKind.Optimized && result.IsEstimate)
                throw Reject(QueryReceiptAxis.Count,
                    "Exact or optimized-exact count execution cannot be marked as an estimate.");
            if (adapterQuery.HasPagination && result.TotalCount is null)
                throw Reject(QueryReceiptAxis.Count,
                    "A provider-paged query that requests a total must return the unpaginated total.");
        }

        return;

        QueryReceiptRejectedException Reject(QueryReceiptAxis axis, string correction)
            => new(entityType, axis, correction);
    }
}
