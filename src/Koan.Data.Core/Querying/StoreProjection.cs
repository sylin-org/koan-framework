using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Querying;

/// <summary>
/// The fields a store must return when the caller selected a projection but Koan still reads more than the select
/// names: the identity, the order's members, and every member a Koan-side filter reads. A filter Koan cannot analyse
/// (it needs the whole entity) drops the projection, so Koan never judges a row from fields the store left out.
/// </summary>
internal static class StoreProjection
{
    public static QueryDefinition Ensure(QueryDefinition query, Filter? residual, Type entityType)
    {
        if (!query.HasSelect) return query;

        var paths = new List<FieldPath>(query.Select!);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in paths)
            seen.Add(existing.ToString());

        if (Model.EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.Identity.Name is var idName && seen.Add(idName))
            paths.Add(FieldPath.Of(idName));

        foreach (var sort in query.Sort)
        {
            if (sort.Path.Members.Count == 0) continue;
            var sortPath = FieldPath.Of(sort.Path.Members.Select(static m => m.Name).ToArray());
            if (seen.Add(sortPath.ToString()))
                paths.Add(sortPath);
        }

        if (residual is not null && !TryCollectFilterPaths(residual, entityType, paths, seen))
            return query.WithSelect(null);

        return paths.Count == query.Select!.Count ? query : query.WithSelect(paths);
    }

    private static bool TryCollectFilterPaths(
        Filter filter,
        Type entityType,
        List<FieldPath> target,
        HashSet<string> seen)
    {
        switch (filter)
        {
            case FieldFilter ff:
                if (seen.Add(ff.Field.ToString()))
                    target.Add(ff.Field);
                return true;
            case AllOf all:
                foreach (var op in all.Operands)
                    if (!TryCollectFilterPaths(op, entityType, target, seen)) return false;
                return true;
            case AnyOf any:
                foreach (var op in any.Operands)
                    if (!TryCollectFilterPaths(op, entityType, target, seen)) return false;
                return true;
            case Not not:
                return TryCollectFilterPaths(not.Operand, entityType, target, seen);
            case ClrFilter clr:
                var analysis = ProjectionExpressionAnalyzer.AnalyzeUntyped(entityType, clr.Predicate);
                if (analysis.FullEntityRequired) return false;
                foreach (var path in analysis.Paths)
                {
                    if (seen.Add(path.ToString()))
                        target.Add(path);
                }
                return true;
            default:
                return false;
        }
    }
}
