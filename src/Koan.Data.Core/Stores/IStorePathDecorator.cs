using Koan.Data.Abstractions;
using Koan.Data.Core.Decorators;

namespace Koan.Data.Core.Stores;

/// <summary>
/// Wraps a store path where it is built (adapter convergence D5c1): a pillar that stands between the pipeline and its
/// store (the Entity cache) decorates the path once per source binding and sees every store call with its operation.
/// </summary>
internal interface IStorePathDecorator
{
    /// <summary>The decorated path, or <c>null</c> when this decorator does not apply to the Entity.</summary>
    IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
        IStorePath<TEntity, TKey> path,
        DataRepositoryDecorationContext context,
        IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
