namespace Koan.Data.Relational.Mapping;

/// <summary>
/// How a store's driver binds values into a table Koan did not create (DATA-0183). The Columns layout chooses each
/// binding's codec from the CLR type, the column family and these rules, because the value reaches the driver
/// untouched by Koan's document encoding.
/// </summary>
public sealed record RelationalForeignValueRules
{
    /// <summary>No rule applies: the driver binds each CLR value in its native column type.</summary>
    public static RelationalForeignValueRules Default { get; } = new();

    /// <summary>The driver writes decimal, Guid and temporal values bound to a text column in a canonical text form of
    /// its own (SQLite), so such a column may hold them without a codec.</summary>
    public bool DriverWritesTextScalars { get; init; }

    /// <summary>The driver accepts only UTC values for a timestamp-with-zone column (Npgsql), so DateTime and
    /// DateTimeOffset values bound to one are converted to UTC by a codec.</summary>
    public bool TimestampTzRequiresUtc { get; init; }
}
