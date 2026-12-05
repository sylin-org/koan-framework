using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Computes a count natively without scanning stored records.</summary>
public interface IFastCount<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>Whether the returned count may be approximate.</summary>
    bool IsApproximate => false;

    /// <summary>Counts matching records in <paramref name="container"/>.</summary>
    Task<CountResult> CountFast(Filter? filter, ContainerName container, CancellationToken ct = default);
}
