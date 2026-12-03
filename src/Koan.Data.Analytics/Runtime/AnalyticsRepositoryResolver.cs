using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Analytics.Runtime;

/// <summary>
/// Resolves an entity's repository through <see cref="IDataService.GetRepository{TEntity, TKey}"/>
/// without requiring <c>TKey</c> at the analytics surface. The call is reached through the Entity's generated
/// operations (<see cref="EntityOperations.GetRepositoryUntyped"/>), so a value-type key keeps native code under
/// NativeAOT; no generic method is closed over the key at run time (ARCH-0150).
/// </summary>
internal static class AnalyticsRepositoryResolver<TEntity>
    where TEntity : class, IEntity
{
    public static object Resolve(IDataService data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return EntityOperations.For(typeof(TEntity)).GetRepositoryUntyped(data);
    }
}
