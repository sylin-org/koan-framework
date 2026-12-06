using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Composes aggregate analytics queries against an explicit container.</summary>
public interface IStoreAnalyticsComposer<TEntity> where TEntity : class
{
    bool TryCompose(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        ContainerName container,
        out AnalyticsSql sql,
        out string? corrective);
}
