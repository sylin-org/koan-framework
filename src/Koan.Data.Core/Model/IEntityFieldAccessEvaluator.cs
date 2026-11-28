using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Model;

/// <summary>
/// Evaluates per-request field-level read permissions for typed entity projections and aggregates.
/// Wired by transport/web layers at startup without coupling <c>Koan.Data.Core</c> to authorization stacks.
/// </summary>
public interface IEntityFieldAccessEvaluator
{
    void DemandReadPaths(Type entityType, IReadOnlyList<FieldPath> paths);
}
