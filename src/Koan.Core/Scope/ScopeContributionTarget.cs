using System.ComponentModel;

namespace Koan.Core.Scope;

/// <summary>Framework/module-author target for declaring one scope dimension.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ScopeContributionTarget
{
    private readonly ScopePlanBuilder _builder;
    private readonly string _owner;

    internal ScopeContributionTarget(ScopePlanBuilder builder, string owner)
    {
        _builder = builder;
        _owner = owner;
    }

    public void Require(
        string id,
        Func<ScopeValue> read,
        Func<Type, bool>? appliesTo,
        string correction,
        IsolationGrade grade = IsolationGrade.Logical,
        int order = 0)
        => _builder.Add(_owner, id, read, appliesTo, correction, grade, order, isOptional: false);

    public void Optional(
        string id,
        Func<ScopeValue> read,
        Func<Type, bool>? appliesTo = null,
        IsolationGrade grade = IsolationGrade.Container,
        int order = 100)
        => _builder.Add(_owner, id, read, appliesTo, correction: null, grade, order, isOptional: true);
}
