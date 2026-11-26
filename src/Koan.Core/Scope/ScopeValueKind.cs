namespace Koan.Core.Scope;

/// <summary>Current runtime posture of one scope dimension.</summary>
public enum ScopeValueKind
{
    Missing = 0,
    Concrete = 1,
    Host = 2
}
