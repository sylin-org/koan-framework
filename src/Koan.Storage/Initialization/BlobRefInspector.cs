using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using Koan.Storage.Model;

namespace Koan.Storage.Initialization;

internal static class BlobRefInspector
{
    private static readonly ConcurrentDictionary<Type, Func<object, IReadOnlyList<BlobRef>>?> Extractors = new();

    public static bool HasBlobRefMembers(Type entityType)
        => GetExtractor(entityType) is not null;

    public static IReadOnlyList<BlobRef> ExtractBlobRefs(object entity)
    {
        var extractor = GetExtractor(entity.GetType());
        return extractor is null ? [] : extractor(entity);
    }

    private static Func<object, IReadOnlyList<BlobRef>>? GetExtractor(Type entityType)
        => Extractors.GetOrAdd(entityType, static t => BuildExtractor(t));

    private static Func<object, IReadOnlyList<BlobRef>>? BuildExtractor(Type entityType)
    {
        var singleGetters = new List<Func<object, BlobRef?>>();
        var collectionGetters = new List<Func<object, IEnumerable<BlobRef>?>>();

        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;

            if (typeof(BlobRef).IsAssignableFrom(prop.PropertyType))
            {
                singleGetters.Add(CompileGetter<BlobRef>(entityType, prop));
            }
            else if (typeof(IEnumerable<BlobRef>).IsAssignableFrom(prop.PropertyType))
            {
                collectionGetters.Add(CompileGetter<IEnumerable<BlobRef>>(entityType, prop));
            }
        }

        if (singleGetters.Count == 0 && collectionGetters.Count == 0)
            return null;

        var singles = singleGetters.ToArray();
        var collections = collectionGetters.ToArray();

        return entity =>
        {
            var results = new List<BlobRef>();
            for (var i = 0; i < singles.Length; i++)
            {
                var item = singles[i](entity);
                if (item is not null && !string.IsNullOrWhiteSpace(item.Key))
                    results.Add(item);
            }

            for (var i = 0; i < collections.Length; i++)
            {
                var seq = collections[i](entity);
                if (seq is null) continue;
                foreach (var item in seq)
                {
                    if (item is not null && !string.IsNullOrWhiteSpace(item.Key))
                        results.Add(item);
                }
            }

            return results;
        };
    }

    private static Func<object, TResult?> CompileGetter<TResult>(Type entityType, PropertyInfo prop)
        where TResult : class
    {
        var param = Expression.Parameter(typeof(object), "entity");
        var cast = Expression.Convert(param, entityType);
        var access = Expression.Property(cast, prop);
        var asResult = Expression.TypeAs(access, typeof(TResult));
        return Expression.Lambda<Func<object, TResult?>>(asResult, param).Compile();
    }
}
