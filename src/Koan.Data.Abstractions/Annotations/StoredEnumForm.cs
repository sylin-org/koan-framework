namespace Koan.Data.Abstractions.Annotations;

/// <summary>How a column Koan did not write stores an enum, declared with <c>[Stored(EnumForm = ...)]</c> (DATA-0183).</summary>
public enum StoredEnumForm
{
    /// <summary>The automatic choice of the column family: a member name in a text column, the number in an integer column.</summary>
    Automatic = 0,

    /// <summary>The member name.</summary>
    Name = 1,

    /// <summary>The underlying number, in an integer or a text column.</summary>
    Number = 2,

    /// <summary>The code each member declares with <c>[StoredValue("...")]</c>.</summary>
    Code = 3
}
