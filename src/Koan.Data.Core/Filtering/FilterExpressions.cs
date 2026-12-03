using System.Linq.Expressions;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>
/// The expression forms of <see cref="Filter"/>'s factories. They compile LINQ through <see cref="LinqFilterCompiler"/>,
/// which lives with the descriptor in Koan.Data.Core, so they are static extension members here; Abstractions keeps the
/// filter nodes and their non-generic construction.
/// </summary>
public static class FilterExpressions
{
    extension(Filter)
    {
        /// <summary>Require the same identity in another partition to satisfy the supplied predicate.</summary>
        public static Filter SameIdIn<TEntity>(Expression<Func<TEntity, bool>> predicate, string? partition)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return Filter.SameIdIn(typeof(TEntity), LinqFilterCompiler.Compile(predicate), partition);
        }
    }
}
