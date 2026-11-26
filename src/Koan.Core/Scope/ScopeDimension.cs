using System.ComponentModel;
using Koan.Core.Semantics;

namespace Koan.Core.Scope;

/// <summary>Host-compiled scope dimension contributed by one active capability.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ScopeDimension
{
    internal ScopeDimension(
        string owner,
        SemanticId id,
        Func<ScopeValue> read,
        Func<Type, bool>? appliesTo,
        string correction,
        IsolationGrade grade = IsolationGrade.Logical,
        int order = 0,
        bool isOptional = false)
    {
        Owner = owner;
        Id = id.Value;
        Read = read;
        AppliesTo = appliesTo;
        Correction = correction;
        Grade = grade;
        Order = order;
        IsOptional = isOptional;
    }

    public string Owner { get; }

    public string Id { get; }

    public IsolationGrade Grade { get; }

    public int Order { get; }

    public bool IsOptional { get; }

    public Func<ScopeValue> Read { get; }

    public Func<Type, bool>? AppliesTo { get; }

    public string Correction { get; }
}
