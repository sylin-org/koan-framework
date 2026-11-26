namespace Koan.Core.Scope;

/// <summary>A concrete operation-bound dimension. Its value must not enter general facts or logs.</summary>
public readonly record struct ScopeBinding(
    string DimensionId,
    string Value,
    IsolationGrade Grade = IsolationGrade.Logical);
