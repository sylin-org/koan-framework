namespace Koan.Core.Scope;

/// <summary>
/// Runtime value of one scope dimension. Values are operation data and never composition evidence.
/// </summary>
public readonly record struct ScopeValue
{
    public static ScopeValue Missing => default;
    public static ScopeValue Host => new(ScopeValueKind.Host, null);
    public ScopeValueKind Kind { get; }
    public string? Value { get; }

    private ScopeValue(ScopeValueKind kind, string? value)
    {
        Kind = kind;
        Value = value;
    }

    public static ScopeValue For(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return new ScopeValue(ScopeValueKind.Concrete, value.Trim());
    }

    public override string ToString() => Kind switch
    {
        ScopeValueKind.Concrete => "Concrete(<redacted>)",
        ScopeValueKind.Host => "Host",
        _ => "Missing"
    };
}
