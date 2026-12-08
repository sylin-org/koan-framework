using Koan.Data.Abstractions.Analytics;

namespace Koan.Data.Analytics.Runtime;

/// <summary>
/// Re-materializes one declared projection: compose the question over the record store that owns the
/// data, replace the engine's rows, stamp the refresh state. The single door used by the refresh loop,
/// the trigger endpoint, and backfill-on-read — one code path, so one behavior.
/// </summary>
public sealed class AnalyticsProjectionRefresher(
    IServiceProvider services,
    AnalyticsCatalogRegistry catalog)
{
    public async Task<ProjectionRefreshReceipt> Refresh(string name, CancellationToken cancellationToken = default, string trigger = "programmatic")
    {
        if (!catalog.TryGet(name, out var question))
            throw new KeyNotFoundException(
                $"No analytics question named '{name}' is declared. Declared: " +
                (catalog.Names() is { Count: > 0 } names ? string.Join(", ", names) : "(none)") + ".");
        if (question.Projection is null)
            throw new NotSupportedException(
                $"Question '{name}' is an on-demand question; only materialized questions (declared with " +
                "Materialize) can be refreshed.");

        return await question.Refresh(services, cancellationToken, trigger).ConfigureAwait(false);
    }
}
