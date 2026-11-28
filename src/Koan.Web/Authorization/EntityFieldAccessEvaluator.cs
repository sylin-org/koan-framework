using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;

namespace Koan.Web.Authorization;

/// <summary>
/// Evaluates field-level read permissions against the active <see cref="Endpoints.EntityRequestContext.FieldAccess"/>.
/// </summary>
internal sealed class EntityFieldAccessEvaluator : IEntityFieldAccessEvaluator
{
    public void DemandReadPaths(Type entityType, IReadOnlyList<FieldPath> paths)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) return;

        var fieldAccess = Endpoints.EntityRequestContext.Current?.FieldAccess;
        if (fieldAccess is null || !fieldAccess.RootType.IsAssignableFrom(entityType)) return;

        foreach (var path in paths)
        {
            fieldAccess.DemandReadPath(path.ToString());
        }
    }
}
