namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// The neutral family of a column's native type, as a store's catalog describes it (DATA-0183).
///
/// <para>A store reads its own type spelling into one family via <see cref="IRelationalDialect.FamilyOf"/>
/// when <see cref="IRelationalDdl.Describe"/> inspects an existing table, both for single-depth schema validation
/// and when binding a foreign table Koan did not create. <see cref="Unknown"/> is the honest answer for
/// a column whose type the store cannot name.</para>
/// </summary>
public enum RelationalColumnFamily
{
    /// <summary>The store cannot name the type, or declares none.</summary>
    Unknown = 0,

    /// <summary>Character data.</summary>
    Text = 1,

    /// <summary>An integral number.</summary>
    Integer = 2,

    /// <summary>A binary floating-point number.</summary>
    Real = 3,

    /// <summary>An exact decimal number.</summary>
    Decimal = 4,

    /// <summary>A native boolean.</summary>
    Boolean = 5,

    /// <summary>Binary data.</summary>
    Binary = 6,

    /// <summary>A native UUID.</summary>
    Uuid = 7,

    /// <summary>A calendar date without a time of day.</summary>
    Date = 8,

    /// <summary>A time of day without a date.</summary>
    Time = 9,

    /// <summary>A date and time without an offset or zone.</summary>
    Timestamp = 10,

    /// <summary>A date and time with an offset or zone.</summary>
    TimestampTz = 11,

    /// <summary>A duration.</summary>
    Interval = 12,

    /// <summary>Native JSON.</summary>
    Json = 13
}
