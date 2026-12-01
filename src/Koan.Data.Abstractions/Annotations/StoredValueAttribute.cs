namespace Koan.Data.Abstractions.Annotations;

/// <summary>The code a legacy column stores for this enum member (DATA-0183). Honoured by the Columns layout when the
/// enum property declares <c>[Stored(EnumForm = StoredEnumForm.Code)]</c> or any member carries a code.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class StoredValueAttribute : Attribute
{
    /// <summary>Declares the stored code of the enum member.</summary>
    /// <param name="value">The exact token the column holds for this member.</param>
    public StoredValueAttribute(string value) => Value = value;

    /// <summary>The exact token the column holds for this member.</summary>
    public string Value { get; }
}
