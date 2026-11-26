using System.Linq.Expressions;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Analytics.Runtime;

/// <summary>
/// Resolves an entity's repository through <see cref="IDataService.GetRepository{TEntity, TKey}"/>
/// without requiring <c>TKey</c> at the analytics surface, using a compiled delegate keyed by
/// <see cref="EntityShape{TEntity}.Current"/>.
/// </summary>
internal static class AnalyticsRepositoryResolver<TEntity>
    where TEntity : class, IEntity
{
    private static readonly Func<IDataService, object> GetRepositoryDelegate = Compile();

    private static Func<IDataService, object> Compile()
    {
        var keyType = EntityShape<TEntity>.Current.KeyType;
        var method = typeof(IDataService)
            .GetMethod(nameof(IDataService.GetRepository))!
            .MakeGenericMethod(typeof(TEntity), keyType);
        var dataParam = Expression.Parameter(typeof(IDataService), "data");
        var call = Expression.Call(dataParam, method);
        var convert = Expression.Convert(call, typeof(object));
        return Expression.Lambda<Func<IDataService, object>>(convert, dataParam).Compile();
    }

    public static object Resolve(IDataService data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return GetRepositoryDelegate(data);
    }
}
