namespace Koan.Data.Abstractions.Annotations;

public enum DeleteBehavior
{
    None = 0,
    Restrict = 1,
    Cascade = 2,
    SetNull = 3
}
